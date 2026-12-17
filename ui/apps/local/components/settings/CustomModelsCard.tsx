import { useEffect, useRef, useState } from "react";
import { useTranslations } from "use-intl";
import { Button, GlassCard, Input, Select } from "@/components/ui";
import { useApiQuery } from "@/hooks/use-api-query";
import { api, extractErrorMessage } from "@/lib/api";
import { refreshData } from "@/lib/data-refresh";
import {
  CLI_PROVIDER_LABELS, CLI_TO_PROVIDER, RUNNER_PROVIDER_PREFERENCE,
  cliForProvider, cliProviderLabel, type RunnerCli,
} from "@/lib/model-billing";

const examples: Record<RunnerCli, string> = {
  claude: "claude-opus-5-5",
  codex: "gpt-5.6-sol",
  gemini: "gemini-3.6-flash",
  grok: "grok-4.6",
  copilot: "claude-opus-5",
  opencode: "anthropic/claude-opus-5-5",
  ollama: "qwen3-coder:30b",
};

export function CustomModelsCard() {
  const t = useTranslations("dashboard.runnerPage.customModels");
  const field = useRef<HTMLInputElement>(null);
  const [cli, setCli] = useState<RunnerCli>("claude");
  const [modelId, setModelId] = useState("");
  const [pending, setPending] = useState(false);
  const [notice, setNotice] = useState("");
  const [failure, setFailure] = useState("");
  const { data, error, reload } = useApiQuery(() => api.models.list(""), []);
  const added = data?.filter((item) => item.isCustom && item.isEnabled) ?? [];

  useEffect(() => {
    if (window.location.hash === "#custom-models") field.current?.focus();
  }, []);

  async function save(provider: string, raw: string, enabled: boolean) {
    if (pending || !raw) return;
    setPending(true);
    setNotice("");
    setFailure("");
    try {
      const { changed } = await api.models.setCustom(provider, raw, enabled, "");
      refreshData();
      if (enabled) setModelId("");
      setNotice(t(!enabled ? "removed" : changed ? "added" : "exists", { model: raw }));
    } catch (e) {
      setFailure(extractErrorMessage(e, t("error")));
    } finally {
      setPending(false);
    }
  }

  return (
    <section id="custom-models" aria-labelledby="custom-models-title">
      <GlassCard padding="lg">
        <h2 id="custom-models-title" className="font-display text-lg font-semibold text-white">
          {t("title")}
        </h2>
        <p className="mt-1 text-sm text-gray-400">{t("hint")}</p>
        <form
          className="mt-4 grid items-end gap-3 sm:grid-cols-[10rem_minmax(0,1fr)_auto]"
          onSubmit={(e) => {
            e.preventDefault();
            void save(CLI_TO_PROVIDER[cli], modelId.trim(), true);
          }}
        >
          <Select
            id="custom-model-provider"
            label={t("provider")}
            disabled={pending}
            value={cli}
            onChange={(e) => {
              setCli(e.target.value as RunnerCli);
              setNotice("");
              setFailure("");
            }}
          >
            {RUNNER_PROVIDER_PREFERENCE.map((key) => (
              <option key={key} value={key}>{CLI_PROVIDER_LABELS[key]}</option>
            ))}
          </Select>
          <Input
            id="custom-model-id"
            label={t("modelId")}
            ref={field}
            value={modelId}
            onChange={(e) => {
              setModelId(e.target.value);
              setNotice("");
              setFailure("");
            }}
            disabled={pending}
            placeholder={examples[cli]}
            autoComplete="off"
            spellCheck={false}
            className="font-mono"
            required
          />
          <Button type="submit" disabled={pending || !modelId.trim()}>{t("add")}</Button>
        </form>
        {notice && <p role="status" className="mt-3 break-words text-sm text-emerald-300">{notice}</p>}
        {failure && <p role="alert" className="mt-3 text-sm text-red-400">{failure}</p>}
        {error != null && (
          <button type="button" onClick={reload} className="mt-3 text-sm text-amber-300">
            {t("retry")}
          </button>
        )}
        {added.length > 0 && (
          <ul className="mt-5 divide-y divide-white/10 border-t border-white/10">
            {added.map((item) => (
              <li key={item.id} className="flex items-center gap-3 py-2 text-sm">
                <span className="text-gray-400">{cliProviderLabel(cliForProvider(item.provider))}</span>
                <code className="min-w-0 flex-1 break-all text-gray-200">{item.name}</code>
                <Button
                  type="button"
                  size="sm"
                  variant="ghost"
                  disabled={pending}
                  aria-label={t("removeLabel", { model: item.name })}
                  onClick={() => void save(item.provider, item.name, false)}
                >
                  {t("remove")}
                </Button>
              </li>
            ))}
          </ul>
        )}
      </GlassCard>
    </section>
  );
}

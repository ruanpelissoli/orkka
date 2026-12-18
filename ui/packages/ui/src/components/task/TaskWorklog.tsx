import { useEffect, useState, useSyncExternalStore } from "react";
import { useTranslations } from "use-intl";
import { Button, GlassCard, Input } from "@/components/ui";
import { useClientApi } from "@/hooks/use-client-api";
import { api, extractErrorMessage } from "@/lib/api";
import { getDataVersion, subscribeDataRefresh } from "@/lib/data-refresh";
import type { WorklogCard } from "@/lib/types";

interface Props {
  taskId: string;
  publishedPrUrl?: string | null;
  canExecute: boolean;
}

export function TaskWorklog({ taskId, publishedPrUrl, canExecute }: Props) {
  const t = useTranslations("dashboard.worklog");
  const withToken = useClientApi();
  const revision = useSyncExternalStore(subscribeDataRefresh, getDataVersion, getDataVersion);
  const [card, setCard] = useState<WorklogCard | null>(null);
  const [workDate, setDate] = useState("");
  const [startTime, setStart] = useState("09:00");
  const [duration, setDuration] = useState<string | null>(null);
  const [step, setStep] = useState<"closed" | "edit" | "review">("closed");
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");
  const [reload, setReload] = useState(0);

  useEffect(() => {
    if (pending) return;
    let cancelled = false;
    withToken((token) => api.trackers.getWorklog(taskId, token))
      .then((next) => {
        if (!cancelled) setCard(next);
      })
      .catch(() => {
        if (!cancelled) setError("load");
      });
    return () => { cancelled = true; };
  }, [taskId, publishedPrUrl, revision, reload, withToken, pending]);

  if (!card && !error) return null;
  const jira = card?.kind === "jira";
  const minutes = duration ?? String(card?.suggestedMinutes ?? "");
  const valid = !!workDate && !!startTime && Number.isInteger(+minutes) &&
    +minutes > 0 && +minutes <= (card?.dailyLimitMinutes ?? 0);

  async function submit(checkOnly: boolean) {
    if (!card || pending || !canExecute || (checkOnly ? !card.canCheck : !card.canLog || !valid || step !== "review")) return;
    const { ticketKey, connectionId } = card;
    setError("");
    setPending(true);
    try {
      const result = await withToken((token) => api.trackers.confirmWorklog(taskId, {
        ticketKey, connectionId, workDate, startTime, minutes: +minutes, confirmed: true, checkOnly,
      }, token));
      setCard(result);
      setStep(result.canLog ? "edit" : "closed");
    } catch (err) {
      setError(extractErrorMessage(err, t("failed")));
      setStep("edit");
    } finally {
      setPending(false);
    }
  }

  return (
    <GlassCard padding="sm">
      <div className="space-y-3 text-xs">
        <div className="flex items-center justify-between gap-2">
          <h3 className="text-sm font-medium text-gray-100">{t("title")}</h3>
          {card && <span className="break-all text-gray-400">{card.ticketKey}</span>}
        </div>
        {error === "load" ? (
          <Button size="sm" variant="ghost" onClick={() => { setError(""); setReload((v) => v + 1); }}>
            {t("reload")}
          </Button>
        ) : error && <p role="alert" className="text-amber-300">{error}</p>}
        {card && canExecute && card.canLog && (
          <>
            <p className="leading-relaxed text-gray-400">{t(jira ? "jira" : "localOnly", { max: card.dailyLimitMinutes })}</p>
            {step === "closed" ? (
              <Button size="sm" onClick={() => setStep("edit")}>{t("open")}</Button>
            ) : step === "edit" ? (
              <>
                <div className="grid grid-cols-2 gap-2">
                  <Input type="date" label={t("date")} value={workDate} onChange={(e) => setDate(e.target.value)} />
                  <Input type="time" label={t("start")} value={startTime} onChange={(e) => setStart(e.target.value)} />
                </div>
                <Input type="number" min={1} max={card.dailyLimitMinutes} step={1} label={t("actual")}
                  value={minutes} onChange={(e) => setDuration(e.target.value)} />
                <div className="flex flex-wrap gap-2">
                  <Button size="sm" disabled={!valid} onClick={() => setStep("review")}>{t("review")}</Button>
                  <Button size="sm" variant="ghost" onClick={() => setStep("closed")}>{t("cancel")}</Button>
                </div>
              </>
            ) : (
              <>
                <div className="space-y-1 rounded-md border border-white/10 bg-white/[0.03] p-3">
                  <p className="font-medium text-white">{workDate} · {startTime} · {minutes} min</p>
                  {jira && card.account && <p className="break-all text-gray-300">{card.account}</p>}
                  <p className="leading-relaxed text-gray-300">{t(jira ? "confirmJira" : "confirmLocal")}</p>
                </div>
                <div className="flex flex-wrap gap-2">
                  <Button size="sm" loading={pending} disabled={pending || !valid} onClick={() => void submit(false)}>
                    {t(jira ? "post" : "save")}
                  </Button>
                  <Button size="sm" variant="ghost" disabled={pending} onClick={() => setStep("edit")}>{t("edit")}</Button>
                </div>
              </>
            )}
          </>
        )}
        {!!card?.history.length && (
          <ol aria-label={t("history")} className="max-h-56 space-y-2 overflow-y-auto" aria-live="polite">
            {card.history.map((entry, i) => (
              <li key={entry.recordedAt + i} className="space-y-1 border-t border-white/10 pt-2">
                <p className={entry.status === "posted" || entry.status === "local" ? "text-emerald-300" : "text-gray-300"}>
                  {t(entry.status)}
                </p>
                {entry.status !== "existing" && (
                  <p className="text-gray-400">{entry.workDate} · {entry.startTime} · {entry.minutes} min</p>
                )}
                {entry.error && <p role="alert" className="break-words text-amber-300">{entry.error}</p>}
              </li>
            ))}
          </ol>
        )}
        {card?.canCheck && canExecute && (
          <Button size="sm" loading={pending} disabled={pending} onClick={() => void submit(true)}>{t("check")}</Button>
        )}
      </div>
    </GlassCard>
  );
}

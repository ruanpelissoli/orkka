import { useState } from "react";
import { useTranslations } from "use-intl";
import { Button, GlassCard } from "@/components/ui";
import { useClientApi } from "@/hooks/use-client-api";
import { api, extractErrorMessage } from "@/lib/api";
import type { ProjectAgent, ProjectRepo, Task } from "@/lib/types";
import { RepoAgentPreview } from "./RepoAgentPreview";

interface Props {
  task: Task;
  repos: ProjectRepo[];
  agents?: ProjectAgent[];
  onChanged: () => void;
}

export function ExtendTaskRepositories({ task, repos, agents, onChanged }: Props) {
  const t = useTranslations("dashboard.extendRepos");
  const withToken = useClientApi();
  const [picked, setPicked] = useState<string[]>([]);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");

  if (!task.repoId || task.groupId || task.isArchived || task.isMerged || task.isInteractive ||
      task.trialPlan || task.ownershipLost || task.localOnly || task.pendingSpec ||
      task.currentLane === "Drafting" || repos.length < 2) return null;
  const others = repos.filter((repo) => repo.id !== task.repoId);
  const order = picked.filter((id) => others.some((repo) => repo.id === id));
  const names = [task.repoId, ...order].map((id) => repos.find((repo) => repo.id === id)?.name);

  async function extend() {
    if (!order.length || pending) return;
    setPending(true);
    setError("");
    try {
      await withToken((token) => api.tasks.extendRepositories(task.id, order, token));
      setPicked([]);
      onChanged();
    } catch (e) {
      setError(extractErrorMessage(e, t("error")));
    } finally {
      setPending(false);
    }
  }

  return (
    <GlassCard padding="sm">
      <details>
        <summary className="cursor-pointer text-sm font-medium text-cyan-300">{t("title")}</summary>
        <p className="mt-2 text-xs leading-relaxed text-gray-400">{t("hint")}</p>
        <ul className="my-3 space-y-2">
          {others.map((repo) => (
            <li key={repo.id}>
              <label className="flex cursor-pointer items-center gap-2 break-all text-sm text-gray-200">
                <input
                  type="checkbox"
                  aria-label={repo.name}
                  checked={order.includes(repo.id)}
                  disabled={pending}
                  onChange={(event) => {
                    const checked = event.target.checked;
                    setPicked((ids) => checked ? [...ids, repo.id] : ids.filter((id) => id !== repo.id));
                  }}
                />
                <span className="min-w-0 [overflow-wrap:anywhere]">
                  {repo.name}
                  <RepoAgentPreview agents={agents} repoId={repo.id} modelOverride={task.model} />
                </span>
              </label>
            </li>
          ))}
        </ul>
        {order.length > 0 && (
          <p className="mb-3 break-words text-xs text-gray-300">{names.join(" → ")}</p>
        )}
        {error && <p role="alert" className="mb-2 text-xs text-red-400">{error}</p>}
        <Button type="button" size="sm" disabled={pending || !order.length} loading={pending} onClick={extend}>
          {t("queue")}
        </Button>
      </details>
    </GlassCard>
  );
}

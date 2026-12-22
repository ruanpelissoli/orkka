import { useState } from "react";
import { useTranslations } from "use-intl";
import { Button, GlassCard, Input } from "@/components/ui";
import { useClientApi } from "@/hooks/use-client-api";
import { api, extractErrorMessage } from "@/lib/api";
import type { Task } from "@/lib/types";

interface Props {
  task: Task;
  onChanged: (branch: string) => void;
}

export function TaskBranchChange({ task, onChanged }: Props) {
  const t = useTranslations("dashboard.taskBranch");
  const withToken = useClientApi();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState("");
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");
  const [saved, setSaved] = useState("");

  const current = task.branchName;
  const waiting = task.status === "WaitingAnswer" && task.currentLane === "PendingQuestions";
  if ((!waiting && task.status !== "Blocked") || !task.repoId || !current || task.isMerged ||
      task.prUrl || task.publishedPrUrl || task.storyOrder != null || task.storyKey ||
      task.ownershipLost || task.pendingSpec || task.isArchived || task.isInteractive || task.localOnly) return null;

  const branch = draft.trim();
  const valid = /^(feature|hotfix|breaking)\/[A-Za-z0-9._/-]+$/.test(branch)
    && !branch.includes("..")
    && branch.split("/").every((part) => part && !part.startsWith(".") && !part.endsWith(".") && !/\.lock$/i.test(part))
    && branch.toLowerCase() !== current.toLowerCase();

  async function change() {
    if (!valid || !current || pending) return;
    setPending(true);
    setError("");
    try {
      await withToken((token) => api.tasks.changeBranch(task.id, current, branch, token));
      setEditing(false);
      setSaved(branch);
      onChanged(branch);
    } catch (e) {
      setError(extractErrorMessage(e, t("error")));
    } finally {
      setPending(false);
    }
  }

  return (
    <GlassCard padding="sm" className="space-y-2 [overflow-wrap:anywhere]">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="text-label">{t("label")}</span>
        {!editing && (
          <Button size="sm" type="button" onClick={() => {
            setEditing(true);
            setDraft("");
            setError("");
          }}>
            {t("change")}
          </Button>
        )}
      </div>
      <code className="block text-xs text-gray-300">{current}</code>
      {editing ? (
        <form className="space-y-2" onSubmit={(event) => { event.preventDefault(); void change(); }}>
          <Input
            id={`task-branch-${task.id}`}
            label={t("newName")}
            value={draft}
            onChange={(e) => { setDraft(e.target.value); setError(""); }}
            placeholder="feature/PROJECT-123-short-description"
            maxLength={200}
            autoComplete="off"
            spellCheck={false}
            disabled={pending}
            error={error || (branch && !valid ? t("invalid") : undefined)}
            className="font-mono text-xs"
          />
          <p className="text-xs text-gray-400">{t("hint")}</p>
          <div className="flex flex-wrap gap-2">
            <Button type="submit" size="sm" disabled={!valid || pending}>
              {pending ? t("checking") : t("apply")}
            </Button>
            <Button type="button" size="sm" variant="ghost" disabled={pending} onClick={() => setEditing(false)}>
              {t("cancel")}
            </Button>
          </div>
        </form>
      ) : saved === current && (
        <p role="status" className="text-xs text-emerald-300">{t(waiting ? "answer" : "retry")}</p>
      )}
    </GlassCard>
  );
}

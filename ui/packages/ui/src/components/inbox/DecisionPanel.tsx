import { useEffect, useState } from "react";
import { Link } from "@/i18n/navigation";
import { api } from "@/lib/api";
import type { InboxItem, Task, TaskMessage, TaskPlan } from "@/lib/types";
import { useClientApi } from "@/hooks/use-client-api";
import { Markdown } from "@/components/ui";
import { EvidencePanel } from "@/components/task/EvidencePanel";
import { inboxItemHref } from "./inbox-routes";

function Verification({ task }: { task: Task }) {
  const criteria = task.description?.split(/(?:^|\n)#+\s*acceptance criteria\s*:?\s*\n/i)[1]
    ?.split(/\n#+\s/)[0].split("\n").map((line) => line.replace(/^[-*]\s*(?:\[[ x]\]\s*)?/i, "").trim()).filter(Boolean);
  let check: { command: string; status: string; head?: string; at: string } | null = null;
  try { check = JSON.parse(task.verificationJson ?? "null"); } catch { /* No usable check. */ }
  return (
    <div className="space-y-2">
      <h3 className="font-semibold">Verification</h3>
      {check ? (
        <div className="rounded bg-white/5 p-3">
          <p><code>{check.command}</code> · {check.status}</p>
          <p className="text-xs text-gray-400">{check.head?.slice(0, 10) || "Unknown commit"} · {new Date(check.at).toLocaleString()}</p>
          {task.forgeHead && check.head !== task.forgeHead && <p className="text-amber-300">Check does not match the latest known PR commit.</p>}
        </div>
      ) : <p className="text-gray-400">No recorded check for this task.</p>}
      {criteria?.map((line, i) => <p key={i}><span className="text-amber-300">Unverified</span> · {line}</p>)}
      <EvidencePanel taskId={task.id} />
    </div>
  );
}

type Details = { task: Task; plan: TaskPlan | null; question?: TaskMessage };

export function DecisionPanel({ item, onDone }: { item: InboxItem; onDone: () => Promise<void> }) {
  const withToken = useClientApi();
  const { taskId, kind } = item;
  const [details, setDetails] = useState<Details>();
  const [reply, setReply] = useState("");
  const [error, setError] = useState("");
  const [saving, setSaving] = useState(false);
  useEffect(() => {
    let alive = true;
    void withToken(async (token) => {
      const [task, plan, messages] = await Promise.all([
        api.tasks.get(taskId, token),
        kind === "plan_approval" ? api.plans.latest(taskId, token) : null,
        kind === "question" ? api.messages.list(taskId, token) : [],
      ]);
      const question = messages.filter((m) => m.messageType.toLowerCase() === "question").at(-1);
      if (alive) setDetails({ task, plan, question });
    }).catch(() => { if (alive) setError("Could not load this decision. Open the task for details."); });
    return () => { alive = false; };
  }, [withToken, taskId, kind]);

  const { task, plan, question } = details ?? {};
  async function submit(action: string, expected: string | null = null) {
    if (saving || !task) return;
    setSaving(true);
    setError("");
    try {
      await withToken(async (token) => {
        if (plan && (action === "Approved" || action === "Rejected")) {
          await api.plans.review(taskId, plan.id, { decision: action, feedback: reply.trim() || undefined }, token);
        } else if (action === "answer") {
          await api.messages.send(taskId, { content: reply.trim(), messageType: "answer" }, token);
        } else {
          await api.delivery.decide(taskId, action, expected, token);
        }
      });
      await onDone();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not save. Refresh and try again.");
    } finally { setSaving(false); }
  }

  const button = (label: string, action: string, expected?: string | null, disabled = false) => (
    <button type="button" disabled={saving || disabled} onClick={() => void submit(action, expected)}
      className="mr-2 mt-2 rounded-lg border border-white/15 px-3 py-2 text-sm text-cyan-200 hover:bg-white/10 disabled:opacity-40">
      {label}
    </button>
  );
  const input = (label: string) => (
    <textarea value={reply} onChange={(e) => setReply(e.target.value)} rows={3} aria-label={label}
      placeholder={label} className="mt-2 w-full rounded-lg border border-white/10 bg-black/20 p-3" />
  );

  return (
    <aside aria-label="Task decision" className="min-w-0 space-y-4 break-words rounded-2xl border border-white/10 bg-white/[.025] p-5 text-sm text-gray-200">
      <div>
        <p className="text-xs text-gray-400">{item.projectName} · {item.code} · {item.lane}</p>
        <h2 className="mt-1 text-lg font-semibold text-white">{item.title}</h2>
      </div>
      {!details && !error && <p>Loading task…</p>}
      {task && (
        <>
          {kind === "plan_approval" && plan && (
            <div className="space-y-2">
              <Markdown>{plan.content.summary}</Markdown>
              <Markdown>{plan.content.approach}</Markdown>
              {plan.content.filesChanged?.map((file) => (
                <p key={file.path}><code>{file.path}</code> · {file.action} · {file.description}</p>
              ))}
              {task.trialPlan ? <p>This trial ends with the plan.</p> : (
                <div>
                  {input("Feedback for the planner")}
                  {button("Approve plan", "Approved")}
                  {button("Request changes", "Rejected", null, !reply.trim())}
                </div>
              )}
            </div>
          )}
          {kind === "question" && question && (
            <div>
              <p className="whitespace-pre-wrap">{question.content}</p>
              {task.repoId && !Object.keys(question.metadata ?? {}).length && (
                <>{input("Your answer")}{button("Answer and resume", "answer", null, !reply.trim())}</>
              )}
            </div>
          )}
          {kind === "ownership" && (
            <div>
              <p>The ticket was reassigned. Publication and tracker updates are paused.</p>
              {button("Hand off", "handoff")}{button("Continue locally", "local")}{button("Archive", "archive")}
            </div>
          )}
          {kind === "scope_change" && (
            <div className="space-y-2">
              <h3>Current requirements</h3><p className="whitespace-pre-wrap text-gray-400">{task.description}</p>
              <h3>Updated requirements</h3><p className="whitespace-pre-wrap">{task.pendingSpec}</p>
              {button("Keep current plan", "keep", task.pendingSpec)}
              {!task.isMerged && !task.publishedPrUrl && button("Replan", "replan", task.pendingSpec)}
            </div>
          )}
          {kind === "external_blocker" && (
            <div><p>Waiting on {task.externalBlockedBy}</p>{button("Proceed despite blockers", "override", task.externalBlockedBy)}</div>
          )}
          {kind === "tracker_sync" && <p className="whitespace-pre-wrap">{task.externalSyncError}</p>}
          {kind === "forge_feedback" && (
            <div>
              <p className="whitespace-pre-wrap">{task.forgeFeedback}</p>
              {task.storyOrder == null && task.forgeHead && task.branchName && !task.localOnly && task.currentLane === "Done" &&
                button("Start a revision on this branch", "follow", task.forgeFeedback)}
              {button("I'll handle this", "dismiss", task.forgeFeedback)}
            </div>
          )}
          {["code_review", "qa_review", "verification", "forge_feedback", "merge_failed"].includes(kind) && <Verification task={task} />}
          {task.trialPlan && button("Archive trial", "archive")}
        </>
      )}
      {error && <p role="alert" className="text-amber-300">{error}</p>}
      <Link href={inboxItemHref(item)} className="inline-block text-cyan-300 hover:underline">
        {kind === "code_review" ? "Review changes" : "Open task"} →
      </Link>
    </aside>
  );
}

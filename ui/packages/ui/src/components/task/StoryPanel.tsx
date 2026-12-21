import { useTranslations } from "use-intl";
import { TaskGroupMemberRow } from "./TaskGroupMemberRow";
import { cn } from "@/lib/utils";
import { GlassCard } from "@/components/ui";
import type { TaskGroup, TaskGroupBranch } from "@/lib/types";

/**
 * A tracker Story, seen whole: its sub-tasks in order (landed / this one / pending), the one
 * branch they all commit on, and the one pull request per repository that the story becomes —
 * a draft after the first sub-task lands, ready for review after the last.
 */

interface StoryPanelProps {
  group: TaskGroup;
  projectId: string;
  currentTaskId?: string | null;
}

function PullRequestRow({ branch }: { branch: TaskGroupBranch }) {
  const t = useTranslations("dashboard.taskGroup");
  const label =
    branch.prState === "draft"
      ? t("prDraft")
      : branch.prState === "ready"
        ? t("prReady")
        : branch.prState === "merged"
          ? t("prMerged")
          : branch.prState === "closed"
            ? t("prClosed")
            : null;

  return (
    <li className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs" data-testid="story-pr">
      {branch.repoName && <span className="w-full text-gray-400">{branch.repoName}</span>}
      {branch.prUrl ? (
        <a
          href={branch.prUrl}
          target="_blank"
          rel="noreferrer"
          className="min-w-0 grow basis-36 text-primary-300 hover:text-primary-200"
        >
          {branch.prUrl}
        </a>
      ) : (
        <span className="min-w-0 flex-1 text-gray-400">
          {branch.prState === "merged" ? t("storyFolder") : t("storyNoPr")}
        </span>
      )}
      {label && branch.prUrl && (
        <span
          className={cn(
            "max-w-full rounded-full px-2 py-0.5 font-medium",
            branch.prState === "ready" || branch.prState === "merged"
              ? "bg-emerald-500/10 text-emerald-300"
              : branch.prState === "closed"
                ? "bg-red-500/10 text-red-300"
                : "bg-white/[0.06] text-gray-300"
          )}
        >
          {label}
        </span>
      )}
    </li>
  );
}

function StoryPanel({ group, projectId, currentTaskId }: StoryPanelProps) {
  const t = useTranslations("dashboard.taskGroup");
  const members = [...group.members].sort((a, b) => (a.storyOrder ?? 0) - (b.storyOrder ?? 0));
  const branches = group.branches ?? [];

  return (
    <GlassCard padding="md" className="[overflow-wrap:anywhere]" data-testid="story-panel">
      <div className="mb-2 flex items-start justify-between gap-3">
        <div className="min-w-0">
          <h4 className="text-label">{t("storyTitle")}</h4>
          <p className="mt-0.5 text-sm text-gray-300">
            {group.externalKey && group.externalUrl ? (
              <a
                href={group.externalUrl}
                target="_blank"
                rel="noreferrer"
                className="mr-1.5 font-mono text-xs text-primary-300 hover:text-primary-200"
              >
                {group.externalKey}
              </a>
            ) : null}
            {group.title}
          </p>
        </div>
      </div>
      <p className="mb-3 text-xs text-gray-400">{t("storyIntro")}</p>

      <ol className="space-y-2">
        {members.map((member) => (
          <TaskGroupMemberRow
            key={member.id}
            member={member}
            projectId={projectId}
            current={member.id === currentTaskId}
            story
          />
        ))}
      </ol>

      {group.branchName && (
        <div className="mt-3">
          <span className="text-label">{t("storyBranch")}</span>
          <p className="mt-0.5 font-mono text-xs text-gray-300" data-testid="story-branch">
            {group.branchName}
          </p>
        </div>
      )}

      <div className="mt-3">
        <span className="text-label">{t("storyPullRequest")}</span>
        {branches.length > 0 ? (
          <ul className="mt-1 space-y-1">
            {branches.map((branch) => (
              <PullRequestRow key={branch.repoId} branch={branch} />
            ))}
          </ul>
        ) : (
          <p className="mt-0.5 text-xs text-gray-400">{t("storyNoPr")}</p>
        )}
      </div>
    </GlassCard>
  );
}

export { StoryPanel };

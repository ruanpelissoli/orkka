import { useTranslations } from "use-intl";
import { useLabels } from "@/hooks/use-labels";
import { Link } from "@/i18n/navigation";
import type { TaskGroupMember } from "@/lib/types";
import { cn } from "@/lib/utils";

interface TaskGroupMemberRowProps {
  member: TaskGroupMember;
  projectId: string;
  current: boolean;
  story?: boolean;
}

const MARKERS = { landed: "✓", current: "▶", pending: "○" } as const;

/** The sidebar is only 340px wide even on desktop. Give the title and repository
 * the full row and let the status move below the code if the two don't fit. */
export function TaskGroupMemberRow({ member, projectId, current, story = false }: TaskGroupMemberRowProps) {
  const t = useTranslations("dashboard.taskGroup");
  const tBranch = useTranslations("dashboard.defaultBranchPicker");
  const labels = useLabels();
  const state = member.isMerged ? "landed" : current ? "current" : "pending";
  const stuck = !story && (member.prClosed || member.mergeFailureReason != null);
  const status = member.isMerged
    ? t(story ? "storyLanded" : "merged")
    : stuck ? t("stuck") : labels.lane(member.currentLane);

  return (
    <li data-testid={story ? "story-member" : undefined} data-state={story ? state : undefined}>
      <Link
        href={`/p/${projectId}/tasks/${member.number}`}
        aria-current={current ? "page" : undefined}
        className={cn(
          "group block space-y-1 rounded-lg px-2.5 py-2 text-xs [overflow-wrap:anywhere]",
          "transition-colors focus-visible:outline-2 focus-visible:outline-primary-400",
          current
            ? "bg-primary-500/10 ring-1 ring-inset ring-primary-400/20 hover:bg-primary-500/15"
            : "bg-white/[0.025] hover:bg-white/[0.06]"
        )}
      >
        <span className="flex flex-wrap items-center justify-between gap-x-2 gap-y-1">
          <span className="flex min-w-0 items-center gap-1.5">
            {story && (
              <span
                role="img"
                aria-label={state === "landed" ? t("storyLanded") : current ? t("storyCurrent") : t("storyPending")}
                className={state === "landed" ? "text-emerald-300" : current ? "text-primary-300" : "text-gray-400"}
              >
                {MARKERS[state]}
              </span>
            )}
            <span className={cn("min-w-0 font-mono", current ? "text-primary-300" : "text-gray-400")}>
              {member.code}
            </span>
          </span>
          <span
            className={cn(
              "max-w-full rounded-full px-2 py-0.5 text-xs font-medium",
              member.isMerged
                ? "bg-emerald-500/10 text-emerald-300"
                : stuck ? "bg-red-500/10 text-red-300" : "bg-white/[0.06] text-gray-300"
            )}
          >
            {status}
          </span>
        </span>
        <span className="block font-medium leading-5 text-gray-200 group-hover:text-white">
          {member.title}
        </span>
        {member.repoName && (
          <span className="flex items-start gap-1.5 text-gray-400">
            <span
              className="mt-1 h-2 w-2 shrink-0 rounded-full"
              style={{ backgroundColor: member.repoColor ?? "#6b7280" }}
              aria-hidden
            />
            <span className="min-w-0">
              <span>{member.repoName}</span>
              {member.baseBranch && (
                <span className="text-gray-400">
                  <span aria-hidden> → </span>
                  <span className="sr-only"> {tBranch("heading")} </span>
                  <code className="text-gray-300">{member.baseBranch}</code>
                </span>
              )}
            </span>
          </span>
        )}
      </Link>
    </li>
  );
}

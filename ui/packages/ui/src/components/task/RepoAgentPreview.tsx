import { DEV_AGENT_ROLE_KEYS, DEV_ROLE_PRIORITY, requiresRepoLink } from "@/lib/constants";
import type { ProjectAgent } from "@/lib/types";

/** Match DevAgentSelection.FindDevAgent for the given repository, ignoring any
 * explicit pin on another member of the same ticket. */
export function findDefaultDevAgent(agents: readonly ProjectAgent[], repoId: string): ProjectAgent | null {
  const candidates = agents
    .filter((a) => DEV_AGENT_ROLE_KEYS.has(a.role))
    .filter((a) => !requiresRepoLink(a.role) || (repoId && a.repoIds.includes(repoId)))
    .sort((a, b) => DEV_ROLE_PRIORITY.indexOf(a.role) - DEV_ROLE_PRIORITY.indexOf(b.role));
  return (
    (repoId ? candidates.find((a) => a.repoIds.includes(repoId)) : undefined) ??
    candidates.find((a) => a.repoIds.length === 0) ??
    candidates[0] ?? null
  );
}

interface Props {
  agents?: readonly ProjectAgent[];
  repoId: string;
  modelOverride?: string | null;
}

export function RepoAgentPreview({ agents = [], repoId, modelOverride }: Props) {
  const agent = findDefaultDevAgent(agents, repoId);
  if (!agent) return null;
  const model = modelOverride || agent.model;
  return (
    <span className="block text-xs leading-relaxed text-gray-400 [overflow-wrap:anywhere]">
      {agent.name}{model && " · " + model}
    </span>
  );
}

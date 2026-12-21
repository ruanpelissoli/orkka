namespace Orkka.Modules.Agents.Features.TaskChat;

using Orkka.Modules.Agents.Contracts;
using Orkka.Modules.Agents.Domain;
using Orkka.Modules.Tasks.Contracts;

/// <summary>
/// Who answers in a task's Discuss chat by default: the agent working the task now
/// (<c>CurrentAgentId</c>); otherwise the lane's agent — the PM before planning, the task's
/// dev agent after (its assigned agent, else the project's dev agent). The UI may pick any of
/// the project's agents instead.
/// </summary>
public static class TaskChatAgentSelector
{
    public static ProjectAgent? Select(TaskSnapshot task, IReadOnlyList<ProjectAgent> agents)
    {
        if (agents.Count == 0)
            return null;

        if (task.CurrentAgentId is { } current && agents.FirstOrDefault(a => a.Id == current) is { } working)
            return working;

        if (IsBeforePlanning(task))
            return ByRole(agents, AgentRole.PM) ?? DevAgent(task, agents) ?? agents[0];

        return DevAgent(task, agents) ?? ByRole(agents, AgentRole.PM) ?? agents[0];
    }

    /// <summary>Drafting/Ready, or questions asked from there (the PM's review or the repo
    /// routing question) — the PM's side of the pipeline.</summary>
    internal static bool IsBeforePlanning(TaskSnapshot task) => task.CurrentLane switch
    {
        Lane.Drafting or Lane.Ready => true,
        Lane.PendingQuestions => task.QuestionSourceLane is null or Lane.Drafting or Lane.Ready,
        _ => false,
    };

    private static ProjectAgent? DevAgent(TaskSnapshot task, IReadOnlyList<ProjectAgent> agents)
    {
        if (task.AssignedAgentId is { } assigned && agents.FirstOrDefault(a => a.Id == assigned) is { } picked)
            return picked;

        var selected = DevAgentSelection.FindDevAgent(agents.Select(a => a.ToSummary()).ToList(), task.RepoId);
        return selected is null ? null : agents.First(a => a.Id == selected.Id);
    }

    private static ProjectAgent? ByRole(IReadOnlyList<ProjectAgent> agents, AgentRole role)
        => agents.Where(a => a.Role == role).OrderByDescending(a => a.IsDefault).FirstOrDefault();
}

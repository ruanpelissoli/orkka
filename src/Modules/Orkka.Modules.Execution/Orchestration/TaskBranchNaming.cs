namespace Orkka.Modules.Execution.Orchestration;

using System.Text.Json;

/// <summary>Choose the head ref once, before creating the worktree. Push and PR creation
/// both use the stored result, even if a project changes its policy during review.</summary>
internal static class TaskBranchNaming
{
    internal static async Task<string> ResolveBaseAsync(
        ITasksApi tasks, TaskSnapshot task, RepoSummary repo, CancellationToken ct = default)
    {
        if (task.BaseBranch is { } recorded)
            return recorded;
        if (task.StoryOrder is not null && task.GroupId is { } groupId
            && await tasks.GetStoryAsync(groupId, ct) is { } story)
            return story.BaseBranchFor(repo.Id) ?? repo.DefaultBranch;
        return repo.DefaultBranch;
    }

    internal static async Task<string> ResolveAsync(
        ITasksApi tasks, ProjectSummary? project, TaskSnapshot task,
        Func<Task<string?>> readSourceTemplate, CancellationToken ct = default)
    {
        if (task.BranchName is { } branch)
            return branch;
        // A reset story member must resume the previous member's work.
        if (task.GroupId is not null && task.StoryOrder is not null
            && await tasks.GetStoryForTaskAsync(task.Id, ct) is { BranchName.Length: > 0 } story)
            return story.BranchName;

        var settings = project?.Settings;
        var prefix = settings?.BranchPrefix;
        var group = prefix is not null && task.GroupId is { } groupId && task.StoryOrder is null
            ? await tasks.GetCrossRepoBranchSourceAsync(groupId, ct) : null;
        var source = group ?? new TaskBranchSource(
            task.Number, task.Title, task.ExternalKey, task.Type, task.Tags, task.IsTrackerFollowUp);
        var localKey = string.IsNullOrWhiteSpace(project?.Key)
            ? $"task-{task.Id}" : $"{project.Key}-{source.Number}";

        // A reset leaves the previous remote branch in place. Reusing it would resume
        // that work instead of starting fresh. Follow-up tickets need distinct refs too.
        var reset = task.ResetCount > 0 ? $"-r{task.ResetCount}" : "";
        if (prefix is null && source.ExternalKey is null)
            return $"orkka/{localKey}{reset}";

        var template = prefix is null ? await readSourceTemplate() : null;
        var name = TrackerBranchName.Render(template, source.Type, source.ExternalKey ?? localKey, source.Title,
            prefix, settings?.IncludeBranchDescription ?? true, prefix == "auto" ? Labels(source.Tags) : null);
        var followUp = source.IsTrackerFollowUp ? $"-follow-up-{source.Number}" : "";
        name ??= prefix is null ? $"orkka/{localKey}" : TrackerBranchName.Render(
            null, source.Type, localKey, source.Title, prefix, settings!.IncludeBranchDescription, Labels(source.Tags));
        return $"{name}{followUp}{reset}";
    }

    private static string[] Labels(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags)) return [];
        try { return JsonSerializer.Deserialize<string[]>(tags) ?? []; }
        catch (JsonException) { return []; }
    }
}

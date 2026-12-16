namespace Orkka.Modules.Tasks.Infrastructure.Services;

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.SourceControl.Contracts;
using Orkka.Modules.Tasks.Contracts;
using Orkka.SharedKernel.Utilities;

/// <summary>Poll only Orkka-published PRs, independent of tracker configuration. No webhooks or daemon.</summary>
internal sealed class ForgeMonitor(IServiceScopeFactory scopes, ILogger<ForgeMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await SweepAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning(ex, "PR refresh failed"); }
        }
    }

    internal async Task SweepAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var due = DateTimeOffset.UtcNow.AddMinutes(-10);
        var requests = await db.Tasks.AsNoTracking().IgnoreQueryFilters()
            .Where(t => !t.IsArchived && !t.IsMerged && t.PublishedPrUrl != null && t.RepoId != null
                && t.ResetRequestedAt == null && (t.ForgeCheckedAt == null || t.ForgeCheckedAt < due))
            .OrderBy(t => t.ForgeCheckedAt)
            .Select(t => new { t.OrgId, Repo = t.RepoId!.Value, Owner = t.RunnerUserId ?? t.CreatedByUserId,
                Url = t.PublishedPrUrl! }).Take(60).ToListAsync(ct);
        foreach (var item in requests.Distinct().Take(12))
        {
            ct.ThrowIfCancellationRequested();
            await using var step = scopes.CreateAsyncScope();
            try { await ObserveAsync(step.ServiceProvider, item.OrgId, item.Repo, item.Owner, item.Url, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { logger.LogWarning(ex, "Could not refresh pull request for repository {Repo}", item.Repo); }
        }
    }

    internal static async Task ObserveAsync(IServiceProvider services, Ulid org, Ulid repoId, string? owner,
        string url, CancellationToken ct)
    {
        var db = services.GetRequiredService<TasksDbContext>();
        var api = services.GetRequiredService<ITasksApi>();
        var repo = await services.GetRequiredService<IProjectsApi>().GetRepoAsync(repoId, ct);
        ForgeObservation? observation = null;
        try
        {
            var raw = repo is null ? null : await services.GetRequiredService<ILocalRepoGitOps>()
                .GetPullRequestStateAsync(org, repoId, owner, url, repo.ForgeKind, repo.CliAccount, ct);
            observation = raw switch
            {
                "merged" or "closed" or "open" => new ForgeObservation(raw),
                { Length: > 0 } => JsonSerializer.Deserialize<ForgeObservation>(raw),
                _ => null
            };
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is JsonException or HttpRequestException or TimeoutException)
        { /* Keep the last known state when a CLI or the runner is unavailable. */ }

        var tasks = await db.Tasks.IgnoreQueryFilters().Where(t => t.OrgId == org && t.RepoId == repoId
            && t.PublishedPrUrl == url && !t.IsMerged && !t.IsArchived && t.ResetRequestedAt == null).ToListAsync(ct);
        foreach (var task in tasks)
        {
            task.ForgeCheckedAt = DateTimeOffset.UtcNow;
            task.ForgeCheckFailed = observation?.State is not ("open" or "merged" or "closed");
            if (task.ForgeCheckFailed) continue;
            var result = observation!;
            task.ForgeHead = result.Head ?? task.ForgeHead;
            task.ForgeFeedback = result.State == "open" ? result.Feedback : null;
            if (task.GroupId is { } group && task.StoryOrder != null)
                await api.SetGroupBranchForgeStateAsync(group, repoId, result.State, ct);
            if (result.State == "closed")
                await api.MarkPrClosedAsync(task.Id, ct);
            else
            {
                if (task.PrClosedAt != null)
                {
                    task.PrClosedAt = null;
                    task.MergeFailureReason = null;
                    task.CurrentLane = Lane.Done;
                    task.Status = Contracts.TaskStatus.Completed;
                }
                if (result.State == "merged")
                {
                    task.IntegratedAt = result.MergedAt ?? DateTimeOffset.UtcNow;
                    await api.MarkTaskMergedAsync(task.Id, ct: ct);
                    if (task.GroupId is { } groupId && task.StoryOrder == null)
                        await api.RefreshGroupMergeStatusAsync(groupId, ct);
                }
            }
        }
        await db.SaveChangesAsync(ct);
        foreach (var t in tasks)
            await services.GetRequiredService<ITaskNotifier>().SendTaskUpdatedAsync(t.ProjectId,
                new TaskUpdatedEvent(t.Id, null, null, t.Status.ToString(), t.CurrentLane.ToString(), null, DateTimeOffset.UtcNow));
    }
}

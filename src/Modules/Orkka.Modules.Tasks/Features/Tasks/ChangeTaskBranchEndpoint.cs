namespace Orkka.Modules.Tasks.Features.Tasks;

using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.SourceControl.Contracts;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Modules.Tasks.Infrastructure;
using Orkka.SharedKernel.Security;
using TaskStatus = Orkka.Modules.Tasks.Contracts.TaskStatus;

public sealed record ChangeTaskBranchRequest(string PreviousBranch, string Branch);

/// <summary>Recover a rejected branch without resetting the task or publishing its work.
/// Only a paused, unpublished task owned by this user can change its checkout.</summary>
public sealed class ChangeTaskBranchEndpoint(
    TasksDbContext db, ICurrentUser user, IProjectsApi projects, ITaskBranchSwitcher switcher, ITaskNotifier notifier)
    : Endpoint<ChangeTaskBranchRequest>
{
    public override void Configure() => Post("/api/tasks/{id:ulid}/branch");

    public override async Task HandleAsync(ChangeTaskBranchRequest req, CancellationToken ct)
    {
        if (!await PermissionGuard.AuthorizeAsync(user, this, Permission.TasksEdit)
            || !await PermissionGuard.AuthorizeAsync(user, this, Permission.TasksExecute))
            return;

        var id = Ulid.Parse(Route<string>("id"));
        var branch = req.Branch?.Trim() ?? "";
        if (!GitArgs.IsTaskBranch(branch) || string.IsNullOrWhiteSpace(req.PreviousBranch)
            || branch.Equals(req.PreviousBranch, StringComparison.OrdinalIgnoreCase))
        {
            ThrowError("Choose a different branch starting with feature/, hotfix/ or breaking/.");
            return;
        }

        var eligible = db.Tasks.Where(t => t.OrgId == user.OrgId && t.Id == id
            && (t.RunnerUserId ?? t.CreatedByUserId) == user.UserId
            && t.BranchName == req.PreviousBranch && t.RepoId != null
            && !t.IsArchived && !t.IsMerged && !t.HasAgentWorking && !t.IsInteractive
            && !t.OwnershipLost && !t.LocalOnly && t.PendingSpec == null
            && t.PrUrl == null && t.PublishedPrUrl == null && t.PrClosedAt == null
            && t.StoryOrder == null && (t.Group == null || t.Group.Kind != TaskGroupKind.Story)
            && (t.Status == TaskStatus.Blocked
                || t.Status == TaskStatus.WaitingAnswer && t.CurrentLane == Lane.PendingQuestions));
        var task = await eligible.AsNoTracking().SingleOrDefaultAsync(ct);
        if (task?.RepoId is not { } repoId)
        {
            ThrowError("Only your paused, unpublished tasks can switch branches. Refresh the task and try again.");
            return;
        }

        var repo = await projects.GetRepoAsync(repoId, ct);
        if (repo is null || repo.OrgId != user.OrgId || repo.ProjectId != task.ProjectId
            || branch.Equals(repo.DefaultBranch, StringComparison.OrdinalIgnoreCase)
            || branch.Equals(task.BaseBranch, StringComparison.OrdinalIgnoreCase)
            || await db.Tasks.AnyAsync(t => t.RepoId == repoId && t.Id != task.Id && t.BranchName == branch, ct))
        {
            ThrowError("Choose a branch that is not the base branch or assigned to another task.");
            return;
        }

        var result = await switcher.SwitchAsync(task.OrgId, repoId, id, user.UserId, req.PreviousBranch, branch, ct);
        if (result.IsFailure)
        {
            ThrowError(result.Error ?? "Could not change the task branch.");
            return;
        }

        // Recheck eligibility after the remote probe without holding a SQLite write lock
        // across it. Finish persistence even if the user closed the modal in the meantime.
        var changed = await eligible.Where(t => t.RepoId == repoId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.BranchName, branch), CancellationToken.None);
        if (changed != 1)
        {
            ThrowError("The task changed during the switch. Check the checkout before resuming it.");
            return;
        }

        await notifier.SendTaskUpdatedAsync(task.ProjectId, new TaskUpdatedEvent(
            id, null, null, null, null, null, DateTimeOffset.UtcNow));
        await Send.NoContentAsync(ct);
    }
}

namespace Orkka.Modules.Tasks.Features.Tasks;

using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.Tasks.Infrastructure;
using Orkka.Modules.Tasks.Infrastructure.Services;
using Orkka.SharedKernel.Security;

public sealed record ExtendTaskRepositoriesRequest(Ulid[] RepoIds);

/// <summary>Attach explicitly selected repositories to a submitted task, including a ticket
/// imported by an earlier version that abandoned its split. The original task stays in place.</summary>
public sealed class ExtendTaskRepositoriesEndpoint(
    TasksDbContext db, IProjectsApi projects, ICurrentUser user, CrossRepoSplitService splitter)
    : Endpoint<ExtendTaskRepositoriesRequest>
{
    public override void Configure() => Post("/api/tasks/{id:ulid}/repositories");

    public override async Task HandleAsync(ExtendTaskRepositoriesRequest req, CancellationToken ct)
    {
        if (!await PermissionGuard.AuthorizeAsync(user, this, Permission.TasksEdit)
            || !await PermissionGuard.AuthorizeAsync(user, this, Permission.TasksCreate)
            || !await PermissionGuard.AuthorizeAsync(user, this, Permission.TasksExecute))
            return;

        var id = Ulid.Parse(Route<string>("id"));
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == id && t.OrgId == user.OrgId, ct);
        if (task is null)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        if (task.RepoId is not { } primary || task.GroupId != null
            || task.RunnerUserId != null && task.RunnerUserId != user.UserId)
        {
            ThrowError("Choose a single-repository task assigned to your runner.");
            return;
        }

        var ids = (req.RepoIds ?? []).Prepend(primary).Distinct().ToList();
        var repos = (await projects.ListReposAsync(task.ProjectId, ct))
            .Where(r => r.OrgId == user.OrgId && r.ProjectId == task.ProjectId)
            .ToDictionary(r => r.Id);
        if (ids.Count < 2 || !ids.All(repos.ContainsKey))
        {
            ThrowError("Select at least one other repository in this project.");
            return;
        }

        if (!await splitter.ExtendAsync(task, ids.Select(i => repos[i]).ToList(), ct))
        {
            ThrowError("This task can no longer be extended. Refresh it and check its current state.");
            return;
        }
        await Send.NoContentAsync(ct);
    }
}

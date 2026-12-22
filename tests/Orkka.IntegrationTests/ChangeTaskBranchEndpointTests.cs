namespace Orkka.IntegrationTests;

using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Orkka.IntegrationTests.Fixtures;
using Orkka.IntegrationTests.Helpers;
using Orkka.Modules.Projects.Features.ProjectRepos;
using Orkka.Modules.Projects.Features.Projects;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Modules.Tasks.Features.Tasks;
using Orkka.Modules.Tasks.Infrastructure;
using Orkka.SharedKernel.Utilities;
using TaskStatus = Orkka.Modules.Tasks.Contracts.TaskStatus;

[Collection("Integration")]
public sealed class ChangeTaskBranchEndpointTests
{
    private sealed class Switcher : ITaskBranchSwitcher
    {
        public int Calls { get; private set; }
        public Task<Result> SwitchAsync(Ulid orgId, Ulid repoId, Ulid taskId, string owner,
            string previousBranch, string branch, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(branch == "feature/conflict" ? Result.Failure("Already exists.") : Result.Success());
        }
    }

    [Fact]
    public async Task APausedTask_CanCorrectItsSavedBranch_OnlyAfterTheRunnerSucceeds()
    {
        var switcher = new Switcher();
        await using var factory = new OrkkaApiFactory
        {
            ConfigureTestServices = services => services.AddSingleton<ITaskBranchSwitcher>(switcher),
        };
        await factory.InitializeAsync();
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/projects", new CreateProjectRequest("Branches", null));
        var project = (await created.Content.ReadFromJsonAsync<ProjectResponse>(TestJsonOptions.Default))!;
        var added = await client.PostAsJsonAsync($"/api/projects/{project.Id}/repos",
            new AddProjectRepoRequest("api", "https://github.com/test/api.git", "main", null));
        var repo = (await added.Content.ReadFromJsonAsync<ProjectRepoResponse>(TestJsonOptions.Default))!;
        var response = await client.PostAsJsonAsync($"/api/projects/{project.Id}/tasks",
            new CreateTaskRequest(repo.Id, "Add a field", "Create columns"));
        var task = (await response.Content.ReadFromJsonAsync<TaskResponse>(TestJsonOptions.Default))!;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var entity = await db.Tasks.SingleAsync(t => t.Id == task.Id);
        const string old = "orkka/APP-8-r1";
        const string next = "feature/SHOP-1234-add-field";
        entity.BranchName = old;
        entity.RunnerUserId = TestCurrentUser.TestUserId;
        entity.BaseBranch = "main";
        entity.CurrentLane = Lane.PendingQuestions;
        entity.Status = TaskStatus.WaitingAnswer;
        entity.QuestionSourceLane = Lane.Developing;
        entity.HasAgentWorking = true;
        await db.SaveChangesAsync();
        Task<HttpResponseMessage> Change(string branch) =>
            client.PostAsJsonAsync($"/api/tasks/{task.Id}/branch", new ChangeTaskBranchRequest(old, branch));

        (await Change(next)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        entity.HasAgentWorking = false;
        entity.PrUrl = "https://example.test/pr/1";
        await db.SaveChangesAsync();
        (await Change(next)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        entity.PrUrl = null;
        await db.SaveChangesAsync();
        foreach (var invalid in new[] { "main", "feature/", "feature/../target", "feature/key:main", "feature/key.lock" })
            (await Change(invalid)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        switcher.Calls.Should().Be(0);
        (await Change("feature/conflict")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await db.Entry(entity).ReloadAsync();
        entity.BranchName.Should().Be(old);
        var changed = await Change(next);
        changed.StatusCode.Should().Be(HttpStatusCode.NoContent, await changed.Content.ReadAsStringAsync());
        (await Change("hotfix/stale")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        switcher.Calls.Should().Be(2);
        var saved = (await scope.ServiceProvider.GetRequiredService<ITasksApi>().GetTaskSnapshotAsync(task.Id))!;
        saved.BranchName.Should().Be(next);
        saved.BaseBranch.Should().Be("main");
        saved.Status.Should().Be(TaskStatus.WaitingAnswer);
        saved.QuestionSourceLane.Should().Be(Lane.Developing);
    }
}

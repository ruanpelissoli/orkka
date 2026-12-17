namespace Orkka.Tests.Features.Tasks;

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.InMemory.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Orkka.Modules.Usage.Contracts;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Modules.Tasks.Domain;
using Orkka.Modules.Tasks.Infrastructure;
using Orkka.Modules.Tasks.Infrastructure.Services;
using Orkka.SharedKernel.Ai;
using TaskStatus = Orkka.Modules.Tasks.Contracts.TaskStatus;

/// <summary>
/// The split turns one spanning request into one task per repository plus the contract they
/// share. What it must never do is leave a group half-built: a member with no sibling sits
/// behind a merge gate waiting on tasks that will never exist, which looks exactly like a hung
/// pipeline. So every unusable reply has to end with the task running alone and the group closed.
/// </summary>
public sealed class CrossRepoSplitTests : IDisposable
{
    private readonly TasksDbContext _db;
    private readonly Ulid _orgId = Ulid.NewUlid();
    private readonly Ulid _projectId = Ulid.NewUlid();
    private readonly RepoSummary _api;
    private readonly RepoSummary _web;

    private string _modelReply = "";
    private bool _runnerOnline = true;

    public CrossRepoSplitTests()
    {
        var options = new DbContextOptionsBuilder<TasksDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            // The split writes its members and their edges in one transaction, and the in-memory
            // provider throws rather than no-opping on BeginTransaction. Suppressed rather than
            // worked around: these tests are about what the split DECIDES, and that the write is
            // atomic is a database guarantee the integration suite exercises for real.
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _db = new TasksDbContext(options, currentUser: null, eventBus: null);

        _api = Repo("api");
        _web = Repo("web");
    }

    public void Dispose() => _db.Dispose();

    private RepoSummary Repo(string name) => new(
        Ulid.NewUlid(), _projectId, _orgId, name, $"https://example.test/{name}.git",
        "main", "#000000", WorkspaceStatus.Ready);

    private CrossRepoSplitService BuildService()
    {
        // The creator's runner is the only model: there is no platform-key fallback.
        var runner = new Mock<IUserRunnerUtility>();
        runner
            .Setup(r => r.TryCompleteAsync(
                _orgId, It.IsAny<string?>(), It.IsAny<AnthropicRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _runnerOnline ? new AnthropicResponse { Text = _modelReply } : null);

        var projects = new Mock<IProjectsApi>();
        projects
            .Setup(p => p.ListReposAsync(_projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([_api, _web]);

        var numbers = new Mock<ITaskNumberService>();
        var next = 100;
        numbers
            .Setup(n => n.ReserveRangeAsync(_projectId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Ulid _, int count, CancellationToken _) => next += count);

        return new CrossRepoSplitService(
            runner.Object,
            Mock.Of<IUsageRecorder>(),
            _db,
            numbers.Object,
            Mock.Of<ITaskNotifier>(),
            projects.Object,
            Mock.Of<Orkka.Modules.SourceControl.Contracts.IRepoContextBuilder>(),
            // UtilityModel is derived from DefaultModel, so the override is what a test can set.
            Options.Create(new AnthropicOptions { DefaultModel = "test-model" }),
            NullLogger<CrossRepoSplitService>.Instance);
    }

    /// <summary>Seeds a submitted spanning task and its Splitting group, as the create endpoint
    /// and the submission service would leave them.</summary>
    private async Task<(TaskEntity Task, TaskGroup Group)> SeedSpanningTaskAsync(
        IEnumerable<Ulid>? spans = null)
    {
        var group = new TaskGroup
        {
            Id = Ulid.NewUlid(),
            OrgId = _orgId,
            ProjectId = _projectId,
            Title = "Add avatar upload",
            Request = "Users should be able to upload an avatar.",
            SpansRepoIdsJson = SpannedRepoIds.Serialize(spans ?? [_api.Id, _web.Id]),
            Status = TaskGroupStatus.Splitting,
        };
        _db.TaskGroups.Add(group);

        var task = new TaskEntity
        {
            Id = Ulid.NewUlid(),
            OrgId = _orgId,
            ProjectId = _projectId,
            GroupId = group.Id,
            RepoId = _api.Id,
            Number = 7,
            Title = "Add avatar upload",
            Description = "Users should be able to upload an avatar.",
            CurrentLane = Lane.Ready,
            Status = TaskStatus.InQueue,
        };
        _db.Tasks.Add(task);

        await _db.SaveChangesAsync();
        return (task, group);
    }

    private const string GoodReply = """
        {
          "contract": "### Endpoints\nPOST /api/users/{id}/avatar -> 201 {\"url\": string}",
          "parts": [
            { "repo": "api", "title": "Avatar upload endpoint", "description": "Server side.", "dependsOn": [] },
            { "repo": "web", "title": "Avatar upload screen", "description": "Client side.", "dependsOn": [0] }
          ]
        }
        """;

    [Fact]
    public async Task Split_CreatesOneTaskPerRepo_WithTheContractAndTheEdge()
    {
        var (task, group) = await SeedSpanningTaskAsync();
        _modelReply = GoodReply;

        await BuildService().SplitAsync(task.Id);

        var members = await _db.Tasks.Where(t => t.GroupId == group.Id).ToListAsync();
        members.Should().HaveCount(2);
        members.Select(m => m.RepoId).Should().BeEquivalentTo([_api.Id, _web.Id]);

        // The originating task keeps its number and identity — anything already linking to it
        // must keep working — while taking over its own repo's half.
        var primary = members.Single(m => m.Id == task.Id);
        primary.Number.Should().Be(7);
        primary.RepoId.Should().Be(_api.Id);
        primary.Title.Should().Be("Avatar upload endpoint");

        var sibling = members.Single(m => m.Id != task.Id);
        sibling.RepoId.Should().Be(_web.Id);
        // Submitted, not drafted: a sibling left in Drafting would hold the gate forever.
        sibling.Status.Should().Be(TaskStatus.InQueue);
        sibling.CurrentLane.Should().Be(Lane.Ready);

        var reloaded = await _db.TaskGroups.FirstAsync(g => g.Id == group.Id);
        reloaded.Status.Should().Be(TaskGroupStatus.Active);
        reloaded.Contract.Should().Contain("POST /api/users/{id}/avatar");

        var edge = await _db.TaskDependencies.SingleAsync();
        edge.TaskId.Should().Be(sibling.Id);
        edge.DependsOnTaskId.Should().Be(task.Id);
        // Manual, or the dependency analyzer drops it on its next run.
        edge.Source.Should().Be(DependencySource.Manual);
    }

    [Fact]
    public async Task SuccessfulTicketSplit_PreservesLatestRequirementsOnEveryMember()
    {
        var (task, group) = await SeedSpanningTaskAsync();
        task.ExternalRef = "jira:SHOP-7";
        task.Description = "The server must reject oversized uploads. See failed.png.";
        _db.TaskMessages.Add(new TaskMessage
        {
            Id = Ulid.NewUlid(), OrgId = _orgId, TaskId = task.Id,
            Role = "tracker", Content = "Regression on mobile", MessageType = MessageType.ExternalComment,
        });
        await _db.SaveChangesAsync();
        _modelReply = GoodReply;
        await BuildService().SplitAsync(task.Id);
        var members = await _db.Tasks.Where(t => t.GroupId == group.Id).ToListAsync();
        members.Should().HaveCount(2);
        group.Contract.Should().Contain("POST /api/users");
        members.Should().OnlyContain(m => m.Description != null && m.Description.Contains("See failed.png"));
    }

    [Theory]
    [InlineData("not JSON", true)]
    [InlineData("{}", false)]
    [InlineData("""{"contract":null,"parts":[]}""", true)]
    [InlineData("""{"contract":"X","parts":[{"repo":"api","description":"A"},{"repo":"unknown"}]}""", true)]
    [InlineData("""{"contract":"X","parts":[{"repo":"web","description":"B"}]}""", true)]
    public async Task IncompletePlan_QueuesEveryRequestedRepoInOrder(string reply, bool online)
    {
        var (task, group) = await SeedSpanningTaskAsync();
        task.ExternalRef = "jira:SHOP-7";
        task.WorkMode = "plan";
        task.RunnerUserId = "owner";
        await _db.SaveChangesAsync();
        _modelReply = reply;
        _runnerOnline = online;

        await BuildService().SplitAsync(task.Id);
        var members = await _db.Tasks.Where(t => t.GroupId == group.Id).OrderBy(t => t.Number).ToListAsync();
        members.Select(t => t.RepoId).Should().Equal(_api.Id, _web.Id);
        members[0].Id.Should().Be(task.Id);
        members[1].Number.Should().Be(101);
        members[1].ExternalRef.Should().BeNull();
        members[1].RunnerUserId.Should().Be("owner");
        members[1].WorkMode.Should().Be("plan");
        members[1].Description.Should().Contain("Users should be able to upload an avatar.");
        group.Status.Should().Be(TaskGroupStatus.Active);
        group.Contract.Should().Contain("api → web");
        var edge = await _db.TaskDependencies.SingleAsync();
        edge.TaskId.Should().Be(members[1].Id);
        edge.DependsOnTaskId.Should().Be(task.Id);
        (await _db.TaskMessages.SingleAsync()).Content.Should().Contain("Queued work");
    }

    [Fact]
    public async Task CancelledSplit_DoesNotCreateTasks()
    {
        var (task, group) = await SeedSpanningTaskAsync();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var act = () => BuildService().SplitAsync(task.Id, stop.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        (await _db.Tasks.CountAsync()).Should().Be(1);
        group.Status.Should().Be(TaskGroupStatus.Splitting);
    }

    [Fact]
    public async Task Split_KeepsTheFirstPart_WhenTheModelNamesARepoTwice()
    {
        var (task, _) = await SeedSpanningTaskAsync();
        _modelReply = """
            {
              "contract": "### Endpoints\nPOST /x",
              "parts": [
                { "repo": "api", "title": "First", "description": "d", "dependsOn": [] },
                { "repo": "api", "title": "Duplicate", "description": "d", "dependsOn": [] },
                { "repo": "web", "title": "Client", "description": "d", "dependsOn": [0] }
              ]
            }
            """;

        await BuildService().SplitAsync(task.Id);

        // Two tasks in one repo would share a worktree and a branch, and the second would
        // silently overwrite the first.
        var members = await _db.Tasks.Where(t => t.GroupId != null).ToListAsync();
        members.Should().HaveCount(2);
        members.Select(m => m.RepoId).Should().OnlyHaveUniqueItems();
        members.Single(m => m.RepoId == _api.Id).Title.Should().Be("First");
    }

    [Fact]
    public async Task Split_IsIdempotent_WhenMembersAlreadyExist()
    {
        var (task, group) = await SeedSpanningTaskAsync();
        _modelReply = GoodReply;
        var service = BuildService();

        await service.SplitAsync(task.Id);
        var afterFirst = await _db.Tasks.CountAsync();

        // A retry after the process died mid-split must not duplicate every sibling.
        await service.SplitAsync(task.Id);

        (await _db.Tasks.CountAsync()).Should().Be(afterFirst);
        (await _db.TaskGroups.FirstAsync(g => g.Id == group.Id)).Status
            .Should().Be(TaskGroupStatus.Active);
    }

    [Fact]
    public async Task Split_AbandonsWhenTheSpannedRepoIsGone()
    {
        // The repo was removed from the project between creation and submission.
        var (task, group) = await SeedSpanningTaskAsync([_api.Id, Ulid.NewUlid()]);
        _modelReply = GoodReply;

        await BuildService().SplitAsync(task.Id);

        (await _db.Tasks.FirstAsync(t => t.Id == task.Id)).GroupId.Should().BeNull();
        (await _db.TaskGroups.FirstAsync(g => g.Id == group.Id)).Status
            .Should().Be(TaskGroupStatus.Cancelled);
    }
}

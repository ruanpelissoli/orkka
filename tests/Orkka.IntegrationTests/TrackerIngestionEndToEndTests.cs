namespace Orkka.IntegrationTests;

using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Orkka.IntegrationTests.Fixtures;
using Orkka.IntegrationTests.Helpers;
using Orkka.LocalRunner.Contracts;
using Orkka.Modules.Execution.Orchestration;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.Projects.Features.ProjectRepos;
using Orkka.Modules.Projects.Features.Projects;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Modules.Agents.Contracts;
using Orkka.Modules.Agents.Features.Agents;
using Orkka.Modules.Tasks.Features.TaskGroups;
using Orkka.Modules.Tasks.Features.TaskMessages;
using Orkka.Modules.Tasks.Infrastructure;
using Orkka.Modules.Trackers.Contracts;
using Orkka.Modules.Trackers.Domain;
using Orkka.Modules.Trackers.Infrastructure;
using Orkka.Modules.Trackers.Features.Worklogs;
using Orkka.Modules.SourceControl.Contracts;
using Orkka.Modules.SourceControl.Infrastructure;
using Orkka.Modules.SourceControl.Infrastructure.Services;
using Orkka.SharedKernel.Utilities;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// A runner's poll, end to end on the real database: the lease (a conditional update — exactly what
/// keeps a developer's second machine from importing every ticket again), an intake ticket
/// becoming a task with its key, link, epic and folder, a ticket that moves on staying tracked,
/// and a ticket no rule can place asking which repository — answered on the task.
/// </summary>
[Collection("Integration")]
public sealed class TrackerIngestionEndToEndTests(OrkkaApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    private async Task<(Ulid ProjectId, Ulid[] RepoIds, string ConnectionKey)> SeedSourceAsync(
        bool withEpic = true, params string[] repoNames)
    {
        if (repoNames.Length == 0)
            repoNames = ["shop"];
        var projectResp = await _client.PostAsJsonAsync("/api/projects",
            new CreateProjectRequest("Polled Project", "desc"));
        var project = await projectResp.Content.ReadFromJsonAsync<ProjectResponse>(TestJsonOptions.Default);
        await _client.StartSetupAsync(project!.Id);
        var repoIds = new List<Ulid>();
        foreach (var name in repoNames)
        {
            var repoResp = await _client.PostAsJsonAsync($"/api/projects/{project!.Id}/repos",
                new AddProjectRepoRequest(name, $"git@github.com:acme/{name}.git", "main", null));
            repoIds.Add((await repoResp.Content.ReadFromJsonAsync<ProjectRepoResponse>(TestJsonOptions.Default))!.Id);
        }

        var key = $"jira-{Ulid.NewUlid()}";
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TrackersDbContext>();
        var connection = new TrackerConnection
        {
            Id = Ulid.NewUlid(), OrgId = TestCurrentUser.TestOrgId, UserId = TestCurrentUser.TestUserId,
            ConnectionKey = key, Kind = TrackerKinds.Jira, SiteUrl = "https://acme.atlassian.net",
            MachineName = "dana-laptop", Healthy = true, LastSeenAt = DateTimeOffset.UtcNow,
        };
        db.Connections.Add(connection);
        db.ProjectConfigs.Add(new ProjectTrackerConfig
        {
            Id = Ulid.NewUlid(), OrgId = TestCurrentUser.TestOrgId, ProjectId = project!.Id,
            OwnerUserId = TestCurrentUser.TestUserId, TrackerConnectionId = connection.Id, Scope = "SHOP",
            AutoSubmit = false,
            ScopeMode = withEpic ? TrackerScopeMode.Epics : TrackerScopeMode.All,
            IntakeStatusesJson = """["To Do","Selected"]""",
            Epics = withEpic
                ?
                [
                    new TrackerEpicMapping
                    {
                        Id = Ulid.NewUlid(), OrgId = TestCurrentUser.TestOrgId, EpicKey = "SHOP-1",
                        EpicTitle = "Checkout", RepoId = repoIds[0], Subpath = "packages/api",
                    },
                ]
                : [],
        });
        await db.SaveChangesAsync();
        return (project.Id, [.. repoIds], key);
    }

    private static TrackerTicket Intake(string key, string? epic, TrackerTicketBody? body, params TrackerTicketComment[] comments)
        => new(key, "10012", $"https://acme.atlassian.net/browse/{key}", epic, "h1", body, comments,
            Status: "To Do", StatusCategory: "todo", AssignedToMe: true, InIntake: true, ParentKey: epic, ParentType: "Epic");

    private static TrackerTicketBody Body(string title = "Add invoice export") => new(title, "Bug", "To Do", "todo", "High",
        "Export invoices as CSV.", null, null, ["backend"], [], DateTimeOffset.UtcNow);

    private async Task<(Ulid Project, Ulid TaskId, ConfirmWorklogRequest Request)> WorklogTaskAsync(
        string kind, string date, bool publish = true)
    {
        var (project, _, key) = await SeedSourceAsync();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<TrackersDbContext>();
        var connection = await db.Connections.IgnoreQueryFilters().SingleAsync(c => c.ConnectionKey == key);
        connection.Kind = kind;
        connection.AccountId = "mine";
        connection.SiteUrl = $"https://{project}.example.org";
        var config = await db.ProjectConfigs.IgnoreQueryFilters().SingleAsync(c => c.ProjectId == project);
        config.TimeLoggingEnabled = true;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var trackers = services.GetRequiredService<ITrackersApi>();
        var org = TestCurrentUser.TestOrgId;
        var owner = TestCurrentUser.TestUserId;
        var source = (await trackers.SyncAsync(org, owner, new TrackerSyncRequest([key], "laptop",
            [TrackerSyncFeatures.Boards, TrackerSyncFeatures.GitHub]))).Assignments.Single();
        var ack = await trackers.ReportAsync(org, owner, new TrackerTicketReport(
            source.ConfigId, "laptop", true, null, DateTimeOffset.UtcNow, [Intake("SHOP-52", "SHOP-1", Body())]));
        ack.Accepted.Should().BeTrue(ack.Error);
        var tasks = services.GetRequiredService<TasksDbContext>();
        var task = await tasks.Tasks.IgnoreQueryFilters().SingleAsync(t => t.ProjectId == project);
        if (publish)
        {
            task.CurrentLane = Lane.Done;
            task.Status = Orkka.Modules.Tasks.Contracts.TaskStatus.Completed;
            task.PublishedPrUrl = "https://example.test/pull/52";
            await tasks.SaveChangesAsync();
        }
        var state = (await services.GetRequiredService<ITasksApi>().GetTrackerTaskStatesAsync([task.Id])).Single();
        if (publish) state.HoldWrites.Should().BeFalse($"published work is ready for review ({task.WorkMode}, {task.CurrentLane})");
        return (project, task.Id, new("SHOP-52", connection.Id, date, "09:15", 120, true));
    }

    [Theory]
    [InlineData(TrackerKinds.AzureDevOps, "2025-05-23")]
    [InlineData(TrackerKinds.GitHub, "2025-05-24")]
    public async Task Worklog_OnlyOneLocalEntry_AfterPublicationAndExplicitConfirmation(string kind, string date)
    {
        var (project, taskId, entry) = await WorklogTaskAsync(kind, date, publish: false);
        var path = $"/api/tasks/{taskId}/worklog";
        (await _client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsJsonAsync(path, entry)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var scope = factory.Services.CreateScope();
        var tasks = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var task = await tasks.Tasks.IgnoreQueryFilters().SingleAsync(t => t.Id == taskId);
        task.CurrentLane = Lane.Done;
        task.Status = Orkka.Modules.Tasks.Contracts.TaskStatus.Completed;
        task.PublishedPrUrl = "https://example.test/pull/52";
        await tasks.SaveChangesAsync();
        var card = await _client.GetFromJsonAsync<WorklogCard>(path, TestJsonOptions.Default);
        card!.CanLog.Should().BeTrue();
        card.SuggestedMinutes.Should().Be(120);
        card.DailyLimitMinutes.Should().Be(480);
        foreach (var invalid in new[] { entry with { Confirmed = false }, entry with { TicketKey = "SHOP-99" },
                     entry with { ConnectionId = Ulid.NewUlid() }, entry with { Minutes = 481 },
                     entry with { WorkDate = "invalid" }, entry with { CheckOnly = true } })
            (await _client.PostAsJsonAsync(path, invalid)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var replies = await Task.WhenAll(_client.PostAsJsonAsync(path, entry), _client.PostAsJsonAsync(path, entry));
        foreach (var response in replies)
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var saved = await response.Content.ReadFromJsonAsync<WorklogCard>(TestJsonOptions.Default);
            saved!.CanLog.Should().BeFalse();
            saved.History.Should().ContainSingle().Which.Status.Should().Be("local");
        }
        var db = scope.ServiceProvider.GetRequiredService<TrackersDbContext>();
        (await db.Worklogs.IgnoreQueryFilters().CountAsync(w => w.ProjectId == project)).Should().Be(1);
        var (_, another, second) = await WorklogTaskAsync(kind, date);
        (await _client.PostAsJsonAsync($"/api/tasks/{another}/worklog", second with { Minutes = 361 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private sealed class WorklogStub : IJiraWorklogRelay
    {
        public List<TrackerWorklogCommand> Calls { get; } = [];
        public Task<TrackerWorklogResult> SendAsync(string key, TrackerWorklogCommand command, CancellationToken ct)
        {
            Calls.Add(command);
            if (Calls.Count == 2) return Task.FromResult(new TrackerWorklogResult("failed", Error: "Offline"));
            return Task.FromResult(command.CheckOnly
                ? new TrackerWorklogResult("existing", "47") : new TrackerWorklogResult("uncertain"));
        }
    }

    [Fact]
    public async Task JiraWorklog_ReservesBeforeSending_ThenReconcilesWithoutReposting()
    {
        var (_, taskId, request) = await WorklogTaskAsync(TrackerKinds.Jira, "2025-05-25");
        using var scope = factory.Services.CreateScope();
        var stub = new WorklogStub();
        var service = ActivatorUtilities.CreateInstance<WorklogService>(scope.ServiceProvider, stub);
        (await service.ConfirmAsync(taskId, request, default)).Card!.CanCheck.Should().BeTrue();
        (await service.ConfirmAsync(taskId, request, default)).Card!.CanLog.Should().BeFalse();
        stub.Calls.Should().ContainSingle().Which.TicketId.Should().Be("10012");
        var offline = await service.ConfirmAsync(taskId, request with { CheckOnly = true }, default);
        offline.Card!.CanCheck.Should().BeTrue();
        offline.Card.CanLog.Should().BeFalse();
        var checkedEntry = await service.ConfirmAsync(taskId, request with { CheckOnly = true, Minutes = 1 }, default);
        checkedEntry.Card!.History.Should().ContainSingle().Which.Status.Should().Be("existing");
        stub.Calls.Last().Minutes.Should().Be(120, "a check reads the saved reservation");
        stub.Calls.Select(c => c.CheckOnly).Should().Equal(false, true, true);
        (await service.ReadAsync(taskId, default))!.CanCheck.Should().BeFalse();
    }

    [Fact]
    public async Task JiraWorklog_ReturnedTicketDoesNotGetAnotherSuggestion()
    {
        var (_, taskId, entry) = await WorklogTaskAsync(TrackerKinds.Jira, "2025-05-26");
        var path = $"/api/tasks/{taskId}/worklog";
        (await _client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.OK);
        using var scope = factory.Services.CreateScope();
        var tasks = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var task = await tasks.Tasks.IgnoreQueryFilters().SingleAsync(t => t.Id == taskId);
        task.ExternalRef = $"rework:{taskId}";
        await tasks.SaveChangesAsync();
        (await _client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsJsonAsync(path, entry)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>A restarted runner (new InstanceId, the active connection) takes the lease its
    /// predecessor still held instead of waiting five minutes; the old instance's late report is
    /// refused (e2e, 2026-11-17).</summary>
    [Fact]
    public async Task TheActiveRunner_TakesOverALeaseHeldByTheInstanceItReplaced()
    {
        var (_, _, connectionKey) = await SeedSourceAsync();
        using var scope = factory.Services.CreateScope();
        var trackers = scope.ServiceProvider.GetRequiredService<ITrackersApi>();

        var before = await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "runner-before-restart"));
        var assignment = before.Assignments.Should().ContainSingle().Subject;

        var after = await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "runner-after-restart"), supersedesOtherInstances: true);
        after.Assignments.Should().ContainSingle("the restarted runner is the active connection");

        // A fresh scope per call, as each hub invocation gets in production.
        using var reportScope = factory.Services.CreateScope();
        var stale = await reportScope.ServiceProvider.GetRequiredService<ITrackersApi>().ReportAsync(
            TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerTicketReport(assignment.ConfigId, "runner-before-restart", true, null, DateTimeOffset.UtcNow, []));
        stale.Accepted.Should().BeFalse("the replaced instance no longer holds the lease");
    }

    [Fact]
    public async Task OneMachineHoldsTheLease_AndItsReportBecomesATask_ThatStaysTrackedInProgress()
    {
        var (projectId, repoIds, connectionKey) = await SeedSourceAsync();
        using var scope = factory.Services.CreateScope();
        var trackers = scope.ServiceProvider.GetRequiredService<ITrackersApi>();

        var first = await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "laptop-runner"));
        var second = await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "desktop-runner"));

        var assignment = first.Assignments.Should().ContainSingle().Subject;
        assignment.EpicKeys.Should().Equal("SHOP-1");
        assignment.Scope.Should().Be("SHOP");
        assignment.ScopeMode.Should().Be(TrackerScopeModes.Epics);
        assignment.IntakeStatuses.Should().Equal("To Do", "Selected");
        assignment.Known.Should().BeEmpty();
        second.Assignments.Should().BeEmpty("the laptop holds the lease");

        var ack = await trackers.ReportAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerTicketReport(assignment.ConfigId, "laptop-runner", true, null, DateTimeOffset.UtcNow,
                [Intake("SHOP-12", "SHOP-1", Body(), new TrackerTicketComment("c1", "Priya", DateTimeOffset.UtcNow, "Semicolons for the EU."))]));
        ack.Accepted.Should().BeTrue(ack.Error);

        var tasksDb = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var task = await tasksDb.Tasks.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(t => t.ProjectId == projectId && t.ExternalKey == "SHOP-12");
        task.Title.Should().Be("[SHOP-12] Add invoice export");
        task.Type.Should().Be(TaskType.BugFix);
        task.RepoId.Should().Be(repoIds[0]);
        task.ExternalUrl.Should().Be("https://acme.atlassian.net/browse/SHOP-12");
        task.ExternalEpic.Should().Be("SHOP-1 Checkout");
        task.WorkingSubpath.Should().Be("packages/api");
        task.RunnerUserId.Should().Be(TestCurrentUser.TestUserId);
        task.CurrentLane.Should().Be(Lane.Drafting, "auto-submit is off for this source");

        // The ticket moves to In Progress: it is no longer in intake but stays tracked — its
        // comments keep coming and nothing is retired.
        await trackers.ReportAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerTicketReport(assignment.ConfigId, "laptop-runner", true, null, DateTimeOffset.UtcNow,
            [
                Intake("SHOP-12", "SHOP-1", null, new TrackerTicketComment("c2", "Priya", DateTimeOffset.UtcNow.AddSeconds(5), "And a total row."))
                    with { InIntake = false, Status = "In Progress", StatusCategory = "inprogress" },
            ]));

        (await tasksDb.Tasks.IgnoreQueryFilters().CountAsync(t => t.ProjectId == projectId)).Should().Be(1);
        (await tasksDb.Tasks.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.Id == task.Id)).IsArchived.Should().BeFalse();
        (await tasksDb.TaskMessages.IgnoreQueryFilters().AsNoTracking()
                .Where(m => m.TaskId == task.Id && m.MessageType == MessageType.ExternalComment).CountAsync())
            .Should().Be(2);
        var trackersDb = scope.ServiceProvider.GetRequiredService<TrackersDbContext>();
        var link = await trackersDb.TicketLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.TaskId == task.Id);
        link.RemoteStatus.Should().Be("In Progress");
        link.ParentKey.Should().Be("SHOP-1");
        link.TrackingEndedAt.Should().BeNull();
        link.AssignedToOwner.Should().BeTrue();
    }

    private async Task ConfigureBranchesAsync(Ulid projectId, string prefix, bool description)
    {
        var response = await _client.PatchAsJsonAsync($"/api/projects/{projectId}",
            new UpdateProjectRequest(null, null, Settings: new ProjectSettingsDto(1, false,
                BranchPrefix: prefix, IncludeBranchDescription: description)));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Project_RejectsUnknownBranchPrefixes()
    {
        var (projectId, _, _) = await SeedSourceAsync();
        var response = await _client.PatchAsJsonAsync($"/api/projects/{projectId}",
            new UpdateProjectRequest(null, null, Settings: new ProjectSettingsDto(1, false, BranchPrefix: "../other")));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BranchSettings_KeepLocalKeysSourceDefaultsAndDistinctRetryBranches()
    {
        var (projectId, _, key) = await SeedSourceAsync();
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var trackers = sp.GetRequiredService<ITrackersApi>();
        var tasks = sp.GetRequiredService<ITasksApi>();
        var org = TestCurrentUser.TestOrgId;
        var user = TestCurrentUser.TestUserId;
        var source = (await trackers.SyncAsync(org, user, new TrackerSyncRequest([key], "laptop"))).Assignments.Single();
        await trackers.ReportAsync(org, user, new TrackerTicketReport(source.ConfigId, "laptop", true, null,
            DateTimeOffset.UtcNow, [Intake("COMPLIANCE-1234", "SHOP-1", Body("Add new field") with { Type = "Task" })]));
        var id = await sp.GetRequiredService<TasksDbContext>().Tasks.Where(t => t.ProjectId == projectId)
            .Select(t => t.Id).SingleAsync();
        var task = (await tasks.GetTaskSnapshotAsync(id))!;
        var project = (await sp.GetRequiredService<IProjectsApi>().GetProjectSummaryAsync(projectId))!;
        Task<string> Branch(TaskSnapshot snapshot) =>
            TaskBranchNaming.ResolveAsync(tasks, project, snapshot, () => Task.FromResult<string?>("custom/{key}"));

        (await Branch(task)).Should().Be("custom/COMPLIANCE-1234");
        var local = task with { ExternalKey = null, Title = "Add new field" };
        (await Branch(local)).Should().Be($"orkka/{project.Key}-{task.Number}");

        await ConfigureBranchesAsync(projectId, "auto", description: true);
        project = (await sp.GetRequiredService<IProjectsApi>().GetProjectSummaryAsync(projectId))!;
        (await Branch(task)).Should().Be("feature/COMPLIANCE-1234-add-new-field");
        (await Branch(local)).Should().Be($"feature/{project.Key}-{task.Number}-add-new-field");
        (await Branch(task with { ResetCount = 2 })).Should().Be("feature/COMPLIANCE-1234-add-new-field-r2");
        (await Branch(task with { IsTrackerFollowUp = true })).Should().EndWith($"-follow-up-{task.Number}");
    }

    [Fact]
    public async Task OneTicket_RoutesDatabaseApiFrontendAndInfrastructure_AndSharesTheLatestInterfaces()
    {
        var (projectId, repos, key) = await SeedSourceAsync(true, "stored-procedures", "api", "web", "infra");
        await ConfigureBranchesAsync(projectId, "auto", description: true);
        using var scope = factory.Services.CreateScope();
        var agents = scope.ServiceProvider.GetRequiredService<IAgentsApi>();
        var trackers = scope.ServiceProvider.GetRequiredService<ITrackersApi>();
        var tasks = scope.ServiceProvider.GetRequiredService<ITasksApi>();
        var db = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var owner = TestCurrentUser.TestUserId;
        var org = TestCurrentUser.TestOrgId;
        var source = (await trackers.SyncAsync(org, owner,
            new TrackerSyncRequest([key], "laptop"))).Assignments.Single();
        var ack = await trackers.ReportAsync(org, owner, new TrackerTicketReport(
            source.ConfigId, "laptop", true, null, DateTimeOffset.UtcNow, [Intake("SHOP-45", "SHOP-1",
                Body("Extend invoice search and its API") with
                {
                    Type = "Story", Labels = [.. Enumerable.Range(1, 10).Select(n => $"tag{n}"), "hotfix"],
                })]));
        ack.Accepted.Should().BeTrue(ack.Error);
        var proc = await db.Tasks.IgnoreQueryFilters().SingleAsync(t => t.ProjectId == projectId);
        proc.CurrentLane = Lane.Developing;
        proc.Status = Orkka.Modules.Tasks.Contracts.TaskStatus.Active;
        await db.SaveChangesAsync();
        var added = await _client.PostAsJsonAsync($"/api/tasks/{proc.Id}/repositories", new { repoIds = repos[1..] });
        added.StatusCode.Should().Be(HttpStatusCode.NoContent, await added.Content.ReadAsStringAsync());
        db.ChangeTracker.Clear();

        var roster = await agents.ListAgentsAsync(projectId);
        var sage = roster.Single(a => a.Role == AgentRole.DBA);
        var atlas = roster.Single(a => a.Role == AgentRole.BackendDev);
        var pixel = roster.Single(a => a.Role == AgentRole.FrontendDev);
        var forge = roster.Single(a => a.Role == AgentRole.DevOps);
        foreach (var (agent, repo) in new[] { (sage, repos[0]), (atlas, repos[1]), (pixel, repos[2]), (forge, repos[3]) })
        {
            var saved = await _client.PutAsJsonAsync($"/api/projects/{projectId}/agents/{agent.Id}",
                new UpdateAgentRequest(null, null, null, null, RepoIds: [repo.ToString()]));
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        }
        roster = await agents.ListAgentsAsync(projectId);
        var members = await db.Tasks.IgnoreQueryFilters().Where(t => t.ProjectId == projectId).OrderBy(t => t.Number).ToListAsync();
        members.Should().HaveCount(4);
        var (api, web, infra) = (members[1], members[2], members[3]);
        var projects = scope.ServiceProvider.GetRequiredService<IProjectsApi>();
        var project = await projects.GetProjectSummaryAsync(projectId);
        var targets = repos.Zip(new[] { "master", "main", "staging", "release/ops" }).ToDictionary();
        foreach (var (id, target) in targets)
        {
            var saved = await _client.PatchAsJsonAsync($"/api/projects/{projectId}/repos/{id}",
                new UpdateProjectRepoRequest(target));
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        }
        foreach (var member in members)
        {
            var snapshot = (await tasks.GetTaskSnapshotAsync(member.Id))!;
            var branch = await TaskBranchNaming.ResolveAsync(tasks, project, snapshot,
                () => throw new InvalidOperationException("Project policy should override the source"));
            branch.Should().Be("hotfix/SHOP-45-extend-invoice-search-and-its-api");
            var repo = (await projects.GetRepoAsync(member.RepoId!.Value))!;
            var target = await TaskBranchNaming.ResolveBaseAsync(tasks, snapshot, repo);
            target.Should().Be(targets[repo.Id]);
            await tasks.SetTaskBranchAsync(member.Id, branch, target);
        }

        // A later phase uses the recorded base, while new work picks up the new setting.
        var changed = await _client.PatchAsJsonAsync($"/api/projects/{projectId}/repos/{web.RepoId}",
            new UpdateProjectRepoRequest("release/web"));
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        var webRepo = (await projects.GetRepoAsync(web.RepoId!.Value))!;
        var resumed = (await tasks.GetTaskSnapshotAsync(web.Id))!;
        resumed.BaseBranch.Should().Be("staging");
        (await TaskBranchNaming.ResolveBaseAsync(tasks, resumed, webRepo)).Should().Be("staging");
        (await TaskBranchNaming.ResolveBaseAsync(tasks, resumed with { BaseBranch = null }, webRepo))
            .Should().Be("release/web");

        // Changing a project later cannot rename a checked-out branch or an existing PR.
        var existing = (await tasks.GetTaskSnapshotAsync(web.Id))! with { BranchName = "custom/already-running" };
        (await TaskBranchNaming.ResolveAsync(tasks, project, existing, () => throw new InvalidOperationException()))
            .Should().Be(existing.BranchName);
        DevAgentSelection.FindDevAgent(roster, web.RepoId)!.Id.Should().Be(pixel.Id);
        DevAgentSelection.FindDevAgent(roster, infra.RepoId)!.Id.Should().Be(forge.Id);
        DevAgentSelection.FindDevAgent(roster, proc.RepoId)!.Id.Should().Be(sage.Id);
        DevAgentSelection.FindDevAgent(roster, api.RepoId)!.Id.Should().Be(atlas.Id);
        var group = api.GroupId!.Value;
        var panel = await _client.GetFromJsonAsync<TaskGroupResponse>(
            $"/api/projects/{projectId}/task-groups/{group}", TestJsonOptions.Default);
        panel!.Members.ToDictionary(m => m.RepoId!.Value, m => m.BaseBranch)
            .Should().BeEquivalentTo(targets);

        const string signature = "dbo.FindInvoices(@customerId bigint) returns Id, Amount";
        await tasks.AppendGroupAsBuiltAsync(group, proc.Number, proc.Title, "dbo.FindInvoices(@customerId int)");
        await tasks.SetApiSurfaceAsync(proc.Id, signature);
        await tasks.AppendGroupAsBuiltAsync(group, proc.Number, proc.Title, signature);

        var next = await tasks.GetGroupContractAsync(api.Id);
        next!.Contract.Should().Contain(signature).And.NotContain("customerId int");
        next.MemberSummaries.Should().HaveCount(3);
        next.MemberSummaries.Should().Contain(s => s.Contains("stored-procedures") && s.Contains("Developing") && s.Contains("Sage"));
        next.MemberSummaries.Should().Contain(s => s.Contains("Pixel"));
        next.MemberSummaries.Should().Contain(s => s.Contains("Forge"));
        next.OriginalRequest.Should().Be(proc.Description);
        (await tasks.ListBlockerApiContractsAsync(api.Id)).Should().ContainSingle().Which.ApiSurface.Should().Be(signature);
        const string endpoint = "GET /api/invoices returns Id, Amount";
        await tasks.AppendGroupAsBuiltAsync(group, api.Number, api.Title, endpoint);
        (await tasks.GetGroupContractAsync(web.Id))!.Contract.Should().Contain(endpoint).And.Contain(signature);
        await tasks.AppendGroupAsBuiltAsync(group, web.Number, web.Title, "Route /invoices needs INVOICE_API_URL");
        var deployment = await tasks.GetGroupContractAsync(infra.Id);
        deployment!.Contract.Should().Contain("INVOICE_API_URL").And.Contain(endpoint).And.Contain(signature);
        deployment.MemberSummaries.Should().NotContain(s => s.Contains("Forge"));
    }

    [Fact]
    public async Task AnImportedTask_CanExpandInPlace_AndOnlyReportsTheWholeGroupPublishedAndMerged()
    {
        var (projectId, repos, connection) = await SeedSourceAsync(true, "api", "web", "mobile");
        using var scope = factory.Services.CreateScope();
        var trackers = scope.ServiceProvider.GetRequiredService<ITrackersApi>();
        var tasks = scope.ServiceProvider.GetRequiredService<ITasksApi>();
        var db = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var owner = TestCurrentUser.TestUserId;
        var org = TestCurrentUser.TestOrgId;
        var source = (await trackers.SyncAsync(org, owner,
            new TrackerSyncRequest([connection], "laptop"))).Assignments.Single();
        var ack = await trackers.ReportAsync(org, owner, new TrackerTicketReport(
            source.ConfigId, "laptop", true, null, DateTimeOffset.UtcNow, [Intake("SHOP-31", "SHOP-1",
                Body() with { Attachments = [new TrackerAttachmentMeta("broken.png", 100, "image/png", true)] },
                new TrackerTicketComment("c1", "Tester", DateTimeOffset.UtcNow, "See broken.png"))]));
        ack.Accepted.Should().BeTrue(ack.Error);
        var task = await db.Tasks.IgnoreQueryFilters().SingleAsync(t => t.ProjectId == projectId);
        var originalTitle = task.Title;
        var endpoint = $"/api/tasks/{task.Id}/repositories";
        task.CurrentLane = Lane.Developing;
        task.Status = Orkka.Modules.Tasks.Contracts.TaskStatus.Active;
        await db.SaveChangesAsync();

        var invalid = await _client.PostAsJsonAsync(endpoint, new { repoIds = new[] { Ulid.NewUlid() } });
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var request = new { repoIds = new[] { repos[2], repos[1], repos[2] } };
        var added = await _client.PostAsJsonAsync(endpoint, request);
        added.StatusCode.Should().Be(HttpStatusCode.NoContent, await added.Content.ReadAsStringAsync());
        (await _client.PostAsJsonAsync(endpoint, request)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        db.ChangeTracker.Clear();
        var members = await db.Tasks.IgnoreQueryFilters().Where(t => t.ProjectId == projectId)
            .OrderBy(t => t.Number).ToListAsync();
        members.Select(t => t.RepoId).Should().Equal(repos[0], repos[2], repos[1]);
        members[0].Title.Should().Be(originalTitle);
        members[0].Id.Should().Be(task.Id);
        members[0].GroupId.Should().NotBeNull();
        members.Count(t => t.ExternalRef != null).Should().Be(1);
        members.Should().OnlyContain(t => t.GroupId == members[0].GroupId);
        var ids = members.Select(t => t.Id).ToArray();
        var siblingContext = await trackers.GetTicketContextAsync(ids[2]);
        siblingContext!.TicketKey.Should().Be("SHOP-31");
        siblingContext.Attachments.Single().FileName.Should().Be("broken.png");
        (await tasks.GetConversationMessagesAsync(ids[1])).Should()
            .Contain(m => m.Role == "tracker" && m.Content.Contains("See broken.png"));
        (await tasks.GetTasksWithUnmetDependenciesAsync(ids)).Should().BeEquivalentTo(ids[1..]);

        members[0].Status = Orkka.Modules.Tasks.Contracts.TaskStatus.Completed;
        members[0].CurrentLane = Lane.Done;
        members[0].PublishedPrUrl = "https://example.test/api/pull/3";
        members[0].IsMerged = true;
        await db.SaveChangesAsync();
        var partial = (await tasks.GetTrackerTaskStatesAsync([task.Id])).Single();
        partial.PublishedPrUrl.Should().BeNull();
        partial.HasPublishedMember.Should().BeTrue();
        var trackerDb = scope.ServiceProvider.GetRequiredService<TrackersDbContext>();
        var projectConfig = await trackerDb.ProjectConfigs.IgnoreQueryFilters().SingleAsync(c => c.ProjectId == projectId);
        projectConfig.TimeLoggingEnabled = true;
        await trackerDb.SaveChangesAsync();
        var worklog = await _client.GetFromJsonAsync<WorklogCard>($"/api/tasks/{ids[1]}/worklog", TestJsonOptions.Default);
        worklog!.TicketKey.Should().Be("SHOP-31");
        worklog.CanLog.Should().BeTrue();
        partial.ForgeMerged.Should().BeFalse();
        (await tasks.GetTasksWithUnmetDependenciesAsync(ids)).Should().BeEquivalentTo(new[] { ids[2] });

        members[0].OwnershipLost = true;
        await db.SaveChangesAsync();
        (await tasks.ListQueuedTasksAsync()).Should().NotContain(t => t.Id == ids[1]);
        (await tasks.TryClaimTaskAsync(ids[1], "test", TimeSpan.FromMinutes(1))).Should().BeFalse();

        members[0].OwnershipLost = false;
        members[1].PublishedPrUrl = "https://example.test/mobile/pull/1";
        members[2].IsMerged = true; // a local folder
        await db.SaveChangesAsync();
        var published = (await tasks.GetTrackerTaskStatesAsync([task.Id])).Single();
        published.PublishedPrUrl.Should().NotBeNull();
        published.ForgeMerged.Should().BeFalse();
        members[1].IsMerged = true;
        await db.SaveChangesAsync();
        (await tasks.GetTrackerTaskStatesAsync([task.Id])).Single().ForgeMerged.Should().BeTrue();
    }

    [Theory]
    [InlineData(TrackerKinds.Jira, "SHOP-52", "https://acme.atlassian.net", true)]
    [InlineData(TrackerKinds.Jira, "SHOP-52", "https://acme.atlassian.net", false)]
    [InlineData(TrackerKinds.AzureDevOps, "52", "https://dev.azure.com/acme", true)]
    [InlineData(TrackerKinds.GitHub, "acme/shop#52", "https://github.com", true)]
    public async Task ReturnedTicket_AfterDelivery_FollowsTheSourceRuleExactlyOnce(
        string kind, string ticketKey, string siteUrl, bool enabled)
    {
        var (projectId, repoIds, connection) = await SeedSourceAsync();
        using var scope = factory.Services.CreateScope();
        var trackers = scope.ServiceProvider.GetRequiredService<ITrackersApi>();
        var tasks = scope.ServiceProvider.GetRequiredService<ITasksApi>();
        var db = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var trackerDb = scope.ServiceProvider.GetRequiredService<TrackersDbContext>();
        var config = await trackerDb.ProjectConfigs.IgnoreQueryFilters().SingleAsync(c => c.ProjectId == projectId);
        var account = await trackerDb.Connections.IgnoreQueryFilters().SingleAsync(c => c.Id == config.TrackerConnectionId);
        account.Kind = kind;
        account.SiteUrl = siteUrl;
        config.ScopeMode = TrackerScopeMode.All;
        if (kind == TrackerKinds.GitHub)
        {
            config.Scope = "acme";
            config.BoardId = "PVT_1";
            config.StatusField = "Status";
        }
        config.StatusMapJson = enabled ? """{"writeBack":false,"reopenFrom":"Closed | Done"}""" : "{}";
        await trackerDb.SaveChangesAsync();
        // Sync acquires the lease via ExecuteUpdate in a separate request.
        trackerDb.ChangeTracker.Clear();
        var owner = TestCurrentUser.TestUserId;
        var org = TestCurrentUser.TestOrgId;
        var sync = new TrackerSyncRequest([connection], "laptop", [TrackerSyncFeatures.Boards, TrackerSyncFeatures.GitHub]);
        var source = (await trackers.SyncAsync(org, owner, sync)).Assignments.Single();
        async Task Report(TrackerTicket ticket)
        {
            var ack = await trackers.ReportAsync(org, owner, new TrackerTicketReport(
                source.ConfigId, "laptop", true, null, DateTimeOffset.UtcNow.AddHours(-1), [ticket]));
            ack.Accepted.Should().BeTrue(ack.Error);
        }

        var original = Intake(ticketKey, null, Body()) with { Url = siteUrl + "/issues/52" };
        await Report(original);
        var prior = await db.Tasks.IgnoreQueryFilters().SingleAsync(t => t.ProjectId == projectId);
        prior.CurrentLane = Lane.Done;
        prior.IsMerged = true;
        prior.Status = Orkka.Modules.Tasks.Contracts.TaskStatus.Completed;
        await db.SaveChangesAsync();
        await Report(original with { InIntake = false, Status = "Done", StatusCategory = "done", Body = null });
        var link = await trackerDb.TicketLinks.IgnoreQueryFilters().SingleAsync(l => l.ProjectId == projectId);
        link.SyncedPhase = TrackerPhase.Merged;
        await trackerDb.SaveChangesAsync();
        await trackers.SyncAsync(org, owner, sync);
        link.TrackingEndedAt.Should().NotBeNull();

        var when = DateTimeOffset.UtcNow;
        // The host accepts the runner's normalized attachment metadata. The GitHub
        // client currently supplies Markdown links and no downloaded files.
        var returned = Intake(ticketKey, null, Body() with
        {
            Attachments = kind == TrackerKinds.GitHub ? [] : [new TrackerAttachmentMeta("regression.png", 200, "image/png", true)],
            Description = "Totals fail for a refunded invoice."
        }, new TrackerTicketComment("1", "Tester", when, "Total is negative."),
           new TrackerTicketComment("2", "Tester", when, "See regression.png.")) with { Url = original.Url, ContentHash = "h2" };
        await Report(returned with { AssignedToMe = false });
        link.TaskId.Should().Be(prior.Id);
        await Report(returned);
        await Report(returned);

        var rows = await db.Tasks.IgnoreQueryFilters().AsNoTracking().Where(t => t.ProjectId == projectId).ToListAsync();
        rows.Should().HaveCount(enabled ? 2 : 1);
        rows.Single(t => t.Id == prior.Id).IsMerged.Should().BeTrue();
        if (!enabled) return;
        var next = rows.Single(t => t.Id != prior.Id);
        next.RepoId.Should().Be(repoIds.Single());
        next.Description.Should().Contain("refunded invoice");
        next.CurrentLane.Should().Be(Lane.Drafting, "automatic submission is off");
        link.TaskId.Should().Be(next.Id);
        link.SyncedPhase.Should().Be(TrackerPhase.None);
        link.TrackingEndedAt.Should().BeNull();
        var context = await trackers.GetTicketContextAsync(next.Id);
        context!.TicketKey.Should().Be(ticketKey);
        if (kind == TrackerKinds.GitHub) context.Attachments.Should().BeEmpty();
        else context.Attachments.Single().FileName.Should().Be("regression.png");
        var comments = (await tasks.GetConversationMessagesAsync(next.Id)).Where(m => m.Role == "tracker").ToList();
        comments.Should().HaveCount(2);
        comments.Should().Contain(m => m.Content.Contains("negative"));
        comments.Should().Contain(m => m.Content.Contains("regression.png"));
        (await tasks.GetTaskSnapshotAsync(next.Id))!.IsTrackerFollowUp.Should().BeTrue();
    }

    [Fact]
    public async Task NoEpic_SeveralRepositories_RunnerOffline_TheTaskAsks_AndTheAnswerSetsTheRepository()
    {
        var (projectId, repoIds, connectionKey) = await SeedSourceAsync(withEpic: false, "shop-api", "shop-web");
        using var scope = factory.Services.CreateScope();
        var trackers = scope.ServiceProvider.GetRequiredService<ITrackersApi>();
        var assignment = (await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "laptop-runner"))).Assignments.Should().ContainSingle().Subject;
        assignment.ScopeMode.Should().Be(TrackerScopeModes.All);

        var ack = await trackers.ReportAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerTicketReport(assignment.ConfigId, "laptop-runner", true, null, DateTimeOffset.UtcNow,
                [Intake("SHOP-40", null, Body("Show the invoice total"))]));
        ack.Accepted.Should().BeTrue(ack.Error);

        var tasksDb = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var task = await tasksDb.Tasks.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(t => t.ProjectId == projectId && t.ExternalKey == "SHOP-40");
        task.RepoId.Should().BeNull("no rule, no default, and the repo router (the runner) is offline");
        task.CurrentLane.Should().Be(Lane.PendingQuestions);
        var question = await tasksDb.TaskMessages.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(m => m.TaskId == task.Id && m.MessageType == MessageType.Question);
        question.Content.Should().Contain("```questions").And.Contain("shop-api").And.Contain("shop-web");

        // Submitting cannot start planning without a repository.
        (await _client.PostAsync($"/api/tasks/{task.Id}/submit", null)).IsSuccessStatusCode.Should().BeFalse();

        // An answer naming no repository is refused, and the task keeps waiting.
        var refused = await _client.PostAsJsonAsync($"/api/tasks/{task.Id}/messages", new SendMessageRequest("the frontend one"));
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var answered = await _client.PostAsJsonAsync($"/api/tasks/{task.Id}/messages", new SendMessageRequest("shop-web"));
        answered.IsSuccessStatusCode.Should().BeTrue(await answered.Content.ReadAsStringAsync());

        var after = await tasksDb.Tasks.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.Id == task.Id);
        after.RepoId.Should().Be(repoIds[1]);
        after.CurrentLane.Should().Be(Lane.Drafting, "auto-submit is off, so the answer returns it to Drafting");
        after.QuestionSourceLane.Should().BeNull();
    }

    /// <summary>
    /// A Story with two sub-tasks, end to end on the real database: intake makes the story (members in
    /// order on one branch, chained), the first member landing opens a draft pull request and
    /// releases the second, the second landing marks it ready — and write-back then moves the
    /// Story and both sub-tasks to Code Review together.
    /// </summary>
    [Theory]
    [InlineData(false, "feature/SHOP-10-checkout-v2")]
    [InlineData(true, "breaking/SHOP-10")]
    public async Task AStoryWithTwoSubTasks_LandsAsOneDraftThenReadyPullRequest_AndMovesAllThreeTicketsTogether(
        bool projectNaming, string expectedBranch)
    {
        var (projectId, repoIds, connectionKey) = await SeedSourceAsync(withEpic: false, "storefront");
        if (projectNaming)
            await ConfigureBranchesAsync(projectId, "auto", description: false);
        using var scope = factory.Services.CreateScope();
        var trackersDb = scope.ServiceProvider.GetRequiredService<TrackersDbContext>();
        var config = await trackersDb.ProjectConfigs.IgnoreQueryFilters().SingleAsync(c => c.ProjectId == projectId);
        config.StatusMapJson = """{"planning":"In Progress","prOpened":"Code Review"}""";
        await trackersDb.SaveChangesAsync();
        // The lease is taken with a conditional update below; a tracked copy would hide it.
        trackersDb.ChangeTracker.Clear();
        var trackers = scope.ServiceProvider.GetRequiredService<ITrackersApi>();
        var tasksApi = scope.ServiceProvider.GetRequiredService<ITasksApi>();
        var assignment = (await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "laptop-runner"))).Assignments.Should().ContainSingle().Subject;

        TrackerTicket Child(string key, string title) => new(
            key, key, $"https://acme.atlassian.net/browse/{key}", null, $"h-{key}", Body(title), [],
            Status: "To Do", StatusCategory: "todo", AssignedToMe: true, InIntake: false, ParentKey: "SHOP-10", ParentType: "Story");
        var story = new TrackerTicket("SHOP-10", "10010", "https://acme.atlassian.net/browse/SHOP-10", null, "h-10",
            Body("Checkout v2") with { Type = "Story", Labels = ["breaking"] }, [],
            Status: "To Do", StatusCategory: "todo", AssignedToMe: true, InIntake: true, ChildKeys: ["SHOP-11", "SHOP-12"]);

        TrackerTicket[] tickets = [Child("SHOP-12", "Pay"), story, Child("SHOP-11", "Cart")];
        var preview = await trackers.PreviewIntakeAsync(projectId, tickets);
        preview!.Stories.Should().ContainSingle().Which.Branch.Should().Be(expectedBranch);
        var ack = await trackers.ReportAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerTicketReport(assignment.ConfigId, "laptop-runner", true, null, DateTimeOffset.UtcNow, tickets));
        ack.Accepted.Should().BeTrue(ack.Error);

        var tasksDb = scope.ServiceProvider.GetRequiredService<TasksDbContext>();
        var group = await tasksDb.TaskGroups.IgnoreQueryFilters().AsNoTracking().Include(g => g.Branches)
            .SingleAsync(g => g.ProjectId == projectId);
        group.Kind.Should().Be(TaskGroupKind.Story);
        group.BranchName.Should().Be(expectedBranch);
        group.Branches.Should().ContainSingle().Which.RepoId.Should().Be(repoIds[0]);
        var members = await tasksDb.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.GroupId == group.Id).OrderBy(t => t.StoryOrder).ToListAsync();
        members.Select(m => m.ExternalKey).Should().Equal("SHOP-11", "SHOP-12");
        members.Should().OnlyContain(m => m.BranchName == group.BranchName && m.RepoId == repoIds[0]);
        (await tasksApi.GetTasksWithUnmetDependenciesAsync([members[1].Id])).Should().Contain(members[1].Id,
            "the second sub-task waits for the first");
        (await trackersDb.TicketLinks.IgnoreQueryFilters().AsNoTracking().Where(l => l.ProjectId == projectId)
                .OrderBy(l => l.TicketKey).Select(l => l.Role).ToListAsync())
            .Should().Equal(TicketRole.Story, TicketRole.SubTask, TicketRole.SubTask);

        // Orkka's pull requests and the landing, with the developer's machine faked.
        var git = new StoryForge();
        var sourceDb = scope.ServiceProvider.GetRequiredService<SourceControlDbContext>();
        var projectsApi = scope.ServiceProvider.GetRequiredService<Orkka.Modules.Projects.Contracts.IProjectsApi>();
        var pullRequests = new OrkkaPullRequestService(sourceDb, projectsApi, scope.ServiceProvider, git,
            NullLogger<OrkkaPullRequestService>.Instance,
            new StoryLandingService(sourceDb, projectsApi, scope.ServiceProvider, git, NullLogger<StoryLandingService>.Instance));

        async Task LandAsync(Orkka.Modules.Tasks.Domain.TaskEntity member, string baseSha)
        {
            await tasksApi.SetTaskReviewBaseShaAsync(member.Id, baseSha);
            var pr = await pullRequests.CreateForTaskAsync(repoIds[0], member.Id, member.BranchName!, "main",
                member.Title, "body", baseSha);
            pr.IsSuccess.Should().BeTrue(pr.Error);
            var row = await tasksDb.Tasks.IgnoreQueryFilters().SingleAsync(t => t.Id == member.Id);
            row.CurrentLane = Lane.Done;
            row.Status = Orkka.Modules.Tasks.Contracts.TaskStatus.Completed;
            row.PrUrl = pr.Value!.HtmlUrl;
            await tasksDb.SaveChangesAsync();
            var landed = await pullRequests.MergeAsync(repoIds[0], pr.Value.Number);
            landed.IsSuccess.Should().BeTrue(landed.Error);
            await tasksApi.MarkTaskMergedAsync(member.Id, null);
        }

        await LandAsync(members[0], "1111111111111111111111111111111111111111");
        git.Drafts.Should().ContainSingle().Which.Should().Be(expectedBranch);
        git.Readied.Should().BeEmpty();
        (await tasksApi.GetTasksWithUnmetDependenciesAsync([members[1].Id])).Should().NotContain(members[1].Id,
            "the first sub-task passed review and is on the shared branch");

        var beforeReady = await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "laptop-runner"));
        beforeReady.Transitions.Should().NotContain(t => t.TargetStatus == "Code Review",
            "Code Review waits for the whole story");

        await LandAsync(members[1], "2222222222222222222222222222222222222222");
        git.Readied.Should().ContainSingle().Which.Should().Be(StoryForge.DraftUrl);
        (await tasksDb.TaskGroups.IgnoreQueryFilters().AsNoTracking().SingleAsync(g => g.Id == group.Id))
            .ReadyAt.Should().NotBeNull();

        // Clear the window on moves handed out before ready, then sync again.
        foreach (var link in await trackersDb.TicketLinks.IgnoreQueryFilters().Where(l => l.ProjectId == projectId).ToListAsync())
        {
            link.PendingPhase = null;
            link.PendingSince = null;
        }
        await trackersDb.SaveChangesAsync();
        var afterReady = await trackers.SyncAsync(TestCurrentUser.TestOrgId, TestCurrentUser.TestUserId,
            new TrackerSyncRequest([connectionKey], "laptop-runner"));
        Assert.NotNull(afterReady.Transitions);
        afterReady.Transitions.Where(t => t.TargetStatus == "Code Review").Select(t => t.TicketKey)
            .Should().BeEquivalentTo(["SHOP-10", "SHOP-11", "SHOP-12"]);
    }

    /// <summary>The developer's machine for the Story test: drafts, ready, bodies.</summary>
    private sealed class StoryForge : ILocalRepoGitOps
    {
        public const string DraftUrl = "https://github.com/acme/storefront/pull/21";
        public List<string> Drafts { get; } = [];
        public List<string> Readied { get; } = [];

        public Task<Result> SquashMergeAsync(Ulid orgId, Ulid repoId, string? runnerUserId,
            string headBranch, string baseBranch, string commitMessage, CancellationToken ct = default)
            => Task.FromResult(Result.Success());

        public Task<Result<string>> GetDiffAsync(Ulid orgId, Ulid repoId, Ulid taskId, string? runnerUserId,
            string baseBranch, string headBranch, CancellationToken ct = default)
            => Task.FromResult(Result<string>.Success(""));

        public Task<Result<string>> GetWorkingTreeDiffAsync(Ulid orgId, Ulid repoId, Ulid taskId, string? runnerUserId,
            string baseBranch, CancellationToken ct = default) => Task.FromResult(Result<string>.Success(""));

        public Task<bool?> WouldMergeCleanlyAsync(Ulid orgId, Ulid repoId, string? runnerUserId,
            string headBranch, string baseBranch, CancellationToken ct = default) => Task.FromResult<bool?>(true);

        public Task<Result<string>> OpenPullRequestAsync(Ulid orgId, Ulid repoId, string? runnerUserId,
            string headBranch, string baseBranch, string title, string body, ForgeKind forge, string? cliAccount,
            CancellationToken ct = default) => Task.FromResult(Result<string>.Failure("not a story call"));

        public Task<Result<string>> OpenDraftPullRequestAsync(Ulid orgId, Ulid repoId, string? runnerUserId,
            string headBranch, string baseBranch, string title, string body, ForgeKind forge, string? cliAccount,
            CancellationToken ct = default)
        {
            Drafts.Add(headBranch);
            return Task.FromResult(Result<string>.Success(DraftUrl));
        }

        public Task<Result> MarkPullRequestReadyAsync(Ulid orgId, Ulid repoId, string? runnerUserId,
            string pullRequestUrl, bool undo, ForgeKind forge, string? cliAccount, CancellationToken ct = default)
        {
            Readied.Add(pullRequestUrl);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> UpdatePullRequestBodyAsync(Ulid orgId, Ulid repoId, string? runnerUserId,
            string pullRequestUrl, string body, ForgeKind forge, string? cliAccount, CancellationToken ct = default)
            => Task.FromResult(Result.Success());

        public Task<string?> GetPullRequestStateAsync(Ulid orgId, Ulid repoId, string? runnerUserId,
            string pullRequestUrl, ForgeKind forge, string? cliAccount, CancellationToken ct = default)
            => Task.FromResult<string?>("open");
    }
}

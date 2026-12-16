namespace Orkka.Tests.Local;

using System.Diagnostics;
using FluentAssertions;
using Orkka.Cli;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orkka.Modules.Execution.Orchestration;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Modules.Usage.Contracts;
using Orkka.Git;
using Orkka.LocalRunner;
using Orkka.LocalRunner.Contracts;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.Trackers.PublicApi;
using Orkka.SharedKernel.Utilities;

public sealed class LocalWorkflowTests
{
    [Fact]
    public void Startup_and_git_configuration_leave_the_parent_environment_alone()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        var smudge = Environment.GetEnvironmentVariable("GIT_LFS_SKIP_SMUDGE");
        StartCommand.Parse(["--no-docker", "--no-browser"], out _)!.NoDocker.Should().BeTrue();
        StartCommand.Parse([], out _)!.NoDocker.Should().BeFalse();
        _ = SystemGit.IsAvailable();
        var child = new ProcessStartInfo("git");
        child.Environment["GIT_CONFIG_COUNT"] = "1";
        child.Environment["GIT_CONFIG_KEY_0"] = "example.setting";
        child.Environment["GIT_CONFIG_VALUE_0"] = "keep";
        GitProcess.ApplyEnvironment(child, new GitCommand(".", ["status"]));
        child.Environment["GIT_CONFIG_VALUE_0"].Should().Be("keep");
        child.Environment["GIT_LFS_SKIP_SMUDGE"].Should().Be("1");
        child.Environment["PATH"].Should().Be(path);
        Environment.GetEnvironmentVariable("PATH").Should().Be(path);
        Environment.GetEnvironmentVariable("GIT_LFS_SKIP_SMUDGE").Should().Be(smudge);
    }

    [Theory]
    [InlineData("docker compose up", true)]
    [InlineData("npm test && podman-compose run tests", true)]
    [InlineData("\"C:\\Tools\\docker.exe\" run hello", true)]
    [InlineData("dotnet test", false)]
    [InlineData("npm run dockerless", false)]
    public void Recognizes_explicit_container_commands(string command, bool expected)
        => ContainerPolicy.UsesContainer(command).Should().Be(expected);

    [Fact]
    public void Rule_priority_and_manual_intake_are_respected()
    {
        var body = new TrackerTicketBody("Sample", "Bug", null, null, "High", "Fix it", null,
            null, ["Safe"], [], null, ["API"]);
        var settings = new ProjectSettingsDto(1, false, TicketRules:
            [new("component", "api", "plan"), new("label", "safe", "work")], HoldExternalBlockers: true);
        TrackersApi.Decide(false, settings, body).Mode.Should().Be("import");
        var decision = TrackersApi.Decide(true, settings, body);
        decision.Mode.Should().Be("plan");
        decision.Submit.Should().BeTrue();
        decision.HoldExternal.Should().BeTrue();
        TrackersApi.Decide(true, settings with { ScheduledIntake = true }, body).Submit.Should().BeFalse();
        TrackersApi.Decide(true, settings, body with { Components = [] }).Mode.Should().Be("work");
        TrackersApi.Decide(true, settings, body with { Components = [], Labels = [] }).Submit.Should().BeFalse();
    }

    [Fact]
    public async Task Stopped_session_keeps_the_estimate_when_recorded_cost_is_zero()
    {
        var now = DateTimeOffset.UtcNow;
        var session = new OpenAutopilotSession(Ulid.NewUlid(), Ulid.NewUlid(), Ulid.NewUlid(),
            "owner", now, null, 0.5m, 1, now);
        var taskId = Ulid.NewUlid();
        var tasks = new Mock<ITasksApi>();
        tasks.Setup(x => x.ListOpenAutopilotSessionsAsync(default)).ReturnsAsync(Array.Empty<OpenAutopilotSession>());
        tasks.Setup(x => x.ListDrainingAutopilotSessionsAsync(default)).ReturnsAsync(new[] { session });
        tasks.Setup(x => x.ListAutopilotSessionTaskIdsAsync(session.Id, default)).ReturnsAsync(new[] { taskId });
        tasks.Setup(x => x.GetAutopilotProgressAsync(session.Id, default))
            .ReturnsAsync(new AutopilotProgress(0, 0, 1, 0, [true]));
        var usage = new Mock<IUsageQuery>(MockBehavior.Strict);
        usage.Setup(x => x.GetTaskEstimatedSpendAsync(session.OrgId, session.ProjectId,
                It.IsAny<IReadOnlyCollection<Ulid>>(), default))
            .ReturnsAsync(new Dictionary<Ulid, decimal> { [taskId] = 1.25m });
        await using var services = new ServiceCollection().AddSingleton(tasks.Object)
            .AddSingleton(usage.Object).BuildServiceProvider();
        using var processor = new AutopilotProcessor(services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().Build(), NullLogger<AutopilotProcessor>.Instance);
        await processor.SweepAsync(default);
        tasks.Verify(x => x.UpdateAutopilotSessionAsync(session.Id, 1.25m, 1, 1, 0, 0, default), Times.Once);
    }

    [Fact]
    public void Forge_state_uses_merge_timestamp_and_reports_review_and_failed_checks()
    {
        var result = ForgeCli.ParseObservation("""
            {"state":"OPEN","headRefOid":"0123456789012345678901234567890123456789",
             "reviewDecision":"CHANGES_REQUESTED","reviews":[{"state":"CHANGES_REQUESTED","body":"Fix null case"}],
             "statusCheckRollup":[{"name":"tests","conclusion":"FAILURE"}]}
            """);
        result.State.Should().Be("open");
        result.Head.Should().HaveLength(40);
        result.Feedback.Should().Contain("Fix null case").And.Contain("tests");
        ForgeCli.ParseObservation("""{"status":"completed","closedDate":"2026-01-02T03:04:05Z"}""")
            .MergedAt.Should().Be(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        ForgeCli.ParseObservation("""{"state":"opened","head_pipeline":{"status":"failed"}}""")
            .Feedback.Should().Contain("failed");
        ForgeCli.ParseObservation("{}").State.Should().Be("unknown");
    }
}

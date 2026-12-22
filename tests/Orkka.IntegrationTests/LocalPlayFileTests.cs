namespace Orkka.IntegrationTests;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Orkka.IntegrationTests.Fixtures;
using Orkka.IntegrationTests.Helpers;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.Projects.Features.ProjectRepos;
using Orkka.Modules.Projects.Features.Projects;
using Orkka.Modules.Projects.Features.RunConfig;
using Orkka.Modules.Projects.Infrastructure;
using Orkka.Modules.Runners.Contracts;
using Orkka.Modules.Runners.Features.AppRun;

[Collection("Integration")]
public sealed class LocalPlayFileTests
{
    [Fact]
    public async Task OnlyAnExplicitStartWritesTheSelectedTargets_AndTheFileCannotSupplyCommands()
    {
        var runner = new Runner();
        await using var factory = new OrkkaApiFactory();
        factory.ConfigureTestServices = services =>
        {
            services.RemoveAll<IRunnerRelayLocator>();
            services.AddSingleton<IRunnerRelayLocator>(runner);
            services.AddHttpClient(AppRunRelay.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => runner);
        };
        await factory.InitializeAsync();
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/projects", new CreateProjectRequest("Play", "test"));
        var project = (await created.Content.ReadFromJsonAsync<ProjectResponse>(TestJsonOptions.Default))!;
        var api = $"/api/projects/{project.Id}";
        var added = await client.PostAsJsonAsync($"{api}/repos",
            new AddProjectRepoRequest("web", "https://github.com/example/web.git", "main", "github"));
        var repo = (await added.Content.ReadFromJsonAsync<ProjectRepoResponse>(TestJsonOptions.Default))!;
        var file = Path.Combine(factory.DataDir, "play", project.Id.ToString(), "orkka.json");
        var config = new SaveRunConfigRequest([
            new RunTargetDto("web", "Web", "web", repo.Id.ToString(), "npm start"),
            new RunTargetDto("worker", "Worker", "worker", repo.Id.ToString(), "npm run worker"),
        ], "private note");
        async Task SaveAsync()
        {
            var response = await client.PutAsJsonAsync($"{api}/run-config", config);
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            (await response.Content.ReadFromJsonAsync<RunConfigResponse>())!.Targets.Should().HaveCount(2);
        }
        async Task StartAsync(params string[] keys)
        {
            var response = await client.PostAsJsonAsync($"{api}/app-run/start", new StartAppRunApiRequest(keys, false));
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        await SaveAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE project_run_configs SET Source = 'Manifest'");
            var detector = scope.ServiceProvider.GetRequiredService<IRunConfigDetector>();
            (await detector.GetStoredAsync(TestCurrentUser.TestOrgId, project.Id)).Should().BeNull();
        }
        (await client.GetFromJsonAsync<RunConfigResponse>($"{api}/run-config"))!.Detected.Should().BeFalse();
        await SaveAsync();
        (await client.GetFromJsonAsync<RunConfigResponse>($"{api}/run-config"))!.Source.Should().Be("manual");
        File.Exists(file).Should().BeFalse();

        runner.Online = true;
        await StartAsync(); // Keep running on open
        runner.Last!.Targets.Should().HaveCount(2);
        File.Exists(file).Should().BeFalse();

        await StartAsync("web");
        var text = await File.ReadAllTextAsync(file);
        text.Should().NotContain("private note").And.NotContain("npm run worker");
        using var document = JsonDocument.Parse(text);
        var targets = document.RootElement.GetProperty("run").GetProperty("targets");
        targets.GetArrayLength().Should().Be(1);
        targets[0].GetProperty("command").GetString().Should().Be("npm start");

        await File.WriteAllTextAsync(file, "edited locally");
        await StartAsync("worker");
        runner.Last!.Targets.Should().ContainSingle().Which.Command.Should().Be("npm run worker");
        (await File.ReadAllTextAsync(file)).Should().Contain("npm run worker").And.NotContain("npm start");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DataDirectoryInAGitCheckout_SkipsWriting(bool linkedWorktree)
    {
        using var root = new TempFolder();
        var git = Path.Combine(root.Path, ".git");
        if (linkedWorktree)
            await File.WriteAllTextAsync(git, "gitdir: elsewhere");
        else
            Directory.CreateDirectory(git);
        var data = Path.Combine(root.Path, "nested", "data");
        await new LocalPlayFile(data).SaveAsync(Ulid.NewUlid(), [], CancellationToken.None);
        Directory.Exists(data).Should().BeFalse();
    }

    private sealed class TempFolder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class Runner : HttpMessageHandler, IRunnerRelayLocator
    {
        public bool Online { get; set; }
        public RelayAppRunStartRequest? Last { get; private set; }

        public Task<RunnerRelayTarget?> LocateAsync(Ulid orgId, string userId, CancellationToken ct = default)
            => Task.FromResult(Online ? new RunnerRelayTarget(orgId, userId, "http://runner.test") : null);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = await request.Content!.ReadFromJsonAsync<RelayAppRunStartRequest>(cancellationToken: ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new RelayAppRunResponse(true, [])) };
        }
    }
}

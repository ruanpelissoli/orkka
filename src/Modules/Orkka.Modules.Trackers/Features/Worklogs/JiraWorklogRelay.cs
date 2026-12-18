namespace Orkka.Modules.Trackers.Features.Worklogs;

using System.Net.Http.Json;
using Orkka.LocalRunner.Contracts;
using Orkka.Modules.Runners.Contracts;
using Orkka.SharedKernel.Security;

public interface IJiraWorklogRelay
{
    Task<TrackerWorklogResult> SendAsync(string connectionKey, TrackerWorklogCommand command, CancellationToken ct);
}

internal sealed class JiraWorklogRelay(
    IRunnerRelayLocator locator, IHttpClientFactory clients, ICurrentUser user) : IJiraWorklogRelay
{
    public async Task<TrackerWorklogResult> SendAsync(string connectionKey, TrackerWorklogCommand command, CancellationToken ct)
    {
        var relay = await locator.LocateAsync(user.OrgId, user.UserId, ct);
        if (relay is null) return new("failed", Error: "Your runner is offline. Reconnect it to log work.");
        var query = new TrackerQueryRequest(connectionKey, TrackerQueryKinds.Worklog, Worklog: command);
        using var client = clients.CreateClient(RunnerRelay.HttpClientName);
        using var response = await client.PostAsJsonAsync($"{relay.BaseUrl}/internal/runner/tracker-query",
            new RelayTrackerQueryRequest(user.OrgId.ToString(), relay.UserId, query), ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<RelayTrackerQueryResponse>(cancellationToken: ct);
        return result switch
        {
            { Supported: true, Result: { Ok: true, Worklog: { } outcome } } => outcome,
            { Supported: true, Result: { Ok: false, Error: { } error } } => new("failed", Error: error),
            _ => new("uncertain", Error: "The runner disconnected. Check Jira before trying again."),
        };
    }
}

// Mirror the internal runner relay without referencing the host.
file sealed record RelayTrackerQueryRequest(string OrgId, string UserId, TrackerQueryRequest Query);

file sealed record RelayTrackerQueryResponse(bool Supported, TrackerQueryResult? Result);

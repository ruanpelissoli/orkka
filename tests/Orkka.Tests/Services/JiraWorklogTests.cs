namespace Orkka.Tests.Services;

using System.Net;
using System.Text.Json;
using FluentAssertions;
using Orkka.LocalRunner.Contracts;
using Orkka.LocalRunner.Trackers;

public sealed class JiraWorklogTests
{
    private static readonly TrackerCredential Credential = new("https://example.atlassian.net", "dana@example.com", "dummy");
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 17, 0, 0, TimeSpan.Zero);
    private static TrackerWorklogCommand Log => new(Credential.SiteUrl, "mine", "1001", "2026-12-18",
        "09:15", 120, 480, false, new());
    private const string Path = "/rest/api/3/issue/1001/worklog";

    private static FakeTrackerHandler Fixture() => new FakeTrackerHandler()
        .On(HttpMethod.Get, "/myself", """{"accountId":"mine","timeZone":"America/Sao_Paulo"}""")
        .On(HttpMethod.Get, Path, """{"total":0,"worklogs":[]}""")
        .On(HttpMethod.Post, "/search/jql", """{"isLast":true,"issues":[{"id":"9009"}]}""")
        .On(HttpMethod.Get, "/9009/worklog", """
            {"total":4,"worklogs":[
              {"id":"a","author":{"accountId":"mine"},"started":"2026-12-19T01:00:00.000+0000","timeSpentSeconds":21600},
              {"id":"b","author":{"accountId":"mine"},"started":"2026-12-18T01:00:00.000+0000","timeSpentSeconds":3600},
              {"id":"c","author":{"accountId":"other"},"started":"2026-12-18T12:00:00.000+0000","timeSpentSeconds":28800},
              {"id":"d","author":{"accountId":"mine"},"started":"2026-12-17T10:00:00.000-0300","timeSpentSeconds":1800}
            ]}
            """)
        .On(HttpMethod.Post, Path, """{"id":"999"}""", HttpStatusCode.Created);

    private static Task<TrackerWorklogResult> Run(FakeTrackerHandler handler, TrackerWorklogCommand command)
        => new JiraCloudClient(new HttpClient(handler)).LogWorkAsync(Credential, command, Now, CancellationToken.None);

    [Fact]
    public async Task PostsTheConfirmedTimeOnly_AtTheExactLimit_AcrossProjectsInJiraTime()
    {
        var http = Fixture();
        var result = await Run(http, Log with { KnownSeconds = new() { ["a"] = 21600 } });
        result.Should().Be(new TrackerWorklogResult("posted", "999"));
        var query = http.Requests.Single(r => r.Url.Contains("/search/jql"));
        FakeTrackerHandler.JqlOf(query.Body!).Should().Be("""worklogAuthor = currentUser() AND worklogDate = "2026-12-18" """.Trim());
        var call = http.Requests.Single(r => r.Method == HttpMethod.Post && r.Url.Contains(Path));
        call.Url.Should().EndWith("?adjustEstimate=auto");
        var body = JsonDocument.Parse(call.Body!).RootElement;
        body.EnumerateObject().Should().HaveCount(2);
        body.GetProperty("started").GetString().Should().Be("2026-12-18T09:15:00.000-0300");
        body.GetProperty("timeSpentSeconds").GetInt32().Should().Be(7200);
    }

    [Fact]
    public async Task RefusesExcessWithoutChangingTheDate_EvenBeforeSearchIndexUpdates()
    {
        var http = Fixture();
        var result = await Run(http, Log with { KnownSeconds = new() { ["recent"] = 60 } });
        result.Status.Should().Be("failed");
        result.Error.Should().Contain("361").And.Contain("480");
        http.Requests.Should().NotContain(r => r.Method == HttpMethod.Post && r.Url.Contains(Path));
    }

    [Fact]
    public async Task SkipsOwnTimeFromAnyDate_EvenOnLaterPages()
    {
        var http = Fixture()
            .On(HttpMethod.Get, Path, """{"total":2,"worklogs":[{"author":{"accountId":"other"}}]}""")
            .On(HttpMethod.Get, "startAt=1", """{"total":2,"startAt":1,"worklogs":[{"id":"24","author":{"accountId":"mine"}}]}""");
        (await Run(http, Log)).Status.Should().Be("existing");
        http.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task DoesNotPostIfIdentityOrDailyTotalsCannotBeVerified()
    {
        var http = Fixture().On(HttpMethod.Get, "/9009/worklog", """{"total":2,"worklogs":[]}""");
        foreach (var cmd in new[] { Log, Log with { AccountId = "wrong" }, Log with { TicketId = "../1001" },
                     Log with { WorkDate = "2026-12-19" }, Log with { Minutes = 0 }, Log with { StartTime = "15:00" } })
        {
            Func<Task> send = () => Run(http, cmd);
            await send.Should().ThrowAsync<TrackerException>();
        }
        http.Requests.Should().NotContain(r => r.Method == HttpMethod.Post && r.Url.Contains(Path));
    }

    [Fact]
    public async Task RefusesAnUnknownTimeZoneOrUnfinishedWorkBeforeTheWrite()
    {
        var http = Fixture();
        Func<Task> unfinished = () => Run(http, Log with { StartTime = "13:01" });
        await unfinished.Should().ThrowAsync<TrackerException>();
        http.On(HttpMethod.Get, "/myself", """{"accountId":"mine","timeZone":"unknown"}""");
        Func<Task> unknown = () => Run(http, Log);
        await unknown.Should().ThrowAsync<TrackerException>();
        http.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task LostWriteResponse_AllowsAReadOnlyCheck()
    {
        var http = Fixture().On(HttpMethod.Post, Path, _ => throw new HttpRequestException("lost"));
        (await Run(http, Log)).Status.Should().Be("uncertain");
        (await Run(http, Log with { CheckOnly = true, DailyLimitMinutes = 10 })).Status.Should().Be("absent");
        http.Requests.Count(r => r.Method == HttpMethod.Post && r.Url.Contains(Path)).Should().Be(1);
    }

    [Fact]
    public async Task FollowsAllSearchPagesAndUsesEditedDuration()
    {
        var http = Fixture();
        http.On(HttpMethod.Post, "/search/jql", body => (HttpStatusCode.OK,
            body.Contains("nextPageToken") ? """{"issues":[{"id":"9009"}],"isLast":true}"""
                : """{"issues":[],"nextPageToken":"more","isLast":false}""", "application/json"));
        (await Run(http, Log with { Minutes = 35 })).Status.Should().Be("posted");
        http.Requests.Count(r => r.Url.Contains("search/jql")).Should().Be(2);
        http.Requests.Last().Body.Should().Contain("2100");
    }
}

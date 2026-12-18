namespace Orkka.LocalRunner.Trackers;

using System.Globalization;
using System.Text.Json;
using Orkka.LocalRunner.Contracts;

public sealed partial class JiraCloudClient
{
    // Only reached after explicit confirmation. No automatic date selection, no retries of
    // the POST. After a lost response, reconciliation can only read the issue.
    internal async Task<TrackerWorklogResult> LogWorkAsync(
        TrackerCredential credential, TrackerWorklogCommand command, DateTimeOffset now, CancellationToken ct)
    {
        if (!string.Equals(command.SiteUrl.TrimEnd('/'), credential.SiteUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(command.AccountId) || !NumericId(command.TicketId))
            throw new TrackerException("The Jira site, account or issue has changed. Refresh the connection.");

        var me = await GetAsync(credential, "/rest/api/3/myself", "your Jira account", ct);
        if (me.Str("accountId") != command.AccountId)
            throw new TrackerException("The Jira account changed. Refresh the connection before logging time.");

        // Reconciliation only needs the account and issue. A changed time zone or daily
        // limit must not prevent checking an entry already sent.
        if (command.CheckOnly)
        {
            var mine = (await ReadWorklogsAsync(credential, command.TicketId, ct))
                .FirstOrDefault(w => Author(w) == command.AccountId);
            return mine.ValueKind == JsonValueKind.Undefined
                ? new("absent", Error: "No entry found on Jira. Review the details before submitting again.")
                : new("existing", mine.Str("id"));
        }

        if (me.Str("timeZone") is not { Length: > 0 } zoneId || !TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone))
            throw new TrackerException("Check your Jira account time zone before logging work.");
        if (!DateTime.TryParseExact($"{command.WorkDate} {command.StartTime}", "yyyy-MM-dd HH:mm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || zone.IsInvalidTime(start) || zone.IsAmbiguousTime(start))
            throw new TrackerException("Enter a valid, unambiguous date and time in your Jira time zone.");
        var when = new DateTimeOffset(start, zone.GetUtcOffset(start));
        if (command.Minutes <= 0 || command.DailyLimitMinutes is < 1 or > 1440
            || command.Minutes > command.DailyLimitMinutes || when > now.AddMinutes(-command.Minutes))
            throw new TrackerException("Enter completed work within the daily limit. Check the date, start time and duration.");

        foreach (var row in await ReadWorklogsAsync(credential, command.TicketId, ct))
        {
            if (Author(row) == command.AccountId)
                return new("existing", row.Str("id"));
        }

        // Search all projects, then filter each worklog by author and its start in the
        // user's Jira zone. Include recent confirmed entries not yet in the search index.
        var seconds = new Dictionary<string, int>(command.KnownSeconds, StringComparer.Ordinal);
        var date = command.WorkDate;
        var jql = $"worklogAuthor = currentUser() AND worklogDate = \"{date}\"";
        var issueIds = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;
        for (var page = 0; ; page++)
        {
            if (page >= MaxTicketPages)
                throw new TrackerException("Jira returned too many issues to verify your daily total.");
            var doc = await SearchAsync(credential, jql, ["key"], TicketPageSize, token, ct);
            if (doc.Prop("issues").ValueKind != JsonValueKind.Array)
                throw new TrackerException("Jira did not return a complete worklog search.");
            foreach (var issue in doc.Prop("issues").Items())
            {
                var id = issue.Str("id");
                if (!NumericId(id))
                    throw new TrackerException("Jira returned an invalid issue for the worklog search.");
                issueIds.Add(id!);
            }
            if (doc.Prop("isLast").ValueKind == JsonValueKind.True) break;
            token = doc.Str("nextPageToken");
            if (string.IsNullOrEmpty(token))
            {
                if (doc.Prop("isLast").ValueKind == JsonValueKind.False)
                    throw new TrackerException("Jira could not verify your full daily total.");
                break;
            }
        }

        foreach (var id in issueIds)
        {
            foreach (var item in await ReadWorklogsAsync(credential, id, ct))
            {
                if (Author(item) != command.AccountId) continue;
                if (id == command.TicketId) return new("existing", item.Str("id"));
                if (ParseDate(item.Str("started")) is not { } at || item.Str("id") is not { Length: > 0 } entryId
                    || item.Prop("timeSpentSeconds") is not { ValueKind: JsonValueKind.Number } number
                    || !number.TryGetInt32(out var spent) || spent < 0)
                    throw new TrackerException("A Jira worklog could not be read. Check your daily total in Jira.");
                if (TimeZoneInfo.ConvertTime(at, zone).Date == start.Date)
                    seconds[entryId] = spent;
                else
                    seconds.Remove(entryId);
            }
        }
        var used = seconds.Values.Sum(v => (long)v);
        if (used + command.Minutes * 60L > command.DailyLimitMinutes * 60L)
            return new("failed", Error: $"You already have {used / 60m:0.##} minutes on {date}. "
                + $"This entry exceeds the daily limit of {command.DailyLimitMinutes} minutes.");

        var timestamp = when.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
        var body = new { started = timestamp.Remove(timestamp.Length - 3, 1), timeSpentSeconds = command.Minutes * 60 };
        var url = $"{credential.SiteUrl}/rest/api/3/issue/{command.TicketId}/worklog?adjustEstimate=auto";
        try
        {
            var request = TrackerHttp.Request(HttpMethod.Post, url, credential, body);
            var (status, response, media) = await TrackerHttp.SendAsync(http, request, Name, ct);
            if ((int)status is >= 400 and < 500)
                return new("failed", Error: credential.Scrub(DescribeError(credential, status, response, "logging work")));
            if (Interpret(credential, status, response, media, "logging work").Str("id") is { Length: > 0 } remoteId)
                return new("posted", remoteId);
        }
        catch (Exception ex) when (ex is TrackerException or OperationCanceledException or HttpRequestException)
        {
            // A lost HTTP response may still have committed the entry.
        }
        return new("uncertain", Error: "Jira did not confirm the entry. Check Jira before retrying.");
    }

    private static bool NumericId(string? id) => !string.IsNullOrEmpty(id) && id.All(char.IsAsciiDigit);

    private static string Author(JsonElement worklog) => worklog.Prop("author").Str("accountId")
        ?? throw new TrackerException("Jira did not identify the author of a worklog.");

    private async Task<List<JsonElement>> ReadWorklogsAsync(TrackerCredential credential, string issueId, CancellationToken ct)
    {
        var rows = new List<JsonElement>();
        for (var page = 0; page < 50; page++)
        {
            var path = $"/rest/api/3/issue/{issueId}/worklog?startAt={rows.Count}&maxResults=1000";
            var doc = await GetAsync(credential, path, "issue worklogs", ct);
            if (doc.Prop("worklogs").ValueKind != JsonValueKind.Array ||
                doc.Prop("total") is not { ValueKind: JsonValueKind.Number } count ||
                !count.TryGetInt32(out var total) || total < 0 ||
                doc.Prop("startAt") is { ValueKind: JsonValueKind.Number } offset && offset.GetInt32() != rows.Count)
                break;
            var before = rows.Count;
            rows.AddRange(doc.Prop("worklogs").Items());
            if (rows.Count == total) return rows;
            if (rows.Count == before || rows.Count > total) break;
        }
        throw new TrackerException("Jira did not return the full worklog history. No time was posted.");
    }
}

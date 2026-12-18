namespace Orkka.Modules.Trackers.Features.Worklogs;

using System.Globalization;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Orkka.LocalRunner.Contracts;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Modules.Trackers.Domain;
using Orkka.Modules.Trackers.Infrastructure;
using Orkka.SharedKernel.Security;

public sealed record WorklogEntry(string WorkDate, string StartTime, int Minutes, string Status,
    string? Error, DateTimeOffset RecordedAt);

public sealed record WorklogCard(string TicketKey, string Kind, Ulid ConnectionId, string? Account,
    int SuggestedMinutes, int DailyLimitMinutes, bool CanLog, bool CanCheck, WorklogEntry[] History);

public sealed record ConfirmWorklogRequest(string TicketKey, Ulid ConnectionId, string WorkDate,
    string StartTime, int Minutes, bool Confirmed, bool CheckOnly = false);

public sealed class GetWorklogEndpoint(WorklogService service) : EndpointWithoutRequest<WorklogCard>
{
    public override void Configure() => Get("/api/tasks/{taskId:ulid}/worklog");
    public override async Task HandleAsync(CancellationToken ct)
    {
        var card = await service.ReadAsync(Ulid.Parse(Route<string>("taskId")), ct);
        if (card is null) await Send.NoContentAsync(ct);
        else await Send.OkAsync(card, ct);
    }
}

public sealed class ConfirmWorklogEndpoint(ICurrentUser user, WorklogService service)
    : Endpoint<ConfirmWorklogRequest, WorklogCard>
{
    public override void Configure() => Post("/api/tasks/{taskId:ulid}/worklog");

    public override async Task HandleAsync(ConfirmWorklogRequest request, CancellationToken ct)
    {
        if (!await PermissionGuard.AuthorizeAsync(user, this, Permission.TasksExecute)) return;
        var (card, error) = await service.ConfirmAsync(Ulid.Parse(Route<string>("taskId")), request, ct);
        if (error != null) ThrowError(error);
        else if (card == null) await Send.NotFoundAsync(ct);
        else await Send.OkAsync(card, ct);
    }
}

// GET performs no tracker calls. Only a confirmed POST may relay a worklog. Credentials
// and the API remain on the owner's runner, and the browser cannot choose the target.
public sealed class WorklogService(
    TrackersDbContext db, ITasksApi tasks, ICurrentUser user, IJiraWorklogRelay relay)
{
    // One local host. Serialize different tickets too, since they share the daily allowance.
    private static readonly SemaphoreSlim Writer = new(1, 1);
    private sealed record Source(TicketLink Link, ProjectTrackerConfig Config, TrackerConnection Connection,
        bool Eligible, List<TicketWorklog> History)
    {
        public TicketWorklog? Active => History.FirstOrDefault(w => w.Status != "failed");
        public bool CanCheck => Active is { Status: "uncertain" or "pending" };
        public WorklogCard Card() => new(Link.TicketKey, Link.Kind, Connection.Id, Connection.DisplayName,
            Config.SuggestedMinutes, Config.DailyLimitMinutes, Eligible && Active == null,
            CanCheck && Config.Enabled && Config.TimeLoggingEnabled,
            [.. History.Select(w => new WorklogEntry(w.WorkDate, w.StartTime, w.Minutes, w.Status, w.Error, w.CreatedAt))]);
    }

    private IQueryable<TicketWorklog> Mine => db.Worklogs.Where(w => w.OrgId == user.OrgId && w.UserId == user.UserId);

    private async Task<Source?> ResolveAsync(Ulid taskId, CancellationToken ct)
    {
        var root = await tasks.GetTrackerRootTaskIdAsync(taskId, ct) ?? taskId;
        // A story's first member has two links. Log only against the individual ticket.
        var link = await db.TicketLinks.AsNoTracking().FirstOrDefaultAsync(l =>
            l.OrgId == user.OrgId && l.TaskId == root && l.Role != TicketRole.Story, ct);
        if (link == null) return null;
        var config = await db.ProjectConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == link.ConfigId
            && c.ProjectId == link.ProjectId && c.OrgId == user.OrgId && c.OwnerUserId == user.UserId, ct);
        if (config == null) return null;
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == config.TrackerConnectionId
            && c.OrgId == user.OrgId && c.UserId == user.UserId && c.Kind == link.Kind && c.SiteUrl == link.SiteUrl, ct);
        if (connection == null) return null;

        var history = await Mine.Where(w => w.Kind == link.Kind && w.SiteUrl == link.SiteUrl && w.TicketId == link.TicketId)
            .OrderByDescending(w => w.CreatedAt).ThenByDescending(w => w.Id).ToListAsync(ct);
        if (!config.TimeLoggingEnabled && history.Count == 0) return null;
        var state = (await tasks.GetTrackerTaskStatesAsync([root], ct)).FirstOrDefault();
        var published = state is { PublishedPrUrl: not null } or { HasPublishedMember: true };
        if (!published && link.Role == TicketRole.SubTask && link.GroupId is { } groupId)
        {
            var story = (await tasks.GetTrackerGroupStatesAsync([groupId], ct)).FirstOrDefault();
            published = story is { ReadyAt: not null } && story.Branches.Any(b => b.ForgePrUrl != null);
        }
        var eligible = config.Enabled && config.TimeLoggingEnabled && published && link.AssignedToOwner
            && state is { IsArchived: false, HoldWrites: false, IsFollowUp: false };
        if (!eligible && history.Count == 0) return null;
        return new Source(link, config, connection, eligible, history);
    }

    public async Task<WorklogCard?> ReadAsync(Ulid taskId, CancellationToken ct)
    {
        var source = await ResolveAsync(taskId, ct);
        if (source != null) return source.Card();
        // A returned ticket now points at another task. Keep the original receipt visible.
        var past = await Mine.AsNoTracking().Where(w => w.TaskId == taskId).OrderByDescending(w => w.CreatedAt).ToListAsync(ct);
        if (past.Count == 0) return null;
        return new(past[0].TicketKey, past[0].Kind, default, null, 0, 0, false, false,
            [.. past.Select(w => new WorklogEntry(w.WorkDate, w.StartTime, w.Minutes, w.Status, w.Error, w.CreatedAt))]);
    }

    public async Task<(WorklogCard? Card, string? Error)> ConfirmAsync(
        Ulid taskId, ConfirmWorklogRequest request, CancellationToken ct)
    {
        if (!request.Confirmed) return (null, "Confirm the work date and actual time before submitting.");
        await Writer.WaitAsync(ct);
        try
        {
            var source = await ResolveAsync(taskId, ct);
            if (source == null) return (null, null);
            var (link, config, connection, _, history) = source;
            if (!config.Enabled || !config.TimeLoggingEnabled || request.ConnectionId != connection.Id
                || request.TicketKey != link.TicketKey)
                return (null, "The ticket source changed. Refresh this task.");
            var jira = link.Kind == TrackerKinds.Jira;
            if (jira && string.IsNullOrWhiteSpace(connection.AccountId))
                return (null, "Test the Jira connection to verify your account first.");

            TicketWorklog row;
            if (request.CheckOnly)
            {
                if (!jira || !source.CanCheck) return (null, "There is no unconfirmed entry to check.");
                row = source.Active!;
            }
            else
            {
                if (!source.Eligible || source.Active != null) return (source.Card(), null);
                if (request.Minutes < 1 || request.Minutes > config.DailyLimitMinutes
                    || !DateTime.TryParseExact($"{request.WorkDate} {request.StartTime}", "yyyy-MM-dd HH:mm",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) || !jira && start > DateTime.Now.AddMinutes(-request.Minutes))
                    return (null, "Check the work date, start time and duration.");
                row = new TicketWorklog
                {
                    Id = Ulid.NewUlid(), OrgId = user.OrgId, UserId = user.UserId,
                    ProjectId = link.ProjectId, TaskId = link.TaskId, TicketId = link.TicketId,
                    Kind = link.Kind, SiteUrl = link.SiteUrl, TicketKey = link.TicketKey,
                    WorkDate = request.WorkDate, StartTime = request.StartTime, Minutes = request.Minutes,
                    Status = jira ? "pending" : "local",
                };
                var day = Mine.Where(w => w.WorkDate == row.WorkDate);
                if (!jira)
                {
                    var total = await day.Where(w => w.Status == "local").SumAsync(w => w.Minutes, ct);
                    if (total + row.Minutes > config.DailyLimitMinutes)
                        return (null, $"You already recorded {total} minutes locally. This entry exceeds the daily limit.");
                }
                else if (await day.AnyAsync(w => w.Kind == link.Kind && w.SiteUrl == link.SiteUrl
                    && (w.Status == "pending" || w.Status == "uncertain"), ct))
                    return (null, "Check the outstanding Jira worklog for this date before submitting another one.");
                db.Worklogs.Add(row);
                // Persist the reservation BEFORE contacting Jira. A restart never resends the POST.
                await db.SaveChangesAsync(ct);
                history.Insert(0, row);
                if (!jira) return (source.Card(), null);
            }

            var known = await Mine.Where(w => w.Kind == link.Kind && w.SiteUrl == link.SiteUrl
                    && w.WorkDate == row.WorkDate && w.Status == "posted" && w.RemoteId != null)
                .ToDictionaryAsync(w => w.RemoteId!, w => w.Minutes * 60, ct);
            TrackerWorklogResult result;
            try
            {
                result = await relay.SendAsync(connection.ConnectionKey, new TrackerWorklogCommand(
                    connection.SiteUrl, connection.AccountId!, link.TicketId, row.WorkDate, row.StartTime,
                    row.Minutes, config.DailyLimitMinutes, request.CheckOnly, known), ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                result = new("uncertain", Error: "The runner did not confirm the entry. Check Jira before trying again.");
            }
            // An offline or failed check cannot release a reservation. Only an actual
            // read of the issue with no matching worklog permits a corrected submission.
            row.Status = (request.CheckOnly, result.Status) switch
            {
                (_, "existing") => "existing",
                (false, "posted") => "posted",
                (false, "failed") or (true, "absent") => "failed",
                _ => "uncertain",
            };
            row.Error = result.Error;
            row.RemoteId = result.RemoteId;
            await db.SaveChangesAsync(CancellationToken.None);
            return (source.Card(), null);
        }
        finally
        {
            Writer.Release();
        }
    }
}

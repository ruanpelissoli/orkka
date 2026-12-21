namespace Orkka.Modules.Trackers.PublicApi;

using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orkka.LocalRunner.Contracts;
using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Modules.Trackers.Contracts;
using Orkka.Modules.Trackers.Domain;
using Orkka.Modules.Trackers.Infrastructure;

/// <summary>
/// The Trackers module's public surface: connections from the runner's Hello, and ingestion —
/// which ticket sources a runner polls, and what its reports do to the board.
///
/// Everything here runs in the Worker's runner hub, which has no signed-in user: the tenant
/// filter is off, so every query scopes by org and user by hand, and nothing in a report is
/// trusted to name a project — the config id is checked against the reporter's own.
/// </summary>
internal sealed partial class TrackersApi(
    TrackersDbContext db,
    ITasksApi tasksApi,
    IProjectsApi projectsApi,
    IRepoRouter repoRouter,
    ILogger<TrackersApi> logger,
    // Optional so tests that build the ingestion alone keep compiling; DI always supplies it.
    Orkka.Modules.SourceControl.Contracts.IStoryPullRequests? storyPullRequests = null) : ITrackersApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // A comment or an update note larger than this is cut — the full text is in the tracker.
    private const int MaxNoteChars = 6_000;

    public async Task UpsertRunnerConnectionsAsync(
        Ulid orgId, string userId, string machineName,
        IReadOnlyList<RunnerTrackerConnection> connections, CancellationToken ct = default)
    {
        var existing = await db.Connections.IgnoreQueryFilters()
            .Where(c => c.OrgId == orgId && c.UserId == userId)
            .ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var reported = new HashSet<string>(StringComparer.Ordinal);

        foreach (var c in connections)
        {
            if (string.IsNullOrWhiteSpace(c.Id) || !reported.Add(c.Id))
                continue;

            var row = existing.FirstOrDefault(e => e.ConnectionKey == c.Id);
            if (row is null)
            {
                row = new TrackerConnection
                {
                    Id = Ulid.NewUlid(),
                    OrgId = orgId,
                    UserId = userId,
                    ConnectionKey = c.Id,
                    Kind = c.Kind,
                    SiteUrl = c.SiteUrl,
                    MachineName = machineName,
                };
                db.Connections.Add(row);
            }

            row.Kind = c.Kind;
            row.AuthMode = c.AuthMode;
            row.SiteUrl = c.SiteUrl;
            row.AccountId = c.AccountId;
            row.DisplayName = c.DisplayName;
            row.Healthy = c.Healthy;
            row.HealthDetail = Truncate(c.HealthDetail, 1000);
            row.CheckedAt = c.CheckedAt;
            row.MachineName = machineName;
            row.LastSeenAt = now;
        }

        // A connection this machine no longer holds was removed there (`./orkka tracker
        // remove`). Only this machine's: the user's other machines speak for themselves. A
        // project still pointing at it keeps its configuration and reports the connection
        // missing — deleting a project's ticket source because a laptop was reinstalled
        // would lose the epic mapping someone built by hand.
        foreach (var gone in existing.Where(e => e.MachineName == machineName && !reported.Contains(e.ConnectionKey)))
        {
            gone.Healthy = false;
            gone.HealthDetail = $"No longer on {machineName} — add it again with `./orkka tracker add`.";
        }

        await db.SaveChangesAsync(ct);
    }

    // ── Polling ─────────────────────────────────────────────────────────────

    /// <summary>A ticket whose pull request opened this long ago stops being tracked (when
    /// "Merged" is not mapped, nothing else would end it).</summary>
    internal static readonly TimeSpan TrackAfterPrOpenedFor = TimeSpan.FromDays(30);

    internal const string OldRunnerBoardError =
        "This ticket source is limited to a board, and the Orkka polling it is too old to know boards — update Orkka on that machine (`git pull`, then `./orkka start`).";

    internal const string SetupPendingError =
        "This project's setup is not finished — open the project and press Start before its tickets are pulled.";

    internal const string OldRunnerGitHubError =
        "This ticket source is a GitHub project, and the Orkka polling it is too old to know GitHub — update Orkka on that machine (`git pull`, then `./orkka start`).";

    public async Task<TrackerSyncResponse> SyncAsync(
        Ulid orgId, string userId, TrackerSyncRequest request, CancellationToken ct = default,
        bool supersedesOtherInstances = false)
    {
        if (request.ConnectionIds.Length == 0 || string.IsNullOrWhiteSpace(request.InstanceId))
            return new TrackerSyncResponse([]);

        var connections = await db.Connections.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.OrgId == orgId && c.UserId == userId && request.ConnectionIds.Contains(c.ConnectionKey))
            .ToListAsync(ct);
        if (connections.Count == 0)
            return new TrackerSyncResponse([]);
        var byId = connections.ToDictionary(c => c.Id);

        var now = DateTimeOffset.UtcNow;
        var candidates = await db.ProjectConfigs.IgnoreQueryFilters().AsNoTracking()
            .Include(c => c.Epics)
            .Where(c => c.OrgId == orgId && c.OwnerUserId == userId && c.Enabled
                && byId.Keys.Contains(c.TrackerConnectionId))
            .ToListAsync(ct);

        // A project whose guided setup was not finished (Start not pressed) is not polled at all:
        // nothing is imported before the developer saw the preview and chose to start.
        var setupPending = candidates.Count == 0
            ? null
            : await projectsApi.GetSetupPendingProjectIdsAsync([.. candidates.Select(c => c.ProjectId).Distinct()], ct);

        var assignments = new List<TrackerPollAssignment>();
        var knowsBoards = request.Features?.Contains(TrackerSyncFeatures.Boards, StringComparer.Ordinal) is true;
        var knowsGitHub = request.Features?.Contains(TrackerSyncFeatures.GitHub, StringComparer.Ordinal) is true;
        foreach (var config in candidates)
        {
            if (setupPending?.Contains(config.ProjectId) is true)
                continue;

            var due = config.LastPolledAt is not { } last
                || now - last >= TimeSpan.FromSeconds(config.PollIntervalSeconds);
            var epicRules = config.Epics.Where(e => e.Kind == TrackerRuleKind.Epic).ToList();
            // A source limited to epics with none configured has nothing to ask for.
            if (!due || (config.ScopeMode == TrackerScopeMode.Epics && epicRules.Count == 0))
                continue;

            // A runner that predates boards would ignore the board and pick up the whole project.
            // It gets nothing; the settings page says why.
            // Likewise a runner that predates GitHub would ignore the status field and the
            // repository filter (and could not read the project at all).
            var connectionKind = byId[config.TrackerConnectionId].Kind;
            var tooOld = connectionKind == TrackerKinds.GitHub && !knowsGitHub ? OldRunnerGitHubError
                : config.BoardId is not null && !knowsBoards ? OldRunnerBoardError
                : null;
            if (tooOld is not null)
            {
                await db.ProjectConfigs.IgnoreQueryFilters()
                    .Where(c => c.Id == config.Id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(c => c.LastPollError, tooOld)
                        .SetProperty(c => c.LastPolledAt, now), ct);
                continue;
            }

            // The lease is taken with a conditional update: two machines asking at once both
            // read "free", only one write lands. It outlives a couple of missed polls so a
            // machine that briefly drops does not hand the source to another and back.
            // The owner's active runner connection takes it over outright: the host keeps one
            // connection per workspace and user, so another holder is a process it replaced —
            // waiting out that lease paused intake for five minutes after every restart.
            var leaseUntil = now + TimeSpan.FromSeconds(Math.Max(config.PollIntervalSeconds * 3, 300));
            var taken = await db.ProjectConfigs.IgnoreQueryFilters()
                .Where(c => c.Id == config.Id
                    && (supersedesOtherInstances || c.LeaseHolder == null
                        || c.LeaseHolder == request.InstanceId || c.LeaseExpiresAt < now))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.LeaseHolder, request.InstanceId)
                    .SetProperty(c => c.LeaseExpiresAt, leaseUntil), ct);
            if (taken == 0)
                continue;

            var trackedLinks = await TrackedLinksAsync(config.Id, now, ct);
            assignments.Add(await AssignmentAsync(config, byId[config.TrackerConnectionId], trackedLinks, ct));
        }

        var (transitions, prChecks) = await PlanWriteBackAsync(orgId, userId, connections, ct);
        return new TrackerSyncResponse([.. assignments], transitions, prChecks);
    }

    /// <summary>One source's poll, as the runner is handed it — by the real poll and by the setup
    /// page's dry run alike.</summary>
    private async Task<TrackerPollAssignment> AssignmentAsync(
        ProjectTrackerConfig config, TrackerConnection connection, IReadOnlyList<TicketLink> trackedLinks, CancellationToken ct)
    {
        var map = Features.ProjectConfig.ProjectTrackerMappers.ParseStatusMap(config.StatusMapJson);
        var known = trackedLinks
            // A return may change only the status or comments. Ask for the full context again.
            .Select(l => WasDone(l, map) ? new TrackerKnownTicket(l.TicketKey, null, null)
                : new TrackerKnownTicket(l.TicketKey, l.ContentHash, l.LastCommentAt))
            // Keys Orkka needs read but does not track: a Story's new sub-tasks (so they can
            // join the story) and the parent Story of a sub-task worked on its own (for its
            // context). No hash, so their text travels.
            .Concat((await ExtraKnownKeysAsync(config.Id, ct))
                .Where(k => !trackedLinks.Any(l => string.Equals(l.TicketKey, k, StringComparison.OrdinalIgnoreCase)))
                .Select(k => new TrackerKnownTicket(k, null, null)))
            .ToArray();

        var epicRules = config.Epics.Where(e => e.Kind == TrackerRuleKind.Epic);
        return new TrackerPollAssignment(
            config.Id.ToString(), connection.ConnectionKey, connection.Kind, config.Scope,
            [.. epicRules.OrderBy(e => e.Position).Select(e => e.EpicKey)], config.ExtraClause, config.IncludeDescendants,
            known,
            config.ScopeMode == TrackerScopeMode.Epics ? TrackerScopeModes.Epics : TrackerScopeModes.All,
            Features.ProjectConfig.ProjectTrackerMappers.ParseIntakeStatuses(config.IntakeStatusesJson),
            config.BoardId,
            config.BoardId is null ? null : config.BoardName,
            connection.Kind == TrackerKinds.GitHub ? config.StatusField : null,
            connection.Kind == TrackerKinds.GitHub
                ? Features.ProjectConfig.ProjectTrackerMappers.ParseRepoFilter(config.RepoFilterJson)
                : null);
    }

    /// <summary>
    /// The tickets read on every poll whatever their status: links whose task is not archived,
    /// that have not been merged, and that are less than <see cref="TrackAfterPrOpenedFor"/> past
    /// their pull request opening — regardless of who they are assigned to now. Links that just
    /// dropped out get <see cref="TicketLink.TrackingEndedAt"/>.
    /// </summary>
    /// <param name="persist">False for the dry run: the same answer, but nothing is ended.</param>
    internal async Task<List<TicketLink>> TrackedLinksAsync(Ulid configId, DateTimeOffset now, CancellationToken ct, bool persist = true)
    {
        var query = db.TicketLinks.IgnoreQueryFilters()
            .Where(l => l.ConfigId == configId && l.TrackingEndedAt == null);
        var links = await (persist ? query : query.AsNoTracking()).ToListAsync(ct);
        if (links.Count == 0)
            return links;

        var states = (await tasksApi.GetTrackerTaskStatesAsync([.. links.Select(l => l.TaskId)], ct))
            .ToDictionary(s => s.TaskId);
        var groups = await GroupStatesAsync(links, ct);
        var tracked = new List<TicketLink>(links.Count);
        var ended = false;
        foreach (var link in links)
        {
            var archived = link.GroupId is { } gid && groups.TryGetValue(gid, out var group)
                ? StoryLinkGone(link, group)
                : !states.TryGetValue(link.TaskId, out var state) || state.IsArchived;
            var finished = link.SyncedPhase == TrackerPhase.Merged
                || (link.SyncedPhase == TrackerPhase.PrOpened && link.SyncedAt is { } at && now - at > TrackAfterPrOpenedFor);
            if (archived || finished)
            {
                link.TrackingEndedAt = now;
                ended = true;
                continue;
            }
            tracked.Add(link);
        }
        if (ended && persist)
            await db.SaveChangesAsync(ct);
        return tracked;
    }

    public async Task<TrackerReportAck> ReportAsync(
        Ulid orgId, string userId, TrackerTicketReport report, CancellationToken ct = default)
    {
        if (!Ulid.TryParse(report.ConfigId, out var configId))
            return new TrackerReportAck(false, "Unknown ticket source.");

        var config = await db.ProjectConfigs.IgnoreQueryFilters()
            .Include(c => c.Epics)
            .FirstOrDefaultAsync(c => c.Id == configId && c.OrgId == orgId && c.OwnerUserId == userId, ct);
        if (config is null)
            return new TrackerReportAck(false, "Unknown ticket source.");
        if (config.LeaseHolder != report.InstanceId)
            return new TrackerReportAck(false, "Another machine is polling this ticket source now.");
        // Belt and braces with SyncAsync: a lease taken before Start was taken back (a project
        // set up again) still imports nothing.
        if ((await projectsApi.GetSetupPendingProjectIdsAsync([config.ProjectId], ct))?.Contains(config.ProjectId) is true)
            return new TrackerReportAck(false, SetupPendingError);

        config.LastPolledAt = report.PolledAt;
        if (!report.Ok)
        {
            // A failed poll says nothing about which tickets still exist: record the reason for
            // the settings page and change nothing else.
            config.LastPollError = Truncate(report.Error ?? "The tracker could not be reached.", 2000);
            await db.SaveChangesAsync(ct);
            return new TrackerReportAck(true);
        }

        config.LastPollError = null;

        var connection = await db.Connections.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == config.TrackerConnectionId, ct);
        if (connection is null)
        {
            await db.SaveChangesAsync(ct);
            return new TrackerReportAck(false, "The ticket source's connection is gone.");
        }

        var links = await db.TicketLinks.IgnoreQueryFilters()
            .Where(l => l.ConfigId == config.Id)
            .ToDictionaryAsync(l => l.TicketKey, StringComparer.OrdinalIgnoreCase, ct);
        var tracked = links.Values.Where(l => l.TrackingEndedAt == null).ToList();
        var statusMap = Features.ProjectConfig.ProjectTrackerMappers.ParseStatusMap(config.StatusMapJson);
        var candidates = report.Tickets.Where(IsNewTaskCandidate).Select(t => t.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var states = (await tasksApi.GetTrackerTaskStatesAsync([.. links.Values
                .Where(l => l.TrackingEndedAt == null || candidates.Contains(l.TicketKey) && WasDone(l, statusMap))
                .Select(l => l.TaskId)], ct)).ToDictionary(s => s.TaskId);
        var tracker = TrackerName(connection.Kind);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var router = new ImportContext(config, connection, null)
        {
            Settings = (await projectsApi.GetProjectSummaryAsync(config.ProjectId, ct))?.Settings,
        };
        var created = 0;

        // What is new work in this report — the same decision the setup page's dry run shows
        // (PlanIntake). Stories first: a Story and its sub-tasks arrive in one report in any
        // order, and a sub-task must become a member of its Story rather than a task of its own.
        var intakeStatuses = Features.ProjectConfig.ProjectTrackerMappers.ParseIntakeStatuses(config.IntakeStatusesJson);
        var stories = new StoryReport(report.Tickets, links, intakeStatuses);
        // Tickets the developer asked for by key come first: imported whatever their status or
        // assignee, so intake below sees them as linked.
        created += await ProcessImportsAsync(router, stories, tracker, ct);
        var plan = PlanIntake(report.Tickets, links.Keys, intakeStatuses, config.StoryMode != 0);
        if (config.StoryMode != 0)
            created += await IngestStoriesAsync(router, stories, plan.Stories, tracker, ct);

        foreach (var ticket in report.Tickets)
        {
            if (!seen.Add(ticket.Key))
                continue;

            try
            {
                if (links.TryGetValue(ticket.Key, out var link))
                {
                    if (stories.JustImported.Contains(ticket.Key))
                    {
                        // Imported as part of its Story above; nothing more to sync this poll.
                    }
                    else if (WasDone(link, statusMap) && IsNewTaskCandidate(ticket)
                        && ticket.StatusCategory != "done" && ticket.Status is { Length: > 0 } returnedTo
                        && !TrackerStatusNames.Targets(statusMap.ReopenFrom!).Contains(returnedTo.Trim(), StringComparer.OrdinalIgnoreCase)
                        && states.TryGetValue(link.TaskId, out var prior) && !prior.IsArchived && !prior.HoldWrites
                        && (prior.ForgeMerged || prior.LandedInFolder))
                    {
                        // Only a return to the owner's actual intake can make a new task. A late
                        // comment, a duplicate poll or a task still awaiting merge never does.
                        if (ticket.Body is not null)
                        {
                            router.Repos ??= await projectsApi.ListReposAsync(config.ProjectId, ct);
                            if (await ImportAsync(router, ticket, ct, rework: (link, prior)) is not null)
                                created++;
                        }
                    }
                    else if (link.TrackingEndedAt is null && link.Role == TicketRole.Story)
                    {
                        await ApplyToStoryTicketAsync(link, ticket, tracker, ct);
                    }
                    else if (link.TrackingEndedAt is null)
                    {
                        await ApplyToTrackedTicketAsync(link, ticket, tracker, states.GetValueOrDefault(link.TaskId)?.Started == true, ct);
                    }
                    else if (ticket.InIntake && ticket.AssignedToMe && !link.AssignedToOwner)
                    {
                        // Orkka retired it (reassigned, closed before work started, vanished) and
                        // it is back in the developer's To Do: track it again. A task a person
                        // archived (still "assigned to owner") stays archived.
                        link.TrackingEndedAt = null;
                        link.AssignedToOwner = true;
                        await tasksApi.ReviveTrackerTaskAsync(link.TaskId,
                            $"{link.TicketKey} is back in your queue in {tracker}.", ct);
                        await ApplyToTrackedTicketAsync(link, ticket, tracker, false, ct);
                    }
                }
                else if (IsNewTaskCandidate(ticket))
                {
                    router.Repos ??=await projectsApi.ListReposAsync(config.ProjectId, ct);
                    if (await ImportAsync(router, ticket, ct) is { } newLink)
                    {
                        db.TicketLinks.Add(newLink);
                        links[ticket.Key] = newLink;
                        created++;
                    }
                }
                // Anything else is a Story's sub-task (handled above), or a Story read only so a
                // sub-task worked on its own can carry its context.
                FillParentContext(links.Values, ticket);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One bad ticket must not cost the rest of the poll.
                logger.LogWarning(ex, "Could not ingest ticket {Key} for source {ConfigId}", ticket.Key, config.Id);
            }
        }

        // The tracking read asked for every tracked key: one missing from a successful report no
        // longer exists for this account — deleted, moved to another project, or hidden from it.
        foreach (var link in tracked.Where(l => !seen.Contains(l.TicketKey)))
        {
            link.AssignedToOwner = false;
            link.TrackingEndedAt = DateTimeOffset.UtcNow;
            var gone = $"{link.TicketKey} no longer exists in {tracker} for your account (deleted, moved to another project, "
                + "or no longer visible to you).";
            if (link.Role == TicketRole.Story)
            {
                // The Story ticket vanished; its sub-tasks are tracked on their own links and
                // the work already on the shared branch carries on.
                await tasksApi.AddTaskMessageAsync(link.TaskId, "system",
                    $"{gone} Its sub-tasks keep going.", MessageType.SystemEvent, ct: ct);
                continue;
            }
            await RetireLinkAsync(link, gone, ct);
        }

        await db.SaveChangesAsync(ct);

        // After the save: the Tasks module writes through its own context.
        await ReconcileDependenciesAsync(config, links, ct);

        if (created > 0)
            logger.LogInformation("Imported {Count} ticket(s) for source {ConfigId}", created, config.Id);
        return new TrackerReportAck(true);
    }

    /// <summary>
    /// A ticket Orkka tracks, as it is now. Its status, parent, text and comments always sync —
    /// moving from To Do to In Progress changes nothing else. It is retired only when it is
    /// reassigned (archived if nothing started, else left running with a note) or closed in the
    /// tracker before any work started; reassigned back, it is revived.
    /// </summary>
    private async Task ApplyToTrackedTicketAsync(
        TicketLink link, TrackerTicket ticket, string tracker, bool started, CancellationToken ct)
    {
        link.LastSeenAt = DateTimeOffset.UtcNow;
        link.TicketUrl = ticket.Url;
        link.EpicKey = ticket.EpicKey ?? link.EpicKey;
        link.ParentKey = ticket.ParentKey ?? link.ParentKey;
        ApplyHierarchy(link, ticket);
        if ((ticket.Status ?? ticket.Body?.Status) is { } status)
        {
            // A previously blocked transition may now be available from the new status.
            if (link.TransitionAttempts > 0 && link.RemoteStatus != null
                && !string.Equals(link.RemoteStatus.Trim(), status.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                link.TransitionAttempts = 0;
                link.PendingSince = null;
                link.LastTransitionError = null;
            }
            link.RemoteStatus = Truncate(status, 200);
        }

        // A Story's sub-task's assignment and status are judged by the Story pass
        // (ReleaseNotMineMembersAsync); here only closing it before work started retires it.
        var subTask = link.Role == TicketRole.SubTask;
        if (subTask)
        {
            if (link.AssignedToOwner && !started && ticket.StatusCategory == "done")
            {
                link.AssignedToOwner = false;
                if (await RetireLinkAsync(link, $"{link.TicketKey} was moved to “{link.RemoteStatus}” in {tracker}.", ct))
                    link.TrackingEndedAt = DateTimeOffset.UtcNow;
            }
        }
        else if (!link.AssignedToOwner && ticket.AssignedToMe)
        {
            link.AssignedToOwner = true;
            await tasksApi.ReviveTrackerTaskAsync(link.TaskId,
                $"{link.TicketKey} is assigned to you again in {tracker}.", ct);
        }
        else if (link.AssignedToOwner && !ticket.AssignedToMe && !link.Pinned)
        {
            // A pinned ticket (imported by hand) stays: the developer asked for it, whoever has it.
            link.AssignedToOwner = false;
            var outcome = await tasksApi.RetireTrackerTaskAsync(link.TaskId,
                $"{link.TicketKey} was reassigned in {tracker} — it is no longer assigned to you.", ct);
            if (outcome != TrackerTaskRetirement.Held)
                link.TrackingEndedAt = DateTimeOffset.UtcNow;
        }
        else if (link.AssignedToOwner && !started && ticket.StatusCategory == "done")
        {
            // Closed in the tracker before anything started. Once work has started a done status
            // is left alone — it may well be Orkka's own write-back.
            link.AssignedToOwner = false;
            var outcome = await tasksApi.RetireTrackerTaskAsync(link.TaskId,
                $"{link.TicketKey} was moved to “{link.RemoteStatus}” in {tracker}.", ct);
            if (outcome != TrackerTaskRetirement.Held)
                link.TrackingEndedAt = DateTimeOffset.UtcNow;
        }

        if (ticket.Body is { } body && ticket.ContentHash != link.ContentHash)
        {
            link.AttachmentsJson = JsonSerializer.Serialize(body.Attachments, Json);
            var title = TaskTitle(ticket.Key, body.Title);
            var description = TaskDescription(body);
            if (!await tasksApi.TryRewriteTrackerTaskAsync(link.TaskId, title, description, ct))
            {
                // Work has started on the old text — the agent gets the change as a note rather
                // than a description rewritten under it.
                await tasksApi.AddTaskMessageAsync(link.TaskId, "system",
                    Truncate($"{ticket.Key} was updated in {tracker}. The ticket now reads:\n\n### {body.Title}\n\n{description}",
                        MaxNoteChars)!,
                    MessageType.SystemEvent, ct: ct);
            }
            link.ContentHash = ticket.ContentHash;
        }

        await AddCommentsAsync(link, ticket, tracker, ct);
    }

    /// <summary>What one report's imports share; the project's repositories are read once, on the
    /// first import.</summary>
    private sealed class ImportContext(ProjectTrackerConfig config, TrackerConnection connection, IReadOnlyList<RepoSummary>? repos)
    {
        public ProjectSettingsDto? Settings { get; init; }
        public ProjectTrackerConfig Config { get; } = config;
        public TrackerConnection Connection { get; } = connection;
        public IReadOnlyList<RepoSummary>? Repos { get; set; } = repos;
    }

    private static bool WasDone(TicketLink link, TrackerStatusMap map)
        => link.Role == TicketRole.Standalone && link.AssignedToOwner && !link.Pinned
            && map.ReopenFrom is { Length: > 0 } names && link.RemoteStatus is { } status
            && TrackerStatusNames.Targets(names).Contains(status.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <param name="parent">A sub-task worked on its own after its Story's pull request closed:
    /// the Story, carried as the task's "Parent story context".</param>
    private async Task<TicketLink?> ImportAsync(
        ImportContext context, TrackerTicket ticket, CancellationToken ct,
        (string Key, string? Title, string? Description)? parent = null,
        (TicketLink Link, TrackerTaskState State)? rework = null)
    {
        var config = context.Config;
        var connection = context.Connection;
        // A new ticket always arrives with its body (the runner only omits it for tickets the
        // host already tracks).
        if (ticket.Body is not { } body)
        {
            logger.LogWarning("Ticket {Key} for source {ConfigId} arrived without its text — not imported",
                ticket.Key, config.Id);
            return null;
        }

        var repos = context.Repos ?? [];
        TicketRoute route;
        if (rework is { } prior)
        {
            var ids = prior.State.SpansRepoIds ?? [];
            // Never redirect an existing ticket to another repository when its original
            // workspace is no longer configured.
            if (prior.State.RepoId is not { } primary || !repos.Any(r => r.Id == primary)
                || ids.Any(id => !repos.Any(r => r.Id == id)))
                return null;
            route = new TicketRoute(primary, prior.Link.Subpath, ids, "follow-up", null);
        }
        else
            route = await RouteAsync(config, repos, ticket, body, ct);
        var epicRule = ticket.EpicKey is { } epicKey
            ? config.Epics.FirstOrDefault(e => e.Kind == TrackerRuleKind.Epic
                && string.Equals(e.EpicKey, epicKey, StringComparison.OrdinalIgnoreCase))
            : null;
        var epicLabel = epicRule is { EpicTitle: { Length: > 0 } epicTitle }
            ? $"{epicRule.EpicKey} {epicTitle}"
            : ticket.EpicKey;

        var decision = Decide(config.AutoSubmit, context.Settings, body);
        var result = await tasksApi.CreateTrackerTaskAsync(new TrackerTaskSpec(
            config.OrgId, config.ProjectId, route.RepoId, config.OwnerUserId,
            rework is { } previous ? $"rework:{previous.Link.TaskId}" : ExternalRef(connection, ticket.Key),
            ticket.Key, ticket.Url,
            TaskTitle(ticket.Key, body.Title), rework is null ? TaskDescription(body) :
                $"This ticket returned after delivery. Read the latest ticket comments and inspect the available screenshots. "
                + "Reproduce the reported failure on the current base, fix it and verify it with a regression test. "
                + "Ask for clarification if the reason for return is missing.\n\n" + TaskDescription(body),
            MapType(body.Type), MapPriority(body.Priority),
            TaskTags(body.Labels),
            epicLabel,
            route.Subpath,
            route.SpansRepoIds.Count >= 2 ? route.SpansRepoIds : null, decision.Mode, decision.HoldExternal), ct);

        var link = new TicketLink
        {
            Id = Ulid.NewUlid(),
            OrgId = config.OrgId,
            ConfigId = config.Id,
            ProjectId = config.ProjectId,
            TaskId = result.TaskId,
            Kind = connection.Kind,
            SiteUrl = connection.SiteUrl,
            TicketKey = ticket.Key,
            TicketId = ticket.Id,
            TicketUrl = ticket.Url,
            EpicKey = ticket.EpicKey,
            ParentKey = parent?.Key ?? ticket.ParentKey,
            Role = TicketRole.Standalone,
            // A sub-task whose Story is not the developer's: the Story is read on the next poll
            // for its context ("" = wanted, not read yet).
            ParentTitle = parent is { } p ? Truncate(p.Title ?? p.Key, 490) : WantsParentContext(ticket) ? "" : null,
            ParentDescription = parent is { } pd ? Truncate(pd.Description, 19_000) : null,
            RepoId = route.SpansRepoIds.Count >= 2 ? null : route.RepoId,
            Subpath = route.Subpath,
            ContentHash = ticket.ContentHash,
            RemoteStatus = Truncate(ticket.Status ?? body.Status, 200),
            AttachmentsJson = JsonSerializer.Serialize(body.Attachments, Json),
            LastSeenAt = DateTimeOffset.UtcNow,
            Level = ticket.Level,
            BlockedByKeysJson = BlockedByJson(ticket),
        };

        var tracker = TrackerName(connection.Kind);
        if (rework is { } returned)
        {
            // Keep the unique source/key link. The old task, review and PR are immutable.
            // A retry before the link is saved resolves the same new task via its external ref.
            var existing = returned.Link;
            existing.TaskId = result.TaskId;
            existing.TicketId = link.TicketId;
            existing.TicketUrl = link.TicketUrl;
            existing.EpicKey = link.EpicKey;
            existing.ParentKey = link.ParentKey;
            existing.RepoId = link.RepoId;
            existing.TrackingEndedAt = existing.LastCommentAt = existing.PrCheckedAt = null;
            existing.SyncedAt = existing.PendingSince = null;
            existing.SyncedPhase = TrackerPhase.None;
            existing.PendingPhase = null;
            existing.TransitionAttempts = 0;
            existing.LastTransitionError = existing.PrState = null;
            existing.ContentHash = link.ContentHash;
            existing.RemoteStatus = link.RemoteStatus;
            existing.AttachmentsJson = link.AttachmentsJson;
            existing.LastSeenAt = link.LastSeenAt;
            existing.BlockedByKeysJson = link.BlockedByKeysJson;
            link = existing;
        }
        await AddCommentsAsync(link, ticket, tracker, ct);

        if (result.Created)
        {
            if (route.RepoId is null)
            {
                // Nobody could tell where it goes: the developer picks, and the answer continues it.
                await tasksApi.AskTrackerRepoAsync(result.TaskId, [.. repos.Select(r => r.Name)],
                    route.Reason ?? "", decision.Submit, ct);
            }
            else if (decision.Submit)
            {
                var submitted = await tasksApi.SubmitTaskAsync(config.OrgId, result.TaskId, locale: null, ct);
                if (!submitted.Ok)
                    await tasksApi.AddTaskMessageAsync(result.TaskId, "system",
                        $"Imported from {tracker} but not submitted: {submitted.Message}",
                        MessageType.SystemEvent, ct: ct);
            }
        }

        return link;
    }

    /// <summary>Where a new ticket is worked, and how that was decided.</summary>
    /// <summary>The dry run's route source where the poll would ask the repo router.</summary>
    internal const string RouteDecidedAtImport = "router-at-import";

    internal sealed record TicketRoute(Ulid? RepoId, string? Subpath, IReadOnlyList<Ulid> SpansRepoIds, string Source, string? Reason);

    /// <summary>
    /// Routing, first answer wins: the source's rules (epics, then components / labels / area
    /// paths, each in order); the project's only repository; the source's default repository; the
    /// repo router on the owner's runner (one repository it is sure of, or several = a cross-repo
    /// group). Otherwise no repository, and the reason the task will give when it asks.
    /// </summary>
    /// <param name="askRouter">False for the dry run: where the repo router would be asked, the
    /// answer is "decided at import" (<see cref="RouteDecidedAtImport"/>) — the router is a model
    /// call on the developer's AI CLI per ticket.</param>
    internal async Task<TicketRoute> RouteAsync(
        ProjectTrackerConfig config, IReadOnlyList<RepoSummary> repos, TrackerTicket ticket, TrackerTicketBody body, CancellationToken ct,
        bool askRouter = true)
    {
        var repoIds = repos.Select(r => r.Id).ToHashSet();
        if (MatchRule(config.Epics, ticket, body) is { } rule && rule.RepoId is { } ruleRepo && repoIds.Contains(ruleRepo))
            return new TicketRoute(ruleRepo, rule.Subpath, [], $"rule:{rule.Kind}", null);

        if (repos.Count == 1)
            return new TicketRoute(repos[0].Id, null, [], "single-repo", null);

        // A GitHub issue lives in a repository: the project's repository with the same remote.
        if (MatchRepository(repos, body.Repository) is { } sameRepo)
            return new TicketRoute(sameRepo, null, [], "issue-repo", null);

        if (config.DefaultRepoId is { } defaultRepo && repoIds.Contains(defaultRepo))
            return new TicketRoute(defaultRepo, null, [], "default", null);

        if (repos.Count == 0)
            return new TicketRoute(null, null, [], "none", "This project has no repository yet — add one first.");

        if (!askRouter)
            return new TicketRoute(null, null, [], RouteDecidedAtImport,
                "No rule or default repository matches it: the repo router on your runner picks one when it is imported (or the task asks you).");

        var decision = await repoRouter.RouteAsync(config.OrgId, config.OwnerUserId,
            new RepoRouteTicket(ticket.Key, body.Title, TaskDescription(body), body.Components ?? [], body.Labels, body.AreaPath),
            repos, ct);
        if (decision is null)
            return new TicketRoute(null, null, [], "router-offline",
                "Your runner could not be asked to pick one (offline, or no AI CLI signed in).");

        var picked = decision.RepoIds.Where(repoIds.Contains).Distinct().ToList();
        if (picked.Count >= 2)
            return new TicketRoute(picked[0], null, picked, "router-multi", decision.Reason);
        if (picked.Count == 1 && decision.HighConfidence)
            return new TicketRoute(picked[0], null, [], "router", decision.Reason);
        return new TicketRoute(null, null, [], "router-unsure",
            decision.Reason is { } why ? $"The best guess was not certain: {why}" : null);
    }

    /// <summary>The project's repository whose remote is <paramref name="issueRepository"/> (a GitHub
    /// issue's repository URL): same owner and name, on the same host — or on an ssh host alias
    /// (<c>git@github-work:acme/shop.git</c>), which names no real host. Null when none, or when
    /// several match.</summary>
    internal static Ulid? MatchRepository(IReadOnlyList<RepoSummary> repos, string? issueRepository)
    {
        if (Orkka.SharedKernel.Utilities.RepoUrl.ParseRef(issueRepository, Orkka.SharedKernel.Utilities.ForgeKind.GitHub) is not { } issue)
            return null;
        var matches = repos.Where(r =>
                Orkka.SharedKernel.Utilities.RepoUrl.ParseRef(r.GitUrl, Orkka.SharedKernel.Utilities.ForgeKind.GitHub) is { } repo
                && string.Equals(repo.Owner, issue.Owner, StringComparison.OrdinalIgnoreCase)
                && string.Equals(repo.Name, issue.Name, StringComparison.OrdinalIgnoreCase)
                && (string.Equals(repo.Host, issue.Host, StringComparison.OrdinalIgnoreCase) || !repo.Host.Contains('.')))
            .Select(r => r.Id)
            .Distinct()
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>The first rule the ticket matches: epic rules (its epic, or its direct parent),
    /// then component, label and area-path rules (an area path also matches the paths under it),
    /// each group in <see cref="TrackerEpicMapping.Position"/> order. Rules without a repository
    /// only scope intake and never match here.</summary>
    internal static TrackerEpicMapping? MatchRule(IEnumerable<TrackerEpicMapping> rules, TrackerTicket ticket, TrackerTicketBody body)
    {
        var areaPath = body.AreaPath?.Replace('/', '\\').Trim('\\');
        foreach (var rule in rules.Where(r => r.RepoId is not null)
                     .OrderBy(r => r.Kind == TrackerRuleKind.Epic ? 0 : 1).ThenBy(r => r.Position))
        {
            var value = rule.EpicKey.Trim();
            var hit = rule.Kind switch
            {
                TrackerRuleKind.Epic => Same(ticket.EpicKey, value) || Same(ticket.ParentKey, value),
                TrackerRuleKind.Component => (body.Components ?? []).Any(c => Same(c, value)),
                TrackerRuleKind.Label => body.Labels.Any(l => Same(l, value)),
                TrackerRuleKind.AreaPath => areaPath is not null && AreaPathMatches(areaPath, value),
                _ => false,
            };
            if (hit)
                return rule;
        }
        return null;

        static bool Same(string? a, string b) => a is not null && string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);

        static bool AreaPathMatches(string areaPath, string value)
        {
            var rulePath = value.Replace('/', '\\').Trim('\\');
            return rulePath.Length > 0
                && (string.Equals(areaPath, rulePath, StringComparison.OrdinalIgnoreCase)
                    || areaPath.StartsWith(rulePath + "\\", StringComparison.OrdinalIgnoreCase));
        }
    }

    private async Task AddCommentsAsync(TicketLink link, TrackerTicket ticket, string tracker, CancellationToken ct)
    {
        var watermark = link.LastCommentAt;
        foreach (var comment in ticket.NewComments.DistinctBy(c => c.Id).OrderBy(c => c.CreatedAt))
        {
            if (watermark is { } last && comment.CreatedAt <= last)
                continue;

            await tasksApi.AddTaskMessageAsync(link.TaskId, "tracker",
                Truncate($"**{comment.Author}** commented on {ticket.Key} in {tracker} ({comment.CreatedAt:yyyy-MM-dd HH:mm} UTC):\n\n{comment.Body}",
                    MaxNoteChars)!,
                MessageType.ExternalComment, ct: ct);
            link.LastCommentAt = comment.CreatedAt;
        }
    }

    public async Task<TaskTicketContext?> GetTicketContextAsync(Ulid taskId, CancellationToken ct = default)
    {
        // A Story's link points at its first member too; that member's own ticket is its sub-task.
        var link = await db.TicketLinks.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(l => l.TaskId == taskId && l.Role != TicketRole.Story, ct);
        if (link is null && await tasksApi.GetTrackerRootTaskIdAsync(taskId, ct) is { } rootId)
            link = await db.TicketLinks.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(l => l.TaskId == rootId && l.Role == TicketRole.Standalone, ct);
        if (link is null)
            return null;

        var config = await db.ProjectConfigs.IgnoreQueryFilters().AsNoTracking()
            .Include(c => c.Epics)
            .FirstOrDefaultAsync(c => c.Id == link.ConfigId, ct);
        var connection = config is null
            ? null
            : await db.Connections.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == config.TrackerConnectionId, ct);
        var epicTitle = config?.Epics
            .FirstOrDefault(e => string.Equals(e.EpicKey, link.EpicKey, StringComparison.OrdinalIgnoreCase))?.EpicTitle;

        IReadOnlyList<TrackerAttachmentMeta> attachments;
        try
        {
            attachments = JsonSerializer.Deserialize<TrackerAttachmentMeta[]>(link.AttachmentsJson, Json) ?? [];
        }
        catch (JsonException)
        {
            attachments = [];
        }

        return new TaskTicketContext(
            link.Kind, link.TicketKey, link.TicketUrl, link.EpicKey, epicTitle, link.Subpath,
            connection?.ConnectionKey ?? "", attachments, config?.BranchTemplate,
            !string.IsNullOrEmpty(link.ParentTitle) ? link.ParentKey : null,
            string.IsNullOrEmpty(link.ParentTitle) ? null : link.ParentTitle,
            string.IsNullOrEmpty(link.ParentTitle) ? null : link.ParentDescription);
    }

    // ── Mapping a ticket onto a task ────────────────────────────────────────

    private static string[] TaskTags(string[] labels)
    {
        var tags = labels.Take(10).ToArray();
        if (labels.Length > tags.Length && TrackerBranchName.BranchLabel(labels).Label is { } label && !tags.Contains(label))
            tags[^1] = label;
        return tags;
    }

    internal static string TaskTitle(string key, string title) => $"[{key}] {title.Trim()}";

    internal static string TaskDescription(TrackerTicketBody body)
    {
        var sb = new StringBuilder(body.Description.Trim());
        if (!string.IsNullOrWhiteSpace(body.AcceptanceCriteria))
            sb.Append("\n\n## Acceptance criteria\n\n").Append(body.AcceptanceCriteria.Trim());
        if (!string.IsNullOrWhiteSpace(body.ReproSteps))
            sb.Append("\n\n## Steps to reproduce\n\n").Append(body.ReproSteps.Trim());
        if (body.Attachments.Length > 0)
        {
            sb.Append("\n\n## Attachments\n\n");
            foreach (var a in body.Attachments)
                sb.Append("- ").Append(a.FileName)
                  .Append(a.Cached ? "" : " (not downloaded — open the ticket to see it)").Append('\n');
        }
        return sb.ToString().Trim();
    }

    internal static TaskType MapType(string? type) => type?.ToLowerInvariant() switch
    {
        null => TaskType.Feature,
        var t when t.Contains("bug") || t.Contains("defect") || t.Contains("incident") => TaskType.BugFix,
        var t when t.Contains("improvement") || t.Contains("enhancement") => TaskType.Improvement,
        var t when t.Contains("refactor") || t.Contains("tech debt") || t.Contains("technical debt") => TaskType.Refactor,
        _ => TaskType.Feature,
    };

    /// <summary>Jira's names (Highest … Lowest, Blocker/Critical/Major/Minor/Trivial) and Azure
    /// DevOps' numbers (1–4) onto Orkka's four levels.</summary>
    internal static Priority MapPriority(string? priority) => priority?.Trim().ToLowerInvariant() switch
    {
        "highest" or "blocker" or "critical" or "1" => Priority.Critical,
        "high" or "major" or "2" => Priority.High,
        "low" or "lowest" or "minor" or "trivial" or "4" => Priority.Low,
        _ => Priority.Medium,
    };

    /// <summary><c>jira:acme.atlassian.net:SHOP-12</c> / <c>ado:dev.azure.com/acme:4567</c> /
    /// <c>github:github.com:acme/shop#12</c> —
    /// stable per ticket, so a re-reported ticket never becomes a second task.</summary>
    internal static string ExternalRef(TrackerConnection connection, string key)
    {
        var site = connection.SiteUrl;
        var schemeEnd = site.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0)
            site = site[(schemeEnd + 3)..];
        return $"{connection.Kind}:{site.TrimEnd('/').ToLowerInvariant()}:{key}";
    }

    internal static string TrackerName(string kind) => kind switch
    {
        TrackerKinds.AzureDevOps => "Azure DevOps",
        TrackerKinds.GitHub => "GitHub",
        _ => "Jira",
    };

    private static string? Truncate(string? value, int max)
        => value is null || value.Length <= max ? value : value[..max] + "…";
}

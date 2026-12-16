namespace Orkka.Modules.Trackers.PublicApi;

using Orkka.LocalRunner.Contracts;
using Orkka.Modules.Projects.Contracts;

internal sealed partial class TrackersApi
{
    internal sealed record Decision(string Mode, bool Submit, bool HoldExternal, string Explanation);

    internal static Decision Decide(bool autoSubmit, ProjectSettingsDto? settings, TrackerTicketBody body)
    {
        var rules = settings?.TicketRules ?? [];
        var rule = rules.FirstOrDefault(r =>
        {
            bool Matches(string? value) => !string.IsNullOrWhiteSpace(r.Value)
                && string.Equals(value?.Trim(), r.Value.Trim(), StringComparison.OrdinalIgnoreCase);
            return r.Field switch
            {
                "label" => body.Labels.Any(Matches),
                "component" => body.Components?.Any(Matches) == true,
                "area" => Matches(body.AreaPath),
                "type" => Matches(body.Type),
                "priority" => Matches(body.Priority) || Matches(MapPriority(body.Priority).ToString()),
                _ => false
            };
        });
        var mode = !autoSubmit ? "import" : rules.Length == 0 ? "project"
            : rule?.Mode is "plan" or "work" ? rule.Mode : "import";
        var scheduled = settings?.ScheduledIntake == true;
        var reason = !autoSubmit ? "Auto-start off" : rule != null ? $"{rule.Field} = {rule.Value}"
            : rules.Length > 0 ? "No rule matched" : "Project defaults";
        var stop = mode switch
        {
            "import" => "Import only · manual start",
            "plan" => "Approve plan and review before publication",
            "work" => "Work to PR · agent review",
            _ => settings?.AutoApprovePlan != true ? "Wait for plan approval"
                : settings.AutoApproveCodeReview ? "Work to PR" : "Wait for human review"
        };
        var checks = mode == "import" ? "" :
            (scheduled ? " · Autopilot window" : " · on pickup") +
            (settings?.QaEnabled == true ? " · QA" : "") +
            (settings?.ManualVerificationEnabled == true ? " · verify manually" : "");
        return new(mode, mode != "import" && !scheduled, settings?.HoldExternalBlockers == true,
            $"{reason} · {stop}{checks}");
    }
}

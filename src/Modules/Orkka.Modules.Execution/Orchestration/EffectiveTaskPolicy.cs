namespace Orkka.Modules.Execution.Orchestration;

using Orkka.Modules.Projects.Contracts;
using Orkka.Modules.Tasks.Contracts;

/// <summary>
/// Which human gates apply to one task's run.
///
/// Ticket restrictions and required project checks apply to scheduled and direct work.
/// </summary>
public readonly record struct EffectiveTaskPolicy(
    bool IsAutopilot,
    /// <summary>Approve the dev agent's plan and go straight to Developing, instead of parking
    /// in PlanReady. Note this is NOT <c>SkipPlanning</c>: the plan is still written, and the
    /// dev agent still works from it. Skipping planning outright produces worse code on
    /// anything non-trivial, and autopilot is exactly when nobody is watching for that.</summary>
    bool AutoApprovePlan,
    /// <summary>Run required QA, including during scheduled work.</summary>
    bool RunQaLane,
    /// <summary>Wait for manual verification when configured.</summary>
    bool ParkForManualVerification,
    /// <summary>Complete and merge on the reviewer agent's approval, with no human confirming.
    ///
    /// The reviewer still RUNS. This is <c>AutoApproveCodeReview</c> semantics, never
    /// <c>SkipCodeReview</c>: one cheap agent pass is the only thing between a bad diff and the
    /// default branch at 3am, and a rejection still parks the task.</summary>
    bool AutoApproveCodeReview,
    /// <summary>The PM resolves ambiguity from the brief and the project's documents and
    /// proceeds on a stated assumption, rather than parking the task with a question. Parking
    /// remains the fallback for a task genuinely missing information — one nobody can act on
    /// should not be built either.</summary>
    bool PmResolvesOwnQuestions,
    /// <summary>When an agent still asks despite <see cref="PmResolvesOwnQuestions"/>, answer
    /// with the agent's own recommended options instead of parking — with the guardrails in
    /// TaskOrchestrator.TryAutoAnswerQuestionsAsync (every question must carry a
    /// recommendation, sensitive topics park, and a per-task cap stops loops).</summary>
    bool AutoAnswerQuestions,
    /// <summary>Permit answers without recommendations for routine questions. Sensitive topics still park.</summary>
    bool AnswerEveryQuestion)
{
    /// <summary>Every gate as the project configured it.</summary>
    public static EffectiveTaskPolicy FromSettings(TaskSnapshot task, ProjectSettingsDto? settings)
        => new(
            IsAutopilot: false,
            AutoApprovePlan: settings?.AutoApprovePlan == true,
            RunQaLane: settings?.QaEnabled == true,
            ParkForManualVerification: settings?.ManualVerificationEnabled == true,
            AutoApproveCodeReview: settings?.AutoApproveCodeReview == true,
            PmResolvesOwnQuestions: false,
            AutoAnswerQuestions: false,
            AnswerEveryQuestion: false);

    /// <summary>Automation defaults before applying project checks and ticket restrictions.</summary>
    public static EffectiveTaskPolicy Autopilot(bool answerEveryQuestion)
        => new(
            IsAutopilot: true,
            AutoApprovePlan: true,
            RunQaLane: false,
            ParkForManualVerification: false,
            AutoApproveCodeReview: true,
            PmResolvesOwnQuestions: true,
            AutoAnswerQuestions: true,
            AnswerEveryQuestion: answerEveryQuestion);

    /// <summary>
    /// The policy for this run. The task's own <c>Skip*</c> flags are deliberately NOT folded in
    /// here — they are opt-outs a human set on that specific task, they already read correctly
    /// at each call site, and autopilot has no business overriding them in either direction.
    /// </summary>
    public static EffectiveTaskPolicy For(TaskSnapshot task, ProjectSettingsDto? settings)
    {
        var defaults = FromSettings(task, settings);
        if (task.TrialPlan || task.LocalOnly || task.WorkMode is "plan" or "import")
            return defaults with { AutoApprovePlan = false, AutoApproveCodeReview = false };
        if (task.WorkMode == "project") return defaults;
        if (task.AutopilotSessionId == null && task.WorkMode != "work") return defaults;
        return Autopilot(task.AutopilotAnswersEveryQuestion) with
        {
            RunQaLane = defaults.RunQaLane,
            ParkForManualVerification = defaults.ParkForManualVerification,
        };
    }
}

namespace Orkka.Modules.Execution.Agents;

/// <summary>
/// The command-line form of a run's reasoning level, per vendor CLI. Resolved against the model
/// that actually runs (a task override or a provider fallback can differ from the agent's own),
/// so a level that model lacks is dropped instead of failing the run. Claude takes its level
/// through the SDK options and Gemini through a settings file (<see cref="GeminiEffortSettings"/>).
/// </summary>
internal static class ReasoningEffortArgs
{
    public static string[] For(AiProvider provider, string model, string? effort) =>
        ReasoningEfforts.Resolve(model, effort) is not { } level
            ? []
            : provider switch
            {
                AiProvider.OpenAI or AiProvider.Ollama => ["-c", $"model_reasoning_effort={level}"],
                AiProvider.GitHubCopilot => ["--reasoning-effort", level],
                AiProvider.XAI => ["--effort", level],
                AiProvider.OpenCode => ["--variant", level],
                _ => [],
            };
}

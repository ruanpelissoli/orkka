namespace Orkka.Modules.Execution.Agents;

using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

/// <summary>
/// A run's reasoning level for the gemini CLI, which has no flag for it: a
/// <c>.gemini/settings.json</c> in the run's folder, hidden from git and removed when the run ends.
/// (The CLI ignores a GEMINI_CLI_SYSTEM_SETTINGS_PATH file outside an administrator-owned folder —
/// verified on 0.74 — so a temp file cannot carry it.) A repository's own settings file is never
/// touched; such a run keeps Gemini's default level and says so in the log.
/// </summary>
internal static class GeminiEffortSettings
{
    internal const string RelativePath = ".gemini/settings.json";
    internal const string Marker = "// Written by Orkka for this agent run. Not part of the repository.";

    public static void Apply(string directory, string cliModel, string? level, ILogger logger)
    {
        // Also clears a file a crashed run left behind.
        Remove(directory);
        if (level is null)
            return;

        var path = PathIn(directory);
        try
        {
            if (File.Exists(path))
            {
                logger.LogWarning(
                    "[Agent:gemini] The repository has its own {Path} — running on Gemini's default reasoning level instead of {Level}",
                    RelativePath, level);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            CodexExecPolicy.ExcludeFromGit(directory, RelativePath);
            File.WriteAllText(path, Render(cliModel, level), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("[Agent:gemini] Could not set the reasoning level: {Message}", ex.Message);
        }
    }

    /// <summary>Deletes the file only when it carries our marker.</summary>
    public static void Remove(string directory)
    {
        var path = PathIn(directory);
        try
        {
            if (File.Exists(path) && File.ReadLines(path).FirstOrDefault() == Marker)
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Excluded from git and replaced by the next run.
        }
    }

    internal static string Render(string cliModel, string level) =>
        Marker + "\n" + JsonSerializer.Serialize(new
        {
            modelConfigs = new
            {
                customOverrides = new[]
                {
                    new
                    {
                        match = new { model = cliModel },
                        modelConfig = new
                        {
                            generateContentConfig = new
                            {
                                thinkingConfig = new { thinkingLevel = level.ToUpperInvariant() },
                            },
                        },
                    },
                },
            },
        }) + "\n";

    private static string PathIn(string directory) => Path.Combine(directory, ".gemini", "settings.json");
}

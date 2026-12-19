namespace Orkka.Modules.Agents.Contracts;

using System.Text.RegularExpressions;

/// <summary>
/// Which reasoning levels a model offers through the CLI that runs it, lowest first. The one
/// source for the Team page's picker, the validation on save, and the runner: a level a CLI does
/// not know for a model can fail the whole run, so an unfamiliar model offers none and runs on the
/// CLI's own setting.
///
/// Sources (2026-12-18): Codex's own model list (codex 0.177 models_cache.json), models.dev for
/// the rest, and each CLI's --help. Rules follow model families rather than exact ids so custom
/// models and newer versions resolve too.
/// </summary>
public static partial class ReasoningEfforts
{
    /// <summary>Column and request limit; every known level is far shorter.</summary>
    public const int MaxLength = 20;

    private static readonly string[] None = [];
    private static readonly string[] ToHigh = ["low", "medium", "high"];
    private static readonly string[] MinimalToHigh = ["minimal", "low", "medium", "high"];
    private static readonly string[] ToXhigh = ["low", "medium", "high", "xhigh"];
    private static readonly string[] ToMax = ["low", "medium", "high", "xhigh", "max"];
    private static readonly string[] ToMaxWithoutXhigh = ["low", "medium", "high", "max"];

    /// <summary>The levels of a catalog model id; empty when it has none or is not known.</summary>
    public static IReadOnlyList<string> For(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return None;

        var provider = ModelProviders.FromModelId(modelId);
        if (provider == AiProvider.PixelLab)
            return None;

        var id = ModelProviders.CliId(provider, modelId.Trim()).ToLowerInvariant();
        return provider switch
        {
            AiProvider.Anthropic => Claude(id),
            AiProvider.OpenAI => Codex(id),
            AiProvider.Google => Gemini(id),
            AiProvider.XAI => Grok(id),
            AiProvider.GitHubCopilot => Copilot(id),
            AiProvider.Ollama => id.StartsWith("gpt-oss", StringComparison.Ordinal) ? ToHigh : None,
            AiProvider.OpenCode => OpenCode(id),
            _ => None,
        };
    }

    /// <summary>The level to run <paramref name="modelId"/> on: the requested one when the model
    /// offers it, else null (the CLI's own setting). Only ever returns a value from the table, so
    /// it is safe as a command-line argument.</summary>
    public static string? Resolve(string? modelId, string? effort) =>
        string.IsNullOrWhiteSpace(effort)
            ? null
            : For(modelId).FirstOrDefault(e => e.Equals(effort.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string[] Claude(string id)
    {
        // Claude Code's aliases for the newest model of a family; the CLI lowers a level the
        // resolved model lacks by itself.
        if (id.Split('[')[0] is "opus" or "sonnet" or "haiku" or "fable")
            return ToMax;

        var m = ClaudeId().Match(id.Replace('.', '-'));
        if (!m.Success)
            return None;

        var version = Version(m);
        return (m.Groups["family"].Value, version) switch
        {
            (_, >= 500) => ToMax,
            ("opus", >= 407) => ToMax,
            ("opus" or "sonnet", 406) => ToMaxWithoutXhigh,
            ("opus", 405) => ToHigh,
            _ => None, // Haiku 4.5 and older models only take a thinking budget
        };
    }

    private static string[] OpenAi(string id)
    {
        var m = GptId().Match(id);
        return !m.Success ? None : Version(m) switch
        {
            >= 506 => ToMax,
            >= 503 => ToXhigh,
            _ => None,
        };
    }

    /// <summary>Codex adds "ultra" (maximum reasoning plus automatic task delegation) on its
    /// larger models. Its "persistent" level is left out on purpose: it keeps a session working
    /// indefinitely, and an Orkka run has to finish.</summary>
    private static string[] Codex(string id)
    {
        var levels = OpenAi(id);
        return levels == ToMax && CodexUltra().IsMatch(id) ? [.. levels, "ultra"] : levels;
    }

    /// <summary>Copilot and OpenCode also offer the API's "none" on the GPT models that have it;
    /// Codex does not.</summary>
    private static string[] OpenAiWithNone(string id)
    {
        var levels = OpenAi(id);
        return levels.Length > 0 && GptWithNone().IsMatch(id) ? ["none", .. levels] : levels;
    }

    private static string[] Gemini(string id)
    {
        var m = GeminiId().Match(id);
        if (!m.Success || Version(m) < 300)
            return None;
        return m.Groups["family"].Value == "flash" && Version(m) <= 306 ? MinimalToHigh : ToHigh;
    }

    private static string[] Grok(string id) => GrokId().IsMatch(id) ? ToXhigh : None;

    private static string[] Copilot(string id) =>
        id.StartsWith("claude", StringComparison.Ordinal) ? Claude(id)
        : id.StartsWith("gpt", StringComparison.Ordinal) ? OpenAiWithNone(id)
        // Copilot lists no levels for the Gemini 3 models.
        : id.StartsWith("gemini-4", StringComparison.Ordinal) ? ToHigh
        : id == "grok-4.5" ? ToHigh
        : Grok(id);

    /// <summary>OpenCode ids are vendor/model; its variants come from the same models.dev data.</summary>
    private static string[] OpenCode(string id)
    {
        var slash = id.IndexOf('/');
        if (slash <= 0)
            return None;

        var model = id[(slash + 1)..];
        return id[..slash] switch
        {
            "anthropic" => Claude(model),
            "openai" => OpenAiWithNone(model),
            "google" => Gemini(model),
            "xai" => Grok(model),
            "github-copilot" => Copilot(model),
            _ => None,
        };
    }

    /// <summary>major * 100 + minor, so 4.6 → 406 and 5 → 500.</summary>
    private static int Version(Match m) =>
        int.Parse(m.Groups["major"].Value) * 100
        + (m.Groups["minor"].Success ? int.Parse(m.Groups["minor"].Value) : 0);

    // The minor part is at most two digits, so a date suffix (claude-opus-4-20250514) is not one.
    [GeneratedRegex(@"claude-(?<family>haiku|sonnet|opus|fable)-(?<major>\d{1,2})(?:-(?<minor>\d{1,2}))?(?!\d)")]
    private static partial Regex ClaudeId();

    [GeneratedRegex(@"^gpt-(?<major>\d{1,2})(?:\.(?<minor>\d{1,2}))?(?![\d.])")]
    private static partial Regex GptId();

    [GeneratedRegex("-(sol|terra|astra)$")]
    private static partial Regex CodexUltra();

    [GeneratedRegex(@"^gpt-(5\.[456](?!\d)|6-(luna|sol)|6\.1-terra)")]
    private static partial Regex GptWithNone();

    [GeneratedRegex(@"^gemini-(?<major>\d{1,2})(?:\.(?<minor>\d{1,2}))?-(?<family>pro|flash)(?!.*(image|tts|live))")]
    private static partial Regex GeminiId();

    // 4.3 and later. "4.20" is an older release, hence the single digit.
    [GeneratedRegex(@"^grok-(4\.[3-9]|[5-9](\.\d)?)(?!\d)")]
    private static partial Regex GrokId();
}

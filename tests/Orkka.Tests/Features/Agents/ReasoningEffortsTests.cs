namespace Orkka.Tests.Features.Agents;

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Orkka.Modules.Agents.Contracts;
using Orkka.Modules.Agents.Domain;
using Orkka.Modules.Execution.Agents;

/// <summary>Which reasoning levels each model offers, and how each CLI is told about one.</summary>
public sealed class ReasoningEffortsTests
{
    [Theory]
    // Claude Code
    [InlineData("claude-opus-5-5", "low,medium,high,xhigh,max")]
    [InlineData("claude-sonnet-5", "low,medium,high,xhigh,max")]
    [InlineData("claude-fable-5", "low,medium,high,xhigh,max")]
    [InlineData("claude-opus-4-8", "low,medium,high,xhigh,max")]
    [InlineData("claude-opus-4-6", "low,medium,high,max")]
    [InlineData("claude-sonnet-4-6", "low,medium,high,max")]
    [InlineData("claude-opus-4-5-20251101", "low,medium,high")]
    [InlineData("claude-opus-4-20250514", "")]
    [InlineData("claude-haiku-4-5", "")]
    [InlineData("claude/opus[1m]", "low,medium,high,xhigh,max")]
    [InlineData("claude/us.anthropic.claude-opus-5-5-v1:0", "low,medium,high,xhigh,max")]
    // Codex
    [InlineData("gpt-5.6-sol", "low,medium,high,xhigh,max,ultra")]
    [InlineData("gpt-5.6-luna", "low,medium,high,xhigh,max")]
    [InlineData("gpt-6.3-astra", "low,medium,high,xhigh,max,ultra")]
    [InlineData("gpt-5.5", "low,medium,high,xhigh")]
    [InlineData("gpt-4o", "")]
    // Gemini
    [InlineData("gemini-3.1-pro-preview", "low,medium,high")]
    [InlineData("gemini-3.6-flash", "minimal,low,medium,high")]
    [InlineData("gemini-3.8-flash", "low,medium,high")]
    [InlineData("gemini-2.5-pro", "")]
    // Grok
    [InlineData("grok-4.6", "low,medium,high,xhigh")]
    [InlineData("grok-4.20-0309-reasoning", "")]
    // Copilot
    [InlineData("copilot/auto", "")]
    [InlineData("copilot/claude-opus-4.8", "low,medium,high,xhigh,max")]
    [InlineData("copilot/claude-sonnet-4.6", "low,medium,high,max")]
    [InlineData("copilot/claude-haiku-4.5", "")]
    [InlineData("copilot/gpt-5.6-sol", "none,low,medium,high,xhigh,max")]
    [InlineData("copilot/gpt-5.3-codex", "low,medium,high,xhigh")]
    [InlineData("copilot/gpt-5-mini", "")]
    // Ollama and OpenCode
    [InlineData("ollama/gpt-oss:20b", "low,medium,high")]
    [InlineData("ollama/qwen3-coder", "")]
    [InlineData("opencode/anthropic/claude-sonnet-4-6", "low,medium,high,max")]
    [InlineData("opencode/openai/gpt-5.6-sol", "none,low,medium,high,xhigh,max")]
    [InlineData("opencode/somewhere/claude-opus-5-5", "")]
    // Nothing known
    [InlineData("my-private-model", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Each_model_offers_its_own_levels(string? model, string expected)
        => string.Join(",", ReasoningEfforts.For(model)).Should().Be(expected);

    [Fact]
    public void Every_level_fits_the_column()
        => ModelCatalog.Models.SelectMany(m => ReasoningEfforts.For(m.Id))
            .Should().OnlyContain(e => e.Length <= ReasoningEfforts.MaxLength);

    [Theory]
    [InlineData("claude-opus-5-5", "high", "high")]
    [InlineData("claude-opus-5-5", " HIGH ", "high")]
    [InlineData("claude-sonnet-4-6", "xhigh", null)]
    [InlineData("claude-opus-5-5", "high --dangerously-skip-permissions", null)]
    [InlineData("claude-opus-5-5", "", null)]
    [InlineData("claude-opus-5-5", null, null)]
    public void Only_a_level_the_model_offers_resolves(string model, string? effort, string? expected)
        => ReasoningEfforts.Resolve(model, effort).Should().Be(expected);

    [Fact]
    public void Changing_model_keeps_the_level_only_when_the_new_model_has_it()
    {
        var agent = new ProjectAgent { Name = "Nova", Model = "claude-opus-5-5", ReasoningEffort = "xhigh" };

        agent.UseModel("gpt-5.6-sol");
        agent.ReasoningEffort.Should().Be("xhigh");

        agent.UseModel("claude-sonnet-4-6");
        agent.ReasoningEffort.Should().BeNull();
    }

    [Theory]
    [InlineData(AiProvider.OpenAI, "gpt-5.6-sol", "ultra", "-c model_reasoning_effort=ultra")]
    [InlineData(AiProvider.Ollama, "ollama/gpt-oss:20b", "low", "-c model_reasoning_effort=low")]
    [InlineData(AiProvider.GitHubCopilot, "copilot/gpt-5.6-sol", "max", "--reasoning-effort max")]
    [InlineData(AiProvider.XAI, "grok-4.6", "xhigh", "--effort xhigh")]
    [InlineData(AiProvider.OpenCode, "opencode/anthropic/claude-opus-5-5", "high", "--variant high")]
    [InlineData(AiProvider.GitHubCopilot, "copilot/auto", "high", "")]
    [InlineData(AiProvider.OpenAI, "gpt-5.6-sol", null, "")]
    public void Each_cli_gets_its_own_flag(AiProvider provider, string model, string? effort, string expected)
        => string.Join(" ", ReasoningEffortArgs.For(provider, model, effort)).Should().Be(expected);

    [Fact]
    public void Gemini_gets_a_settings_file_hidden_from_git_and_removed_afterwards()
        => InTempDir(dir =>
        {
            Directory.CreateDirectory(Path.Combine(dir, ".git"));
            var file = Path.Combine(dir, ".gemini", "settings.json");

            GeminiEffortSettings.Apply(dir, "gemini-3.6-flash", "low", NullLogger.Instance);

            File.ReadAllText(file).Should().StartWith(GeminiEffortSettings.Marker)
                .And.Contain("\"model\":\"gemini-3.6-flash\"").And.Contain("\"thinkingLevel\":\"LOW\"");
            File.ReadAllText(Path.Combine(dir, ".git", "info", "exclude")).Should().Contain("/.gemini/settings.json");

            // A later run on the default level must not inherit it.
            GeminiEffortSettings.Apply(dir, "gemini-3.6-flash", null, NullLogger.Instance);
            File.Exists(file).Should().BeFalse();
        });

    [Fact]
    public void Gemini_never_touches_the_repositorys_own_settings()
        => InTempDir(dir =>
        {
            var file = Path.Combine(dir, ".gemini", "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "{}");

            GeminiEffortSettings.Apply(dir, "gemini-3.6-flash", "low", NullLogger.Instance);
            GeminiEffortSettings.Remove(dir);

            File.ReadAllText(file).Should().Be("{}");
        });

    private static void InTempDir(Action<string> body)
    {
        var dir = Directory.CreateTempSubdirectory("orkka-effort-").FullName;
        try { body(dir); }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

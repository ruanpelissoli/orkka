namespace Orkka.LocalRunner.Commands;

using System.Security.Cryptography;
using System.Text;
using Orkka.LocalRunner.Contracts;

/// <summary>
/// Decides whether a shell command the host asks this machine to run — a repository's setup,
/// check or build command, or a run target's start/install/stop command — may run.
///
/// Only an explicit approval on this machine authorizes an exact command for its repository.
/// Missing approvals are recorded as pending for the developer to review.
/// </summary>
public sealed class CommandTrust(
    CommandApprovalStore store, Orkka.Git.GitProcess git, ILogger<CommandTrust> logger)
{
    /// <summary>The verdict, and when refused, what the developer is told.</summary>
    /// <param name="Source">Approved locally, or null for an empty or refused command.</param>
    public sealed record Verdict(bool Allowed, CommandApproval? Pending, string? Source = null)
    {
        public static readonly Verdict Allow = new(true, null);
    }

    public const string Approved = "approved";

    public async Task<Verdict> CheckAsync(
        string repoDir, string command, CommandKind kind, string workspace, CancellationToken ct = default)
    {
        var normalized = Normalize(command);
        if (normalized.Length == 0)
            return Verdict.Allow;

        if (Orkka.SharedKernel.Utilities.ContainerPolicy.Disabled && Orkka.SharedKernel.Utilities.ContainerPolicy.UsesContainer(normalized))
            return new Verdict(false, new CommandApproval("containers-disabled", repoDir, normalized, kind,
                Environment.MachineName));
        var repoKey = await RepoKeyAsync(repoDir, ct);
        if (store.IsApproved(repoKey, normalized))
            return new Verdict(true, null, Approved);

        var pending = store.RecordPending(repoKey, normalized, kind, workspace);
        logger.LogWarning(
            "Refused an unapproved {Kind} command for {Repo} — approve with `./orkka commands approve {Id}`: {Command}",
            kind, repoKey, pending.Id, normalized);
        return new Verdict(false, pending);
    }

    /// <summary>Normalize line endings and surrounding whitespace before matching approvals.</summary>
    public static string Normalize(string command) =>
        command.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    /// <summary>
    /// What identifies a repository across its clones on this machine: the origin URL with any
    /// credentials stripped (every task clone of one remote shares approvals), or the folder
    /// path when there is no remote.
    /// </summary>
    internal async Task<string> RepoKeyAsync(string repoDir, CancellationToken ct)
    {
        var origin = await GitAsync(repoDir, "config --get remote.origin.url", ct);
        if (!string.IsNullOrWhiteSpace(origin))
            return Orkka.Git.GitUrlRedactor.Redact(origin.Trim());
        return Path.GetFullPath(repoDir).TrimEnd('/', '\\');
    }

    private async Task<string?> GitAsync(string repoDir, string arguments, CancellationToken ct)
    {
        try
        {
            var result = await git.RunAsync(new Orkka.Git.GitCommand(
                repoDir, Orkka.Git.GitArgumentLine.Split(arguments),
                Timeout: TimeSpan.FromSeconds(20)), ct);
            return result.Succeeded ? result.Stdout : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The short id a pending command is approved by: stable for one (repo, command).</summary>
    public static string IdFor(string repoKey, string command)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(repoKey + "\n" + Normalize(command)));
        return Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
    }
}

namespace Orkka.LocalRunner;

using Orkka.Git;
using Orkka.LocalRunner.Contracts;

public sealed partial class RunnerOperations
{
    // A plain folder is a working tree only for the duration of explicit snapshot/landing
    // commands. Its index, refs and objects all live beside the mirror in the runner cache.
    // Task clones push to this private repository, never to the folder or a forge.
    private static string PlainHistory(string bare) => Path.Combine(Path.GetDirectoryName(bare)!, "plain.git");

    internal static bool IsPlainFolder(string path) =>
        Path.IsPathFullyQualified(path) && Directory.Exists(path)
        && !Directory.Exists(Path.Combine(path, ".git")) && !File.Exists(Path.Combine(path, ".git"))
        && !(File.Exists(Path.Combine(path, "HEAD")) && Directory.Exists(Path.Combine(path, "objects")));

    private async Task<string?> PlainFolderRefusalAsync(string source)
    {
        if (RejectUnsafeInitPath(source) is { } refusal)
            return refusal;
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            return "Choose the original folder instead of a link.";
        var cache = MergeGateKey(_basePath) + Path.DirectorySeparatorChar;
        var folder = MergeGateKey(source) + Path.DirectorySeparatorChar;
        if (cache.StartsWith(folder, StringComparison.Ordinal) || folder.StartsWith(cache, StringComparison.Ordinal))
            return "Choose an app folder outside Orkka's cache.";
        // Don't bypass the existing protection for subfolders of a tracked checkout.
        for (var parent = Directory.GetParent(source); parent is not null; parent = parent.Parent)
        {
            var metadata = Path.Combine(parent.FullName, ".git");
            if (!File.Exists(metadata) && !Directory.Exists(metadata))
                continue;
            var tracked = await Git.RunAsync(new GitCommand(source, "ls-files", "--", "."), CancellationToken.None);
            if (!tracked.Succeeded || tracked.Output.Length > 0)
                return $"This folder is part of the Git repository at {parent.FullName}. Link that repository instead.";
            break;
        }
        return TooLargeToImport(source);
    }

    private static async Task<string?> PlainSourceAsync(string history)
    {
        var marker = Path.Combine(history, "source-path");
        if (!File.Exists(marker))
            return null;
        var path = await File.ReadAllTextAsync(marker);
        return IsPlainFolder(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ? path : null;
    }

    private async Task<RunnerOpResult> EnsurePlainFolderAsync(EnsureBareCloneRequest request)
    {
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.CloneUrlOrPath));
        var orgId = Ulid.Parse(request.OrgId);
        var repoId = Ulid.Parse(request.RepoId);
        var bare = git.GetBareRepoPath(orgId, repoId);
        var history = PlainHistory(bare);
        var gate = MergeGates.GetOrAdd(MergeGateKey(source), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (await PlainFolderRefusalAsync(source) is { } refusal)
                return RunnerOpResult.Fail(refusal);
            if (Directory.Exists(bare) && !Directory.Exists(history))
                return RunnerOpResult.Fail("The linked Git checkout has lost its Git metadata. Restore it before continuing.");

            var marker = Path.Combine(history, "source-path");
            if (File.Exists(marker) && !SamePath(await File.ReadAllTextAsync(marker), source))
                return RunnerOpResult.Fail("The linked folder has moved. Check the project folder and rescan.");
            if (!File.Exists(marker))
            {
                Directory.CreateDirectory(history);
                var init = await Git.RunAsync(new GitCommand(history, "init", "--bare", "-b", "main"), CancellationToken.None);
                if (!init.Succeeded)
                    return RunnerOpResult.Fail(init.Describe());
                await File.WriteAllTextAsync(marker, source);
            }

            var snapshot = await SnapshotPlainFolderAsync(history, source);
            if (!snapshot.Success)
                return snapshot;

            // Supplying the source as the checkout keeps worktrees in the cache even for
            // individually linked folders and when a later caller omits LocalCheckoutPath.
            var result = await git.EnsureBareCloneAsync(orgId, repoId, history, source);
            return result.IsSuccess ? RunnerOpResult.Ok(result.Value) : RunnerOpResult.Fail(result.Error!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RunnerOpResult.Fail($"Could not read the local folder: {ex.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private static Task<GitCommandResult> InPlainFolderAsync(
        string history, string source, string[] args, bool probe = false) =>
        Git.RunAsync(new GitCommand(source,
            [$"--git-dir={history}", $"--work-tree={source}", "-c", "core.autocrlf=false", .. args],
            Identity: new GitIdentity("Orkka", "orkka@localhost"), Probe: probe), CancellationToken.None);

    private static async Task<RunnerOpResult> SnapshotPlainFolderAsync(string history, string source)
    {
        // Respect the folder's own ignores. Explicit exclusions also apply when a nested
        // .gitignore opts a secret back in. No ignore rules are written to the user's disk.
        var ignored = AlwaysIgnored.Concat([".env.*", ".orkka/", "*-worktrees/"])
            .Concat(HasBuildSystem(source) ? BuildOutputFolders.Select(name => name + "/") : [])
            .Select(name => $":(exclude,glob,icase)**/{name}" + (name.EndsWith('/') ? "**" : ""));
        var add = await InPlainFolderAsync(history, source, ["add", "-A", "--", ".", .. ignored]);
        if (!add.Succeeded)
            return RunnerOpResult.Fail(add.Describe());

        var head = await InPlainFolderAsync(history, source, ["rev-parse", "--verify", "--quiet", "HEAD"], probe: true);
        if (head.Succeeded)
        {
            var diff = await InPlainFolderAsync(history, source, ["diff", "--cached", "--quiet", "HEAD"], probe: true);
            if (diff.Succeeded)
                return RunnerOpResult.Ok();
            if (diff.ExitCode != 1)
                return RunnerOpResult.Fail(diff.Describe());
        }
        var commit = await InPlainFolderAsync(history, source,
            ["commit", "--no-gpg-sign", "--allow-empty", "-m", "Snapshot local folder"]);
        return commit.Succeeded ? RunnerOpResult.Ok() : RunnerOpResult.Fail(commit.Describe());
    }

    private static async Task<RunnerOpResult> LandPlainFolderAsync(string history, string source, string scratch)
    {
        // Fetch the squash commit without advancing main. A fast-forward checks the index
        // against the actual files, refusing overlapping edits and untracked/ignored files.
        // Never reset, clean, or copy the entire task directory over a developer's folder.
        var fetch = await Git.RunAsync(new GitCommand(history, "fetch", "--no-tags", scratch, "refs/heads/main"),
            CancellationToken.None);
        if (!fetch.Succeeded)
            return RunnerOpResult.Fail(fetch.Describe());
        var merge = await InPlainFolderAsync(history, source,
            ["merge", "--ff-only", "--no-autostash", "--no-overwrite-ignore", "FETCH_HEAD"]);
        return merge.Succeeded ? RunnerOpResult.Ok()
            : RunnerOpResult.Fail($"Could not apply the task to the local folder. Check for edits and retry. {merge.Describe()}");
    }
}

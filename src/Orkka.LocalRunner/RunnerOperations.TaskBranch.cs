namespace Orkka.LocalRunner;

using Orkka.Git;
using Orkka.LocalRunner.Contracts;
using Orkka.Modules.SourceControl.Contracts;

public sealed partial class RunnerOperations
{
    public Task<RunnerOpResult> SwitchTaskBranchAsync(SwitchTaskBranchRequest req)
        => SwitchBranchAsync(git.GetWorktreePath(Ulid.Parse(req.OrgId), Ulid.Parse(req.RepoId), Ulid.Parse(req.TaskId)),
            req.PreviousBranch, req.Branch);

    // The old branch remains a local backup. Never reset a ref, move any files to a
    // different commit, push, or infer that an unavailable remote has no such branch.
    internal static async Task<RunnerOpResult> SwitchBranchAsync(string path, string previous, string branch)
    {
        if (!IsSafeBranchName(previous) || !GitArgs.IsTaskBranch(branch)
            || previous.Equals(branch, StringComparison.OrdinalIgnoreCase))
            return RunnerOpResult.Fail("Choose a different feature/, hotfix/ or breaking/ branch.");
        var gate = MergeGates.GetOrAdd(MergeGateKey(path), _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0))
            return RunnerOpResult.Fail("This checkout is busy. Try again when the current operation finishes.");
        try
        {
            return await SwitchBranchCoreAsync(path, previous, branch);
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<RunnerOpResult> SwitchBranchCoreAsync(string path, string previous, string branch)
    {
        var dotGit = Path.Combine(path, ".git");
        if (!Directory.Exists(dotGit) && !File.Exists(dotGit))
            return RunnerOpResult.Fail("The original checkout is missing. Use the machine that worked on this task.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        Task<GitCommandResult> Run(params string[] args) => Git.RunAsync(new GitCommand(path, args), timeout.Token);
        var oldRef = $"refs/heads/{previous}";
        var newRef = $"refs/heads/{branch}";
        var remote = await Run("ls-remote", "--heads", "origin", oldRef, newRef);
        if (!remote.Succeeded)
            return RunnerOpResult.Fail("Could not check the remote branches. Check access to origin and try again.");
        if (!string.IsNullOrWhiteSpace(remote.Stdout))
            return RunnerOpResult.Fail("One of these branches already exists on origin. Only unpublished branches can be changed.");

        var current = await Run("symbolic-ref", "--quiet", "HEAD");
        var old = await Run("rev-parse", "--verify", oldRef);
        var head = await Run("rev-parse", "--verify", "HEAD");
        if (!current.Succeeded || !old.Succeeded || !head.Succeeded || old.Output != head.Output
            || (current.Output != oldRef && current.Output != newRef))
            return RunnerOpResult.Fail("The checkout is not on the saved task commit. Check its branches before continuing.");

        var status = await Run("status", "--porcelain");
        if (!status.Succeeded || !string.IsNullOrWhiteSpace(status.Stdout))
            return RunnerOpResult.Fail("The checkout has uncommitted changes or could not be read. Check it before switching.");

        // An agent may have created this branch already. It is also safe to repeat a
        // successful switch whose reply never reached the host.
        if (current.Output == newRef) return RunnerOpResult.Ok();
        var target = await Git.RunAsync(new GitCommand(path, "rev-parse", "--verify", "--quiet", newRef)
            { Probe = true }, timeout.Token);
        if (target.Succeeded && target.Output != head.Output)
            return RunnerOpResult.Fail("That local branch points to a different commit. Choose another name.");
        if (!target.Succeeded && target.ExitCode != 1)
            return RunnerOpResult.Fail("Could not inspect the destination branch.");

        var switched = target.Succeeded
            ? await Run("switch", "--no-guess", branch)
            : await Run("switch", "--no-track", "-c", branch, head.Output);
        if (!switched.Succeeded) return RunnerOpResult.Fail(switched.Describe());
        var after = await Run("rev-parse", "--verify", "HEAD");
        var active = await Run("symbolic-ref", "--quiet", "HEAD");
        return after.Succeeded && active.Succeeded && active.Output == newRef && after.Output == head.Output
            ? RunnerOpResult.Ok()
            : RunnerOpResult.Fail("The checkout changed during the switch. Check its branch and commit before continuing.");
    }
}

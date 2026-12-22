namespace Orkka.Modules.Tasks.Contracts;

using Orkka.SharedKernel.Utilities;

/// <summary>Switch only the paused task's existing checkout, retaining its current commit.</summary>
public interface ITaskBranchSwitcher
{
    Task<Result> SwitchAsync(Ulid orgId, Ulid repoId, Ulid taskId, string owner,
        string previousBranch, string branch, CancellationToken ct);
}

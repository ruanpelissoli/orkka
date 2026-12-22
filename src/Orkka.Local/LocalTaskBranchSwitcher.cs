namespace Orkka.Local;

using Orkka.LocalRunner.Contracts;
using Orkka.Modules.Tasks.Contracts;
using Orkka.Runners.Server;
using Orkka.SharedKernel.Utilities;

internal sealed class LocalTaskBranchSwitcher(IRunnerLinkProvider links) : ITaskBranchSwitcher
{
    public async Task<Result> SwitchAsync(Ulid orgId, Ulid repoId, Ulid taskId, string owner,
        string previousBranch, string branch, CancellationToken ct)
    {
        var runner = links.GetLink(orgId, owner);
        var request = new SwitchTaskBranchRequest(orgId.ToString(), repoId.ToString(), taskId.ToString(),
            previousBranch, branch);
        try
        {
            var result = await runner.InvokeAsync<RunnerOpResult>(RunnerProtocol.SwitchTaskBranch, [request], ct);
            return result.Success ? Result.Success() : Result.Failure(result.Error ?? "The branch could not be changed.");
        }
        catch (RunnerUnavailableException ex)
        {
            return Result.Failure(ex.Message);
        }
    }
}

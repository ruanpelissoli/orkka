namespace Orkka.Modules.Tasks.Contracts;

/// <summary>
/// Turns one request that spans repositories into one task per repository, plus the contract
/// they all code against.
///
/// Separate from <c>ITaskDecomposer</c>, which answers a different question. Decomposition plans
/// a goal into independent tasks and may happen to file them in different repos; this splits a
/// SINGLE piece of work whose halves are useless apart, and its whole job is the contract that
/// lets those halves be written at the same time.
/// </summary>
public interface ICrossRepoSplitter
{
    /// <summary>
    /// Splits the task's group across its declared repositories. Writes the contract, rewrites
    /// the originating task as its own repo's half, creates the sibling tasks, and records the
    /// build order as real edges.
    ///
    /// When the planner cannot provide a complete contract, queue the selected repositories
    /// in order so each member can consume the preceding implementation.
    /// </summary>
    Task SplitAsync(Ulid taskId, CancellationToken ct = default);
}

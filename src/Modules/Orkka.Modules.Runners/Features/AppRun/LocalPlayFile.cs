namespace Orkka.Modules.Runners.Features.AppRun;

using System.Text.Json;
using System.Text.Json.Serialization;
using Orkka.Modules.Projects.Contracts;

/// <summary>A local record of the last explicit Play request. SQLite remains authoritative
/// and the runner still checks each command against this machine's approvals.</summary>
public sealed class LocalPlayFile(string dataDir)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task SaveAsync(Ulid projectId, IReadOnlyList<RunTargetDto> targets, CancellationToken ct)
    {
        var directory = Path.Combine(dataDir, "play", projectId.ToString());
        // A custom data directory can itself be in a checkout. Don't put a file
        // there, even when this is a linked worktree with a .git file.
        for (var dir = new DirectoryInfo(directory); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git) || dir.LinkTarget is not null)
                return;
        }

        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(new { run = new { targets } }, Json), ct);
            File.Move(temp, Path.Combine(directory, "orkka.json"), overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

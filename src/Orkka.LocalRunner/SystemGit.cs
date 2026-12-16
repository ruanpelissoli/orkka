namespace Orkka.LocalRunner;

using System.Diagnostics;

/// <summary>Read-only availability check. Only use Git already on the developer's PATH.</summary>
internal static class SystemGit
{
    /// <summary>
    /// Whether the machine's own git can actually run.
    ///
    /// Resolved by looking for the executable rather than running it: on macOS
    /// <c>/usr/bin/git</c> exists as a stub even with no developer tools installed, and
    /// EXECUTING it is what pops Apple's "install command line developer tools" dialog —
    /// a modal a background daemon must never raise. So the stub is confirmed through
    /// <c>xcode-select -p</c>, which stays silent either way.
    /// </summary>
    internal static bool IsAvailable()
    {
        var found = FindOnPath(OperatingSystem.IsWindows() ? "git.exe" : "git");
        if (found is null)
            return false;

        if (OperatingSystem.IsMacOS() && IsAppleGitStub(found))
            return CommandLineToolsInstalled();

        return true;
    }

    private static bool IsAppleGitStub(string path) =>
        path.StartsWith("/usr/bin/", StringComparison.Ordinal);

    private static bool CommandLineToolsInstalled()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("xcode-select", "-p")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
                return false;

            process.WaitForExit(10_000);
            return process.HasExited && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return null;

        foreach (var directory in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;

            try
            {
                var candidate = Path.Combine(directory.Trim(), fileName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry (quotes, invalid characters) — skip it, as the OS does.
            }
        }

        return null;
    }
}

namespace Orkka.SharedKernel.Utilities;

/// <summary>Container commands are disabled unless explicitly enabled for this process.
/// This controls explicit invocations, not programs internally launched by third-party scripts.</summary>
public static class ContainerPolicy
{
    public static bool Disabled { get; set; } = true;

    public static readonly string[] Programs = ["docker", "docker-compose", "podman", "podman-compose"];
    public static bool UsesContainer(string command) => System.Text.RegularExpressions.Regex.IsMatch(command,
        @"(?i)(?:^|[\s;&|/\\'""(])(?:docker|podman)(?:-compose)?(?:\.exe)?(?=$|[\s;&|'"")])",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
}

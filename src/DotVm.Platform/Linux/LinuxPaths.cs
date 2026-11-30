namespace DotVm.Platform.Linux;

/// <summary>Filesystem locations used on Linux. All injectable so tests can run in a temp folder.</summary>
internal sealed record LinuxPaths(
    string InstallRoot,
    string BinLink,
    string InstallLocationFile,
    IReadOnlyList<string> DistroRoots,
    IReadOnlyList<string> HomebrewCellars,
    IReadOnlyList<string> UserHomes)
{
    /// <summary>Where shared libraries live on common distros (used for the libssl/ICU check).</summary>
    public IReadOnlyList<string> LibraryDirectories { get; init; } =
    [
        "/usr/lib64", "/usr/lib", "/lib64", "/lib",
        "/usr/lib/x86_64-linux-gnu", "/lib/x86_64-linux-gnu",
        "/usr/lib/aarch64-linux-gnu", "/lib/aarch64-linux-gnu",
    ];

    public const string DefaultInstallRoot = "/usr/local/share/dotnet";

    /// <summary>
    /// Standard locations. <paramref name="prefix"/> (from DOTVM_ROOT_PREFIX) relocates everything dotvm
    /// writes, so it can be tried without root. Discovery of other installs is never relocated.
    /// </summary>
    public static LinuxPaths Default(string? prefix, Func<string, string?> getEnv)
    {
        string Rebase(string path) => string.IsNullOrEmpty(prefix) ? path : Path.Combine(prefix, path.TrimStart('/'));

        var homes = new List<string>();
        if (getEnv("HOME") is { Length: > 0 } home) homes.Add(home);
        if (getEnv("SUDO_USER") is { Length: > 0 } sudoUser && sudoUser != "root") homes.Add(Path.Combine("/home", sudoUser));

        return new LinuxPaths(
            InstallRoot: Rebase(DefaultInstallRoot),
            BinLink: Rebase("/usr/local/bin/dotnet"),
            InstallLocationFile: Rebase("/etc/dotnet/install_location"),
            DistroRoots: ["/usr/lib64/dotnet", "/usr/lib/dotnet", "/usr/share/dotnet"],
            HomebrewCellars: ["/home/linuxbrew/.linuxbrew/Cellar"],
            UserHomes: homes);
    }
}

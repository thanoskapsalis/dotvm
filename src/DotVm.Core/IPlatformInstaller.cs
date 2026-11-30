namespace DotVm.Core;

/// <summary>Where an installed SDK came from (shown by <c>dotvm list sdks</c>).</summary>
public static class InstallSources
{
    public const string DotVm = "dotvm";
    public const string Dnf = "dnf";
    public const string Apt = "apt";
    public const string DistroPackage = "distro-package";
    public const string Homebrew = "homebrew";
    public const string User = "user";
    public const string Installer = "installer";
    public const string Winget = "winget";
    public const string Pkg = "pkg";
    public const string VisualStudio = "visual-studio";
    public const string Unknown = "unknown";
}

public sealed record InstalledSdk(
    SdkVersion Version,
    string Architecture,
    string Source,
    string Root,
    bool Removable,
    string? NotRemovableReason = null);

/// <summary>OS-specific install/list/remove. Resolution and the CLI are platform-agnostic.</summary>
public interface IPlatformInstaller
{
    /// <summary>The .NET root dotvm installs into on this OS.</summary>
    string ManagedRoot { get; }

    /// <summary>All SDKs dotvm can find on this machine, including ones it did not install.</summary>
    IReadOnlyList<InstalledSdk> ListInstalled();

    /// <summary>Things the user must accept before an install (e.g. a distro .NET will be shadowed).</summary>
    IReadOnlyList<string> GetPreInstallWarnings();

    Task InstallAsync(ResolvedSdk sdk, IProgress<string> log, CancellationToken cancellationToken);

    Task RemoveAsync(SdkVersion version, IProgress<string> log, CancellationToken cancellationToken);
}

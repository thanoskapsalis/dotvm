using DotVm.Core;

namespace DotVm.Platform.MacOS;

/// <summary>
/// Package receipts written by the official .NET SDK .pkg. The SDK component is registered as
/// <c>com.microsoft.dotnet.dev.&lt;version&gt;.component.&lt;os&gt;.&lt;arch&gt;</c>
/// (e.g. <c>com.microsoft.dotnet.dev.10.0.303.component.osx.arm64</c>).
/// </summary>
internal static class MacPackageReceipts
{
    /// <summary>Receipt ids in <paramref name="pkgutilOutput"/> (output of <c>pkgutil --pkgs</c>) that belong to SDK <paramref name="version"/>.</summary>
    public static IReadOnlyList<string> SdkReceipts(string? pkgutilOutput, SdkVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        // The trailing ".component" keeps 10.0.30 from matching 10.0.300.
        var prefix = $"com.microsoft.dotnet.dev.{version}.component";
        return (pkgutilOutput ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(id => id.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
    }
}

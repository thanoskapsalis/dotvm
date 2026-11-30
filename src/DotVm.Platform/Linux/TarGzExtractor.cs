using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.Versioning;
using DotVm.Core;

namespace DotVm.Platform.Linux;

/// <summary>Extracts a .tar.gz safely: no absolute paths, no "..", no links escaping the destination.</summary>
[UnsupportedOSPlatform("windows")]
internal static class TarGzExtractor
{
    private const UnixFileMode DirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const UnixFileMode PermissionBits = (UnixFileMode)0x1FF; // 0777: drop setuid/setgid/sticky

    public static async Task ExtractAsync(string archivePath, string destination, CancellationToken cancellationToken)
    {
        var destRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        Directory.CreateDirectory(destRoot);

        await using var file = File.OpenRead(archivePath);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        await using var reader = new TarReader(gzip);

        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false)) is not null)
        {
            var name = Normalize(entry.Name);
            if (name.Length == 0)
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(destRoot, name));
            if (!FileSystemUtil.IsUnder(target, destRoot))
            {
                throw new DotVmException($"Archive entry '{entry.Name}' escapes the install folder; refusing to extract.", ExitCodes.VerificationFailed);
            }

            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(target, DirectoryMode);
                    break;

                case TarEntryType.RegularFile:
                case TarEntryType.V7RegularFile:
                case TarEntryType.ContiguousFile:
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!, DirectoryMode);
                    await entry.ExtractToFileAsync(target, overwrite: false, cancellationToken).ConfigureAwait(false);
                    File.SetUnixFileMode(target, entry.Mode & PermissionBits);
                    break;

                case TarEntryType.SymbolicLink:
                    var linkTarget = entry.LinkName;
                    var resolved = Path.GetFullPath(Path.IsPathRooted(linkTarget)
                        ? linkTarget
                        : Path.Combine(Path.GetDirectoryName(target)!, linkTarget));
                    if (Path.IsPathRooted(linkTarget) || !FileSystemUtil.IsUnder(resolved, destRoot))
                    {
                        throw new DotVmException($"Archive link '{entry.Name}' points outside the install folder; refusing to extract.", ExitCodes.VerificationFailed);
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!, DirectoryMode);
                    File.CreateSymbolicLink(target, linkTarget);
                    break;

                case TarEntryType.GlobalExtendedAttributes:
                case TarEntryType.ExtendedAttributes:
                    break;

                default:
                    throw new DotVmException($"Archive entry '{entry.Name}' has unsupported type {entry.EntryType}.", ExitCodes.VerificationFailed);
            }
        }
    }

    private static string Normalize(string name)
    {
        var n = name.Replace('\\', '/');
        while (n.StartsWith("./", StringComparison.Ordinal))
        {
            n = n[2..];
        }

        n = n.TrimEnd('/');
        if (n == ".")
        {
            return string.Empty;
        }

        if (n.StartsWith('/') || n.Split('/').Any(s => s == ".."))
        {
            throw new DotVmException($"Archive entry '{name}' has an unsafe path; refusing to extract.", ExitCodes.VerificationFailed);
        }

        return n;
    }
}

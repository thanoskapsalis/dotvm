using System.Runtime.Versioning;
using DotVm.Core;

namespace DotVm.Platform.Linux;

/// <summary>
/// Installs Microsoft's official SDK tarballs into /usr/local/share/dotnet (same root as macOS),
/// links /usr/local/bin/dotnet to it and writes /etc/dotnet/install_location.
/// Package-manager installs (dnf/apt), Homebrew and per-user installs are listed but never modified.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxInstaller : IPlatformInstaller
{
    // Root-level files that are replaced when the new SDK brings a newer host.
    private static readonly string[] HostFiles = ["dotnet", "LICENSE.txt", "ThirdPartyNotices.txt"];

    private readonly LinuxPaths _paths;
    private readonly PlatformTarget _target;
    private readonly IFileDownloader _downloader;
    private readonly Func<string, string?> _getEnv;
    private readonly ManifestStore _manifests;

    public LinuxInstaller(LinuxPaths paths, PlatformTarget target, IFileDownloader downloader, Func<string, string?> getEnv)
    {
        _paths = paths;
        _target = target;
        _downloader = downloader;
        _getEnv = getEnv;
        _manifests = new ManifestStore(paths.InstallRoot);
    }

    public string ManagedRoot => _paths.InstallRoot;

    private string Muxer => Path.Combine(_paths.InstallRoot, "dotnet");

    // ---------------------------------------------------------------- list

    public IReadOnlyList<InstalledSdk> ListInstalled()
    {
        var result = new List<InstalledSdk>();
        foreach (var root in DiscoverRoots())
        {
            var arch = BinaryArchitecture.Detect(Path.Combine(root.Path, "dotnet"));
            var managed = root.Source == InstallSources.DotVm;
            foreach (var version in SdkDiscovery.ScanSdks(root.Path))
            {
                if (managed && _manifests.Exists(version))
                {
                    result.Add(new InstalledSdk(version, arch, InstallSources.DotVm, root.Path, Removable: true));
                }
                else
                {
                    var source = managed ? InstallSources.Unknown : root.Source;
                    result.Add(new InstalledSdk(version, arch, source, root.Path, Removable: false,
                        SdkDiscovery.RemoveHint(source, version, root.Path)));
                }
            }
        }

        return result.OrderByDescending(s => s.Version).ThenBy(s => s.Root, StringComparer.Ordinal).ToList();
    }

    private List<DotnetRoot> DiscoverRoots()
    {
        var candidates = new List<DotnetRoot> { new(_paths.InstallRoot, InstallSources.DotVm) };
        candidates.AddRange(_paths.DistroRoots.Select(r => new DotnetRoot(r, PackageManagerSource())));
        candidates.AddRange(SdkDiscovery.HomebrewRoots(_paths.HomebrewCellars));
        candidates.AddRange(_paths.UserHomes.Select(h => new DotnetRoot(Path.Combine(h, ".dotnet"), InstallSources.User)));
        if (_getEnv("DOTNET_ROOT") is { Length: > 0 } dotnetRoot)
        {
            candidates.Add(new DotnetRoot(dotnetRoot, InstallSources.Unknown));
        }

        if (SdkDiscovery.FindActiveRoot(_getEnv("PATH")) is { } active)
        {
            candidates.Add(new DotnetRoot(active, InstallSources.Unknown));
        }

        // Normalize keeps the first source seen for a path; re-classify the "unknown" ones by location.
        return SdkDiscovery.Normalize(candidates)
            .Select(r => r.Source == InstallSources.Unknown ? r with { Source = Classify(r.Path) } : r)
            .ToList();
    }

    private string Classify(string realRoot)
    {
        if (FileSystemUtil.PathEquals(realRoot, SafeRealPath(_paths.InstallRoot))) return InstallSources.DotVm;
        if (_paths.DistroRoots.Any(d => FileSystemUtil.PathEquals(SafeRealPath(d), realRoot))) return PackageManagerSource();
        if (realRoot.Contains("/linuxbrew/", StringComparison.Ordinal) || realRoot.Contains("/Cellar/", StringComparison.Ordinal)) return InstallSources.Homebrew;
        if (realRoot.StartsWith("/home/", StringComparison.Ordinal) || realRoot.StartsWith("/var/home/", StringComparison.Ordinal) || realRoot.StartsWith("/root/", StringComparison.Ordinal)) return InstallSources.User;
        return InstallSources.Unknown;
    }

    private static string PackageManagerSource()
    {
        if (File.Exists("/usr/bin/rpm")) return InstallSources.Dnf;
        if (File.Exists("/usr/bin/dpkg")) return InstallSources.Apt;
        return InstallSources.DistroPackage;
    }

    private static string SafeRealPath(string path)
    {
        try
        {
            return FileSystemUtil.RealPath(path);
        }
        catch (IOException)
        {
            return path;
        }
    }

    // ---------------------------------------------------------------- warnings

    public IReadOnlyList<string> GetPreInstallWarnings()
    {
        var warnings = new List<string>();
        var linkIsOurs = LinkPointsToMuxer();

        if (!linkIsOurs)
        {
            var others = DiscoverRoots()
                .Where(r => r.Source != InstallSources.DotVm && SdkDiscovery.ScanSdks(r.Path).Count > 0)
                .ToList();
            if (others.Count > 0)
            {
                var lines = string.Join(Environment.NewLine, others.Select(r => $"    - {r.Path} ({r.Source})"));
                warnings.Add(
                    "Other .NET installations were found:" + Environment.NewLine + lines + Environment.NewLine +
                    $"  dotvm installs into {_paths.InstallRoot} and links {_paths.BinLink}. In shells where " +
                    $"{Path.GetDirectoryName(_paths.BinLink)} comes first on PATH, 'dotnet' will use dotvm's SDKs and " +
                    "override these installations. They will not be modified or removed.");
            }

            if (FileSystemUtil.EntryExists(_paths.BinLink))
            {
                var current = new FileInfo(_paths.BinLink).LinkTarget ?? "a regular file";
                warnings.Add($"{_paths.BinLink} already exists ({current}) and will be replaced with a link to {Muxer}.");
            }
        }

        if (File.Exists(_paths.InstallLocationFile))
        {
            var content = File.ReadAllText(_paths.InstallLocationFile).Trim();
            if (!FileSystemUtil.PathEquals(content, _paths.InstallRoot))
            {
                warnings.Add($"{_paths.InstallLocationFile} points to {content}; it will be changed to {_paths.InstallRoot} " +
                             "so that apps find the runtimes dotvm installs.");
            }
        }

        var archSpecific = $"{_paths.InstallLocationFile}_{_target.ArchMoniker}";
        if (File.Exists(archSpecific) && !FileSystemUtil.PathEquals(File.ReadAllText(archSpecific).Trim(), _paths.InstallRoot))
        {
            warnings.Add($"{archSpecific} exists and takes priority over {_paths.InstallLocationFile}; " +
                         "apps will keep using the runtimes it points to. dotvm will not modify it.");
        }

        return warnings;
    }

    private bool LinkPointsToMuxer()
    {
        var target = new FileInfo(_paths.BinLink).LinkTarget;
        return target is not null && FileSystemUtil.PathEquals(target, Muxer);
    }

    // ---------------------------------------------------------------- install

    public async Task InstallAsync(ResolvedSdk sdk, IProgress<string> log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sdk);
        ArgumentNullException.ThrowIfNull(log);
        var root = _paths.InstallRoot;
        var version = sdk.Version;
        var file = sdk.SelectFile(_target);

        Directory.CreateDirectory(root);
        using var installLock = AcquireLock();

        if (Directory.Exists(Path.Combine(root, "sdk", version.ToString())))
        {
            throw _manifests.Exists(version)
                ? new DotVmException($".NET SDK {version} is already installed.", ExitCodes.Success)
                : new DotVmException($"{Path.Combine(root, "sdk", version.ToString())} already exists but was not installed by dotvm; refusing to overwrite it.", ExitCodes.Refused);
        }

        var temp = Directory.CreateTempSubdirectory("dotvm-");
        var staging = Path.Combine(root, ".dotvm", "staging-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = await Downloads.DownloadVerifiedAsync(_downloader, file, temp.FullName, log, cancellationToken).ConfigureAwait(false);

            log.Report("Extracting...");
            await TarGzExtractor.ExtractAsync(archive, staging, cancellationToken).ConfigureAwait(false);
            File.Delete(archive); // free the space early

            if (!Directory.Exists(Path.Combine(staging, "sdk", version.ToString())))
            {
                throw new DotVmException($"The downloaded archive does not contain sdk/{version}.", ExitCodes.VerificationFailed);
            }

            cancellationToken.ThrowIfCancellationRequested();
            Commit(staging, sdk, log);
        }
        finally
        {
            FileSystemUtil.TryDeleteDirectory(staging);
            FileSystemUtil.TryDeleteDirectory(temp.FullName);
        }

        EnsureBinLink(log);
        EnsureInstallLocation(log);
        log.Report($"Installed .NET SDK {version} into {root}.");

        foreach (var missing in MissingPrerequisites(_paths.LibraryDirectories))
        {
            log.Report("warning: " + missing);
        }
    }

    /// <summary>
    /// .NET on Linux loads OpenSSL 3/1.x and ICU at runtime. Distros moving to OpenSSL 4 (e.g. Fedora 45)
    /// need a compat package, otherwise `dotnet new`/restore abort with "No usable version of libssl".
    /// </summary>
    internal static IEnumerable<string> MissingPrerequisites(IReadOnlyList<string> libraryDirectories)
    {
        bool Has(string pattern) => libraryDirectories.Any(d =>
        {
            try
            {
                return Directory.Exists(d) && Directory.EnumerateFiles(d, pattern).Any();
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        });

        if (!Has("libssl.so.3") && !Has("libssl.so.1.1") && !Has("libssl.so.1.0*"))
        {
            yield return "OpenSSL 3 (libssl.so.3) was not found. .NET needs it for HTTPS and NuGet. " +
                         "Install it, e.g. Fedora: 'sudo dnf install openssl3-libs' (or 'openssl-libs' on older releases), " +
                         "Debian/Ubuntu: 'sudo apt install libssl3'.";
        }

        if (!Has("libicuuc.so.*"))
        {
            yield return "ICU (libicu) was not found. .NET needs it unless apps run in invariant globalization mode. " +
                         "Install it, e.g. Fedora: 'sudo dnf install libicu', Debian/Ubuntu: 'sudo apt install libicu-dev'.";
        }
    }

    /// <summary>Moves the staged files into the root. All-or-nothing: on failure every change is undone.</summary>
    private void Commit(string staging, ResolvedSdk sdk, IProgress<string> log)
    {
        var root = _paths.InstallRoot;
        var files = Directory.EnumerateFileSystemEntries(staging, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = 0,
                ReturnSpecialDirectories = false,
            })
            .Where(p => !Directory.Exists(p) || new FileInfo(p).LinkTarget is not null)
            .Select(p => Path.GetRelativePath(staging, p).Replace('\\', '/'))
            .ToList();

        var existingManifests = _manifests.LoadAll();
        var owned = existingManifests.SelectMany(m => m.Components).Where(c => c.Added).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var components = files.Select(ManifestStore.ComponentOf).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(c => new ManifestComponent
            {
                Path = c,
                Added = owned.Contains(c) || !FileSystemUtil.EntryExists(Path.Combine(root, c)),
            })
            .ToList();

        var replaceHost = ShouldReplaceHost(staging);
        var manifest = new SdkManifest
        {
            Version = sdk.Version.ToString(),
            RuntimeVersion = sdk.RuntimeVersion,
            Architecture = _target.ArchMoniker,
            InstalledAt = DateTimeOffset.UtcNow,
            Components = components,
        };

        var backupDir = Path.Combine(staging, ".replaced");
        var moved = new List<string>();
        var replaced = new List<string>();
        _manifests.Save(manifest);
        try
        {
            foreach (var rel in files)
            {
                var source = Path.Combine(staging, rel);
                var destination = Path.Combine(root, rel);
                if (FileSystemUtil.EntryExists(destination))
                {
                    if (!(replaceHost && HostFiles.Contains(rel, StringComparer.Ordinal)))
                    {
                        continue; // shared component already present (e.g. same runtime)
                    }

                    var backup = Path.Combine(backupDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Move(destination, backup);
                    replaced.Add(rel);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(source, destination);
                moved.Add(rel);
            }

            if (replaceHost && replaced.Count > 0)
            {
                log.Report("Updated the dotnet host to the newer version shipped with this SDK.");
            }
        }
        catch
        {
            log.Report("Install failed; rolling back...");
            foreach (var rel in Enumerable.Reverse(moved))
            {
                var destination = Path.Combine(root, rel);
                try
                {
                    FileSystemUtil.DeleteEntry(destination);
                    FileSystemUtil.PruneEmptyParents(Path.GetDirectoryName(destination)!, root);
                }
                catch (IOException)
                {
                }
            }

            foreach (var rel in replaced)
            {
                try
                {
                    File.Move(Path.Combine(backupDir, rel), Path.Combine(root, rel), overwrite: true);
                }
                catch (IOException)
                {
                }
            }

            _manifests.Delete(SdkVersion.Parse(manifest.Version));
            throw;
        }
    }

    /// <summary>Replace the root-level host only if the new SDK ships a newer hostfxr than any installed one.</summary>
    private bool ShouldReplaceHost(string staging)
    {
        if (!File.Exists(Muxer))
        {
            return true;
        }

        var installed = MaxVersionDir(Path.Combine(_paths.InstallRoot, "host", "fxr"));
        var incoming = MaxVersionDir(Path.Combine(staging, "host", "fxr"));
        return incoming is not null && (installed is null || incoming > installed);
    }

    private static SdkVersion? MaxVersionDir(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return null;
        }

        return Directory.EnumerateDirectories(dir)
            .Select(d => SdkVersion.TryParse(Path.GetFileName(d), out var v) ? v : null)
            .Where(v => v is not null)
            .Max();
    }

    private void EnsureBinLink(IProgress<string> log)
    {
        if (!File.Exists(Muxer) || LinkPointsToMuxer())
        {
            return;
        }

        if (FileSystemUtil.EntryExists(_paths.BinLink))
        {
            File.Delete(_paths.BinLink);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_paths.BinLink)!);
        File.CreateSymbolicLink(_paths.BinLink, Muxer);
        log.Report($"Linked {_paths.BinLink} -> {Muxer}");
    }

    private void EnsureInstallLocation(IProgress<string> log)
    {
        var file = _paths.InstallLocationFile;
        if (File.Exists(file) && FileSystemUtil.PathEquals(File.ReadAllText(file).Trim(), _paths.InstallRoot))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, _paths.InstallRoot + "\n");
        log.Report($"Wrote {file}");
    }

    // ---------------------------------------------------------------- remove

    public Task RemoveAsync(SdkVersion version, IProgress<string> log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(log);
        var root = _paths.InstallRoot;
        if (!Directory.Exists(root))
        {
            throw new DotVmException($".NET SDK {version} is not installed by dotvm.", ExitCodes.NotFound);
        }

        using var removeLock = AcquireLock();
        var manifest = _manifests.Load(version);
        if (manifest is null)
        {
            throw Directory.Exists(Path.Combine(root, "sdk", version.ToString()))
                ? new DotVmException($".NET SDK {version} in {root} was not installed by dotvm; refusing to remove it.", ExitCodes.Refused)
                : new DotVmException($".NET SDK {version} is not installed by dotvm.", ExitCodes.NotFound);
        }

        var others = _manifests.LoadAll().Where(m => m.Version != manifest.Version).ToList();
        var stillUsed = others.SelectMany(m => m.Components).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var owned = others.SelectMany(m => m.Components).Concat(manifest.Components)
            .Where(c => c.Added).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);

        // The SDK folder first, so a half-finished removal never leaves a usable-looking SDK behind.
        var sdkComponent = $"sdk/{version}";
        var order = manifest.Components.OrderBy(c => c.Path == sdkComponent ? 0 : 1).ThenByDescending(c => c.Path, StringComparer.Ordinal);
        foreach (var component in order)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stillUsed.Contains(component.Path) || !owned.Contains(component.Path))
            {
                continue;
            }

            var path = Path.GetFullPath(Path.Combine(root, component.Path));
            if (!FileSystemUtil.IsUnder(path, root))
            {
                throw new DotVmException($"Install record lists '{component.Path}', which is outside {root}; refusing to delete it.", ExitCodes.Refused);
            }

            if (FileSystemUtil.EntryExists(path))
            {
                FileSystemUtil.DeleteEntry(path);
                FileSystemUtil.PruneEmptyParents(Path.GetDirectoryName(path)!, root);
            }
        }

        _manifests.Delete(version);
        log.Report($"Removed .NET SDK {version}.");

        if (others.Count == 0)
        {
            CleanUpWhenEmpty(log);
        }

        return Task.CompletedTask;
    }

    private void CleanUpWhenEmpty(IProgress<string> log)
    {
        if (File.Exists(Muxer))
        {
            return; // files dotvm doesn't own are still there; keep the root usable
        }

        var linkTarget = new FileInfo(_paths.BinLink).LinkTarget;
        if (linkTarget is not null && FileSystemUtil.PathEquals(linkTarget, Muxer))
        {
            File.Delete(_paths.BinLink);
            log.Report($"Removed {_paths.BinLink}");
        }

        if (File.Exists(_paths.InstallLocationFile)
            && FileSystemUtil.PathEquals(File.ReadAllText(_paths.InstallLocationFile).Trim(), _paths.InstallRoot))
        {
            File.Delete(_paths.InstallLocationFile);
            log.Report($"Removed {_paths.InstallLocationFile}");

            var etcDotnet = Path.GetDirectoryName(_paths.InstallLocationFile)!;
            if (Directory.Exists(etcDotnet) && !Directory.EnumerateFileSystemEntries(etcDotnet).Any())
            {
                Directory.Delete(etcDotnet);
            }
        }

        var dotvmDir = Path.Combine(_paths.InstallRoot, ".dotvm");
        if (Directory.Exists(dotvmDir) && !Directory.EnumerateFiles(dotvmDir, "*.json", SearchOption.AllDirectories).Any())
        {
            FileSystemUtil.TryDeleteDirectory(dotvmDir);
        }

        if (!Directory.Exists(_paths.InstallRoot))
        {
            return;
        }

        // The SDK creates folders at runtime (e.g. metadata/ for workloads). Drop empty ones.
        PruneEmptyDirectories(_paths.InstallRoot);
        if (!Directory.EnumerateFileSystemEntries(_paths.InstallRoot).Any())
        {
            Directory.Delete(_paths.InstallRoot);
        }
        else
        {
            log.Report($"Left files in {_paths.InstallRoot} that dotvm did not install.");
        }
    }

    private static void PruneEmptyDirectories(string directory)
    {
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            if (new DirectoryInfo(child).LinkTarget is not null)
            {
                continue;
            }

            PruneEmptyDirectories(child);
            if (!Directory.EnumerateFileSystemEntries(child).Any())
            {
                Directory.Delete(child);
            }
        }
    }

    // ---------------------------------------------------------------- locking

    private FileStream AcquireLock()
    {
        var dir = Path.Combine(_paths.InstallRoot, ".dotvm");
        Directory.CreateDirectory(dir);
        try
        {
            return new FileStream(Path.Combine(dir, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex)
        {
            throw new DotVmException("Another dotvm process is installing or removing an SDK. Try again when it finishes.", ExitCodes.Refused, ex);
        }
    }
}

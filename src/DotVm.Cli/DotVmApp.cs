using System.Globalization;
using DotVm.Core;
using DotVm.Core.Metadata;

namespace DotVm.Cli;

public interface IConsoleIO
{
    void WriteOut(string message);
    void WriteError(string message);
    bool IsInteractive { get; }
    bool Confirm(string question);
}

public interface IPrivilegeCheck
{
    bool IsElevated { get; }
}

/// <summary>Command behavior, independent of argument parsing so it can be unit-tested.</summary>
public sealed class DotVmApp
{
    private readonly IReleaseMetadataSource _metadata;
    private readonly Func<IPlatformInstaller> _installerFactory;
    private readonly IConsoleIO _console;
    private readonly IPrivilegeCheck _privileges;
    private readonly string _sudoHint;
    private IPlatformInstaller? _installer;

    public DotVmApp(
        IReleaseMetadataSource metadata,
        Func<IPlatformInstaller> installerFactory,
        IConsoleIO console,
        IPrivilegeCheck privileges,
        string sudoHint)
    {
        _metadata = metadata;
        _installerFactory = installerFactory;
        _console = console;
        _privileges = privileges;
        _sudoHint = sudoHint;
    }

    private IPlatformInstaller Installer => _installer ??= _installerFactory();

    public Task<int> InstallAsync(string? spec, bool yes, string workingDirectory, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            VersionSpec parsed;
            if (string.IsNullOrWhiteSpace(spec))
            {
                var globalJson = GlobalJson.Find(workingDirectory)
                    ?? throw new DotVmException(
                        "No version given and no global.json found. Usage: dotvm install <version> (e.g. 10.0.303, 10 or 10.0.3xx).",
                        ExitCodes.InvalidInput);
                var version = GlobalJson.ReadSdkVersion(globalJson);
                _console.WriteOut($"Using SDK {version} from {globalJson}");
                parsed = new VersionSpec.Exact(version);
            }
            else
            {
                parsed = VersionSpec.Parse(spec);
            }

            _console.WriteOut($"Resolving {parsed}...");
            var resolved = await new SdkResolver(_metadata).ResolveAsync(parsed, cancellationToken).ConfigureAwait(false);
            if (parsed is not VersionSpec.Exact)
            {
                _console.WriteOut($"  {parsed} -> {resolved.Version}");
            }

            var installer = Installer;
            if (installer.ListInstalled().Any(s => s.Version == resolved.Version && SamePath(s.Root, installer.ManagedRoot)))
            {
                _console.WriteOut($".NET SDK {resolved.Version} is already installed.");
                return ExitCodes.Success;
            }

            // Checked after resolving (no root needed) so "not found" and "already installed"
            // are reported the same with or without sudo; still before anything is downloaded.
            RequireAdmin("install", spec);

            var warnings = installer.GetPreInstallWarnings();
            if (warnings.Count > 0)
            {
                foreach (var warning in warnings)
                {
                    _console.WriteError("warning: " + warning);
                }

                Confirm(yes, $"Install .NET SDK {resolved.Version}?");
            }

            await installer.InstallAsync(resolved, Log, cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        });

    public Task<int> ListAsync() =>
        RunAsync(() =>
        {
            var sdks = Installer.ListInstalled();
            if (sdks.Count == 0)
            {
                _console.WriteOut("No .NET SDKs found.");
                return Task.FromResult(ExitCodes.Success);
            }

            var rows = sdks.Select(s => new[] { s.Version.ToString(), s.Architecture, s.Source, s.Removable ? "yes" : "no", s.Root }).ToList();
            string[] header = ["VERSION", "ARCH", "SOURCE", "REMOVABLE", "LOCATION"];
            var widths = Enumerable.Range(0, header.Length)
                .Select(i => rows.Select(r => r[i].Length).Append(header[i].Length).Max())
                .ToArray();

            string Format(string[] cells) =>
                string.Join("  ", cells.Select((c, i) => i == cells.Length - 1 ? c : c.PadRight(widths[i])));

            _console.WriteOut(Format(header));
            foreach (var row in rows)
            {
                _console.WriteOut(Format(row));
            }

            return Task.FromResult(ExitCodes.Success);
        });

    public Task<int> RemoveAsync(string? versionText, bool yes, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var version = VersionSpec.ParseExact(versionText);
            var installer = Installer;
            var matches = installer.ListInstalled().Where(s => s.Version == version).ToList();
            if (matches.Count == 0)
            {
                throw new DotVmException($".NET SDK {version} is not installed. Run 'dotvm list sdks' to see installed SDKs.", ExitCodes.NotFound);
            }

            var target = matches.FirstOrDefault(s => s.Removable);
            if (target is null)
            {
                var first = matches[0];
                throw new DotVmException(
                    $"Cannot remove .NET SDK {version} from {first.Root}: {first.NotRemovableReason}.",
                    ExitCodes.Refused);
            }

            RequireAdmin("remove", versionText);
            Confirm(yes, $"Remove .NET SDK {version} from {target.Root}?");
            await installer.RemoveAsync(version, Log, cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        });

    private IProgress<string> Log => new SyncProgress(_console.WriteOut);

    private void RequireAdmin(string command, string? argument)
    {
        if (_privileges.IsElevated)
        {
            return;
        }

        var commandLine = string.IsNullOrWhiteSpace(argument) ? $"dotvm {command}" : $"dotvm {command} {argument}";
        throw new DotVmException(
            string.Format(CultureInfo.InvariantCulture, _sudoHint, commandLine),
            ExitCodes.NeedsAdmin);
    }

    private void Confirm(bool yes, string question)
    {
        if (yes)
        {
            return;
        }

        if (!_console.IsInteractive)
        {
            throw new DotVmException("Confirmation required. Re-run with --yes to proceed non-interactively.", ExitCodes.Refused);
        }

        if (!_console.Confirm(question))
        {
            throw new DotVmException("Cancelled.", ExitCodes.Cancelled);
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private async Task<int> RunAsync(Func<Task<int>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (DotVmException ex) when (ex.ExitCode == ExitCodes.Success)
        {
            _console.WriteOut(ex.Message);
            return ExitCodes.Success;
        }
        catch (DotVmException ex)
        {
            _console.WriteError("error: " + ex.Message);
            return ex.ExitCode;
        }
        catch (OperationCanceledException)
        {
            _console.WriteError("Cancelled.");
            return ExitCodes.Cancelled;
        }
        catch (UnauthorizedAccessException ex)
        {
            _console.WriteError("error: permission denied: " + ex.Message);
            return ExitCodes.NeedsAdmin;
        }
        catch (IOException ex)
        {
            _console.WriteError("error: " + ex.Message);
            return ExitCodes.Error;
        }
    }

    /// <summary>Reports synchronously (Progress&lt;T&gt; would post to the thread pool and reorder output).</summary>
    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}

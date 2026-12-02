using DotVm.Cli;
using DotVm.Core;

namespace DotVm.Tests.Cli;

public class DotVmAppTests
{
    private readonly FakeMetadataSource _metadata = new FakeMetadataSource()
        .AddChannel("9.0", ("9.0.11", ["9.0.308", "9.0.112"]));

    private readonly FakeInstaller _installer = new();
    private readonly FakeConsole _console = new();

    private DotVmApp App(bool elevated = true) =>
        new(_metadata, () => _installer, _console, new FakePrivileges(elevated), "needs root: sudo {0}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Install_Major_ResolvesAndInstallsLatest()
    {
        var code = await App().InstallAsync("9", yes: false, Environment.CurrentDirectory, Ct);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal([SdkVersion.Parse("9.0.308")], _installer.InstallCalls);
        Assert.Contains(_console.Output, l => l.Contains("9 -> 9.0.308", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_WithoutAdmin_FailsBeforeDownloading()
    {
        var code = await App(elevated: false).InstallAsync("9", yes: true, Environment.CurrentDirectory, Ct);

        Assert.Equal(ExitCodes.NeedsAdmin, code);
        Assert.Empty(_installer.InstallCalls);
        Assert.Contains(_console.Errors, e => e.Contains("sudo dotvm install 9", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_IsNoOp()
    {
        _installer.Installed.Add(new InstalledSdk(SdkVersion.Parse("9.0.308"), "x64", InstallSources.DotVm, _installer.ManagedRoot, true));

        var code = await App().InstallAsync("9.0.308", yes: false, Environment.CurrentDirectory, Ct);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Empty(_installer.InstallCalls);
        Assert.Contains(_console.Output, l => l.Contains("already installed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_WithoutAdmin_IsNoOp()
    {
        _installer.Installed.Add(new InstalledSdk(SdkVersion.Parse("9.0.308"), "x64", InstallSources.DotVm, _installer.ManagedRoot, true));

        var code = await App(elevated: false).InstallAsync("9.0.308", yes: false, Environment.CurrentDirectory, Ct);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Empty(_installer.InstallCalls);
        Assert.Contains(_console.Output, l => l.Contains("already installed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_UnknownVersion_WithoutAdmin_IsNotFound()
    {
        var code = await App(elevated: false).InstallAsync("9.0.999", yes: true, Environment.CurrentDirectory, Ct);

        Assert.Equal(ExitCodes.NotFound, code);
        Assert.Empty(_installer.InstallCalls);
    }

    [Fact]
    public async Task Install_NoArgument_UsesGlobalJson()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("global.json"), """{ "sdk": { "version": "9.0.112", "rollForward": "latestMajor" } }""");

        var code = await App().InstallAsync(null, yes: false, temp.Path, Ct);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal([SdkVersion.Parse("9.0.112")], _installer.InstallCalls);
    }

    [Fact]
    public async Task Install_NoArgument_NoGlobalJson_IsInvalidInput()
    {
        using var temp = new TempDir();
        var code = await App().InstallAsync(null, yes: false, temp.Path, Ct);
        Assert.Equal(ExitCodes.InvalidInput, code);
    }

    [Fact]
    public async Task Install_WithWarnings_NonInteractiveWithoutYes_IsRefused()
    {
        _installer.Warnings.Add("dnf .NET will be overridden");

        var code = await App().InstallAsync("9", yes: false, Environment.CurrentDirectory, Ct);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Empty(_installer.InstallCalls);
        Assert.Contains(_console.Errors, e => e.Contains("overridden", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_WithWarnings_UserDeclines_IsCancelled()
    {
        _installer.Warnings.Add("dnf .NET will be overridden");
        _console.IsInteractive = true;
        _console.Answer = false;

        var code = await App().InstallAsync("9", yes: false, Environment.CurrentDirectory, Ct);

        Assert.Equal(ExitCodes.Cancelled, code);
        Assert.Equal(1, _console.Questions);
        Assert.Empty(_installer.InstallCalls);
    }

    [Fact]
    public async Task Install_WithWarnings_Yes_Proceeds()
    {
        _installer.Warnings.Add("dnf .NET will be overridden");
        var code = await App().InstallAsync("9", yes: true, Environment.CurrentDirectory, Ct);
        Assert.Equal(ExitCodes.Success, code);
        Assert.Single(_installer.InstallCalls);
    }

    [Fact]
    public async Task Install_UnsupportedSpec_IsInvalidInput()
    {
        Assert.Equal(ExitCodes.InvalidInput, await App().InstallAsync("latest", yes: true, Environment.CurrentDirectory, Ct));
        Assert.Empty(_installer.InstallCalls);
    }

    [Fact]
    public async Task Remove_NotRemovable_ExplainsWhy()
    {
        _installer.Installed.Add(new InstalledSdk(SdkVersion.Parse("8.0.120"), "x64", InstallSources.Dnf, "/usr/lib64/dotnet", false,
            "it is owned by dnf; remove it with 'sudo dnf remove dotnet-sdk-8.0'"));

        var code = await App().RemoveAsync("8.0.120", yes: true, Ct);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains(_console.Errors, e => e.Contains("dnf remove", StringComparison.Ordinal));
        Assert.Empty(_installer.RemoveCalls);
    }

    [Fact]
    public async Task Remove_Removable_WithYes_Removes()
    {
        _installer.Installed.Add(new InstalledSdk(SdkVersion.Parse("9.0.308"), "x64", InstallSources.DotVm, _installer.ManagedRoot, true));

        var code = await App().RemoveAsync("9.0.308", yes: true, Ct);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal([SdkVersion.Parse("9.0.308")], _installer.RemoveCalls);
    }

    [Fact]
    public async Task Remove_RequiresAdmin()
    {
        _installer.Installed.Add(new InstalledSdk(SdkVersion.Parse("9.0.308"), "x64", InstallSources.DotVm, _installer.ManagedRoot, true));
        Assert.Equal(ExitCodes.NeedsAdmin, await App(elevated: false).RemoveAsync("9.0.308", yes: true, Ct));
        Assert.Empty(_installer.RemoveCalls);
    }

    [Fact]
    public async Task Remove_Missing_IsNotFound() =>
        Assert.Equal(ExitCodes.NotFound, await App().RemoveAsync("9.0.308", yes: true, Ct));

    [Fact]
    public async Task List_PrintsTable_WithoutAdmin()
    {
        _installer.Installed.Add(new InstalledSdk(SdkVersion.Parse("9.0.308"), "x64", InstallSources.DotVm, "/usr/local/share/dotnet", true));
        _installer.Installed.Add(new InstalledSdk(SdkVersion.Parse("8.0.120"), "x64", InstallSources.Dnf, "/usr/lib64/dotnet", false, "dnf"));

        var code = await App(elevated: false).ListAsync();

        Assert.Equal(ExitCodes.Success, code);
        Assert.StartsWith("VERSION", _console.Output[0], StringComparison.Ordinal);
        Assert.Contains(_console.Output, l => l.StartsWith("9.0.308", StringComparison.Ordinal) && l.Contains("dotvm", StringComparison.Ordinal) && l.Contains("yes", StringComparison.Ordinal));
        Assert.Contains(_console.Output, l => l.StartsWith("8.0.120", StringComparison.Ordinal) && l.Contains("dnf", StringComparison.Ordinal) && l.Contains("no", StringComparison.Ordinal));
    }
}

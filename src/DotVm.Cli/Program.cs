using System.CommandLine;
using System.Net;
using System.Reflection;
using DotVm.Cli;
using DotVm.Core;
using DotVm.Core.Metadata;
using DotVm.Platform;

using var http = new HttpClient(new SocketsHttpHandler
{
    AutomaticDecompression = DecompressionMethods.All,
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
})
{
    Timeout = TimeSpan.FromMinutes(30),
};
var version = typeof(DotVmApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
http.DefaultRequestHeaders.UserAgent.ParseAdd($"dotvm/{version.Split('+')[0]}");

var console = new SystemConsole();
var app = new DotVmApp(
    new HttpReleaseMetadataSource(http),
    () => PlatformInstallerFactory.Create(PlatformTarget.Detect(), new HttpFileDownloader(http), Environment.GetEnvironmentVariable),
    console,
    new SystemPrivileges(),
    OperatingSystem.IsWindows()
        ? "This command needs administrator rights. Open an elevated terminal (Run as administrator) and run: {0}"
        : "This command needs root. Run: sudo {0}");

var yesOption = new Option<bool>("--yes", "-y") { Description = "Don't ask for confirmation." };

var specArgument = new Argument<string?>("version")
{
    Description = "Exact version (10.0.303), major (10) or feature band (10.0.3xx). Omit to use global.json.",
    Arity = ArgumentArity.ZeroOrOne,
};
var install = new Command("install", "Install a .NET SDK into the system's default .NET location.") { specArgument, yesOption };
install.SetAction((result, ct) => app.InstallAsync(result.GetValue(specArgument), result.GetValue(yesOption), Environment.CurrentDirectory, ct));

var listSdks = new Command("sdks", "List installed .NET SDKs.");
listSdks.SetAction((_, _) => app.ListAsync());
var list = new Command("list", "List installed .NET components.") { listSdks };

var removeArgument = new Argument<string>("version") { Description = "Exact SDK version to remove, e.g. 10.0.303." };
var remove = new Command("remove", "Remove an installed .NET SDK.") { removeArgument, yesOption };
remove.Aliases.Add("uninstall");
remove.SetAction((result, ct) => app.RemoveAsync(result.GetValue(removeArgument), result.GetValue(yesOption), ct));

var root = new RootCommand("dotvm - install, list and remove .NET SDKs the same way on Windows, macOS and Linux.")
{
    install,
    list,
    remove,
};

return await root.Parse(args).InvokeAsync().ConfigureAwait(false);

internal sealed class SystemConsole : IConsoleIO
{
    public void WriteOut(string message) => Console.Out.WriteLine(message);

    public void WriteError(string message) => Console.Error.WriteLine(message);

    public bool IsInteractive => !Console.IsInputRedirected;

    public bool Confirm(string question)
    {
        Console.Error.Write($"{question} [y/N] ");
        var answer = Console.ReadLine()?.Trim();
        return string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase)
               || string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class SystemPrivileges : IPrivilegeCheck
{
    // DOTVM_ROOT_PREFIX relocates every write into a user-owned folder, so root isn't needed.
    public bool IsElevated =>
        Environment.IsPrivilegedProcess
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PlatformInstallerFactory.RootPrefixVariable));
}

using System.Text.Json;

namespace DotVm.Core;

/// <summary>Finds global.json the same way the dotnet host does: current directory, then each parent.</summary>
public static class GlobalJson
{
    public const string FileName = "global.json";

    public static string? Find(string startDirectory)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>Reads <c>sdk.version</c>. dotvm installs exactly that version; <c>rollForward</c> is ignored.</summary>
    public static SdkVersion ReadSdkVersion(string path)
    {
        JsonDocument doc;
        try
        {
            using var stream = File.OpenRead(path);
            doc = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            throw new DotVmException($"{path} is not valid JSON: {ex.Message}", ExitCodes.InvalidInput, ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("sdk", out var sdk)
                || sdk.ValueKind != JsonValueKind.Object
                || !sdk.TryGetProperty("version", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.String)
            {
                throw new DotVmException($"{path} does not specify an SDK version (\"sdk\": {{ \"version\": \"...\" }}).", ExitCodes.InvalidInput);
            }

            var text = versionElement.GetString();
            if (!SdkVersion.TryParse(text, out var version))
            {
                throw new DotVmException($"{path} contains an invalid SDK version '{text}'.", ExitCodes.InvalidInput);
            }

            if (version.IsPrerelease)
            {
                throw new DotVmException(
                    $"{path} asks for preview SDK {version}. dotvm v1 only installs stable releases.",
                    ExitCodes.InvalidInput);
            }

            return version;
        }
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using DotVm.Core;

namespace DotVm.Platform.Linux;

/// <summary>
/// Record of one SDK dotvm installed: every component (versioned folder or root file) the archive
/// contained, and whether dotvm owns it. Stored as &lt;root&gt;/.dotvm/sdks/&lt;version&gt;.json.
/// A component is deleted on remove only if dotvm owns it and no other dotvm-installed SDK uses it.
/// </summary>
internal sealed class SdkManifest
{
    public string Version { get; set; } = string.Empty;
    public string? RuntimeVersion { get; set; }
    public string Architecture { get; set; } = string.Empty;
    public DateTimeOffset InstalledAt { get; set; }
    public List<ManifestComponent> Components { get; set; } = [];
}

internal sealed class ManifestComponent
{
    /// <summary>Path relative to the .NET root, '/'-separated, e.g. <c>shared/Microsoft.NETCore.App/9.0.11</c>.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>True when dotvm created this component (or another dotvm install already owned it).</summary>
    public bool Added { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SdkManifest))]
internal sealed partial class ManifestJsonContext : JsonSerializerContext;

internal sealed class ManifestStore
{
    private readonly string _dir;

    public ManifestStore(string root) => _dir = System.IO.Path.Combine(root, ".dotvm", "sdks");

    public string PathFor(SdkVersion version) => System.IO.Path.Combine(_dir, version + ".json");

    public bool Exists(SdkVersion version) => File.Exists(PathFor(version));

    public SdkManifest? Load(SdkVersion version)
    {
        var path = PathFor(version);
        return File.Exists(path) ? Read(path) : null;
    }

    public IReadOnlyList<SdkManifest> LoadAll()
    {
        if (!Directory.Exists(_dir))
        {
            return [];
        }

        return Directory.EnumerateFiles(_dir, "*.json").Select(Read).ToList();
    }

    public void Save(SdkManifest manifest)
    {
        Directory.CreateDirectory(_dir);
        var path = PathFor(SdkVersion.Parse(manifest.Version));
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(manifest, ManifestJsonContext.Default.SdkManifest));
        File.Move(temp, path, overwrite: true);
    }

    public void Delete(SdkVersion version) => File.Delete(PathFor(version));

    private static SdkManifest Read(string path)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), ManifestJsonContext.Default.SdkManifest)
                   ?? throw new DotVmException($"dotvm install record {path} is empty.");
        }
        catch (JsonException ex)
        {
            throw new DotVmException($"dotvm install record {path} is corrupt: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Groups a file path (relative to the root) into the component that owns it:
    /// <c>sdk/&lt;v&gt;</c>, <c>templates/&lt;v&gt;</c>, <c>shared/&lt;fw&gt;/&lt;v&gt;</c>, <c>packs/&lt;pack&gt;/&lt;v&gt;</c>,
    /// <c>host/fxr/&lt;v&gt;</c>, <c>sdk-manifests/&lt;band&gt;/&lt;id&gt;/&lt;v&gt;</c>, otherwise the top-level entry.
    /// </summary>
    public static string ComponentOf(string relativePath)
    {
        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var depth = segments[0] switch
        {
            "sdk" or "templates" => 2,
            "shared" or "packs" or "host" => 3,
            "sdk-manifests" => 4,
            _ => 1,
        };
        return string.Join('/', segments.Take(Math.Min(depth, segments.Length)));
    }
}

using System.Security.Cryptography;

namespace DotVm.Core;

public interface IFileDownloader
{
    /// <summary>Downloads <paramref name="url"/> to <paramref name="destinationPath"/>.</summary>
    Task DownloadAsync(Uri url, string destinationPath, IProgress<string>? log, CancellationToken cancellationToken);
}

public sealed class HttpFileDownloader : IFileDownloader
{
    private readonly HttpClient _http;

    public HttpFileDownloader(HttpClient http) => _http = http;

    public async Task DownloadAsync(Uri url, string destinationPath, IProgress<string>? log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long done = 0;
            var lastReported = -1;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                done += read;
                if (total is > 0)
                {
                    var percent = (int)(done * 100 / total.Value);
                    if (percent / 10 != lastReported / 10)
                    {
                        lastReported = percent;
                        log?.Report($"  {percent,3}%  ({done / 1048576} / {total.Value / 1048576} MB)");
                    }
                }
            }
        }
        catch (HttpRequestException ex)
        {
            throw new DotVmException($"Download of {url} failed: {ex.Message}", ex);
        }
    }
}

public static class Downloads
{
    /// <summary>Only HTTPS downloads are allowed.</summary>
    public static Uri RequireHttps(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new DotVmException($"Refusing to download from non-HTTPS URL '{url}'.", ExitCodes.VerificationFailed);
        }

        return uri;
    }

    public static async Task<string> ComputeSha512Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA512.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Throws (and deletes the file) if its SHA-512 doesn't match <paramref name="expectedHex"/>.</summary>
    public static async Task VerifySha512Async(string path, string expectedHex, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedHex);
        var actual = await ComputeSha512Async(path, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actual, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new DotVmException(
                $"SHA-512 mismatch for {Path.GetFileName(path)}: the download is corrupt or has been tampered with. Nothing was installed.",
                ExitCodes.VerificationFailed);
        }
    }

    /// <summary>Downloads to a fresh temp directory, verifies the hash and returns the file path.</summary>
    public static async Task<string> DownloadVerifiedAsync(
        IFileDownloader downloader,
        Metadata.ReleaseFile file,
        string tempDirectory,
        IProgress<string>? log,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(file);
        var uri = RequireHttps(file.Url);
        var fileName = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrEmpty(fileName) || fileName.Contains("..", StringComparison.Ordinal))
        {
            fileName = file.Name;
        }

        var path = Path.Combine(tempDirectory, fileName);
        log?.Report($"Downloading {uri}");
        await downloader.DownloadAsync(uri, path, log, cancellationToken).ConfigureAwait(false);
        log?.Report("Verifying SHA-512...");
        await VerifySha512Async(path, file.Hash ?? string.Empty, cancellationToken).ConfigureAwait(false);
        return path;
    }
}

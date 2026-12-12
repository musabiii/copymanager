using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CopyManager;

internal sealed record AvailableUpdate(Version Version, Uri Destination);

internal sealed class UpdateService(HttpClient client)
{
    private const int ManifestLimit = 16 * 1024;
    internal static Version InstalledVersion { get; } =
        Version.Parse(typeof(UpdateService).Assembly.GetName().Version!.ToString(3));

    internal static Uri? GetSource(string settingsDirectory, string applicationDirectory)
    {
        var userSource = Path.Combine(settingsDirectory, "update-source.txt");
        var installedSource = Path.Combine(applicationDirectory, "update-source.txt");
        var sourceFile = File.Exists(userSource) ? userSource : File.Exists(installedSource) ? installedSource : null;
        if (sourceFile is not null)
        {
            if (new FileInfo(sourceFile).Length > ManifestLimit ||
                !Uri.TryCreate(File.ReadAllText(sourceFile).Trim(), UriKind.Absolute, out var source) ||
                !IsAllowedSource(source))
                throw new FormatException("Invalid update source.");
            return source;
        }

        var localManifest = Path.Combine(applicationDirectory, "release.json");
        return File.Exists(localManifest) ? new Uri(localManifest) : null;
    }

    internal async Task<AvailableUpdate?> CheckAsync(Uri source, Version installed, CancellationToken cancellationToken)
    {
        if (!IsAllowedSource(source))
            throw new FormatException("Invalid update source.");

        if (source.IsFile)
        {
            await using var file = new FileStream(source.LocalPath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            return await ReadManifest(file, source, installed, cancellationToken);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new FormatException("Update source redirected to an insecure address.");
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await ReadManifest(body, source, installed, cancellationToken);
    }

    private static async Task<AvailableUpdate?> ReadManifest(Stream stream, Uri source, Version installed,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[ManifestLimit + 1];
        var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
        if (count > ManifestLimit)
            throw new FormatException("Update manifest is too large.");

        var offset = buffer.AsSpan(0, count).StartsWith("\uFEFF"u8) ? 3 : 0;
        using var manifest = JsonDocument.Parse(buffer.AsMemory(offset, count - offset));
        if (manifest.RootElement.ValueKind != JsonValueKind.Object ||
            !manifest.RootElement.TryGetProperty("version", out var versionValue) ||
            versionValue.ValueKind != JsonValueKind.String ||
            !Version.TryParse(versionValue.GetString(), out var version) || version.Build < 0 || version.Revision >= 0)
            throw new FormatException("Invalid release version.");
        if (version <= installed)
            return null;

        if (manifest.RootElement.TryGetProperty("releasePage", out var page) &&
            page.ValueKind == JsonValueKind.String &&
            Uri.TryCreate(page.GetString(), UriKind.Absolute, out var releasePage) &&
            releasePage.Scheme == Uri.UriSchemeHttps)
            return new AvailableUpdate(version, releasePage);
        if (source.IsFile)
            return new AvailableUpdate(version, new Uri(Path.GetDirectoryName(source.LocalPath)!));

        throw new FormatException("Missing HTTPS release page.");
    }

    private static bool IsAllowedSource(Uri source) =>
        source.Scheme == Uri.UriSchemeHttps || (source.IsFile && !source.IsUnc);
}

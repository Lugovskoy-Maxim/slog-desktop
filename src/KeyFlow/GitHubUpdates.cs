using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace KeyFlow;

internal enum UpdatePlatform { WindowsX64, MacAppleSilicon, MacIntel }

internal sealed record UpdatePackage(string Name, long Size, string Sha256, Uri Url);
internal sealed record SlogRelease(Version Version, Uri Page, UpdatePackage? Package);

internal sealed class GitHubUpdates(HttpClient? client = null)
{
    public const string Repository = "https://github.com/Lugovskoy-Maxim/slog-desktop";
    private static readonly Uri LatestRelease = new("https://api.github.com/repos/Lugovskoy-Maxim/slog-desktop/releases/latest");
    private const int MaxReleaseSize = 1024 * 1024;
    private const int MaxPackageSize = 200 * 1024 * 1024;
    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly HttpClient client = client ?? SharedClient;

    public static Version CurrentVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version!;
            return new Version(version.Major, version.Minor, version.Build);
        }
    }

    public async Task<SlogRelease?> CheckAsync(Version current, UpdatePlatform platform, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = Request(LatestRelease, "application/vnd.github+json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var json = new MemoryStream();
        await TransferAsync(content, json, MaxReleaseSize, null, deadline.Token).ConfigureAwait(false);
        var release = JsonSerializer.Deserialize<ReleaseData>(json.GetBuffer().AsSpan(0, (int)json.Length));
        if (release?.Tag is not { } tag || release.Draft || release.Prerelease ||
            !tag.StartsWith('v') || !Version.TryParse(tag[1..], out Version? version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}" || version <= current) return null;

        string expectedName = platform switch
        {
            UpdatePlatform.WindowsX64 => $"Slog-Setup-{version}-x64.msi",
            UpdatePlatform.MacAppleSilicon => $"Slog-{version}-macOS-AppleSilicon.zip",
            UpdatePlatform.MacIntel => $"Slog-{version}-macOS-Intel.zip",
            _ => throw new ArgumentOutOfRangeException(nameof(platform))
        };
        string originalName = platform switch
        {
            UpdatePlatform.WindowsX64 => "Slog-Setup-x64.msi",
            UpdatePlatform.MacAppleSilicon => "Slog-macOS-AppleSilicon.zip",
            _ => "Slog-macOS-Intel.zip"
        };

        var asset = release.Assets?.FirstOrDefault(item => item.Name == expectedName) ??
            release.Assets?.FirstOrDefault(item => item.Name == originalName);
        UpdatePackage? package = null;
        if (asset is { Name: { } name, Size: > 0 and <= MaxPackageSize, State: "uploaded", Digest: { Length: 71 } digest } &&
            digest.StartsWith("sha256:", StringComparison.Ordinal) && digest[7..].All(Uri.IsHexDigit))
        {
            var url = new Uri($"{Repository}/releases/download/{tag}/{name}");
            if (string.Equals(asset.DownloadUrl, url.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                package = new UpdatePackage(name, asset.Size, digest[7..], url);
        }
        return new SlogRelease(version, new Uri($"{Repository}/releases/tag/{tag}"), package);
    }

    public async Task<string> DownloadAsync(UpdatePackage package, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (!package.Url.AbsoluteUri.StartsWith(Repository + "/releases/download/", StringComparison.Ordinal) ||
            package.Name != Path.GetFileName(package.Name) || package.Size is <= 0 or > MaxPackageSize)
            throw new InvalidDataException("Файл обновления не соответствует релизу Слога.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        using var response = await OpenPackageAsync(package.Url, deadline.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is { } length && length != package.Size)
            throw new InvalidDataException("Размер скачиваемого файла отличается от релиза GitHub.");

        var directory = Directory.CreateTempSubdirectory("Slog-update-");
        string partial = Path.Combine(directory.FullName, "payload.partial");
        string destination = Path.Combine(directory.FullName, package.Name);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long written;
            int lastPercent = -1;
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var incoming = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false))
            {
                written = await TransferAsync(incoming, file, package.Size, (buffer, count) =>
                {
                    hash.AppendData(buffer.Span);
                    int percent = (int)(count * 100 / package.Size);
                    if (lastPercent == percent) return;
                    lastPercent = percent;
                    progress?.Report(percent);
                }, deadline.Token).ConfigureAwait(false);
            }
            string actual = Convert.ToHexString(hash.GetHashAndReset());
            if (written != package.Size || !string.Equals(actual, package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма файла не совпадает с релизом GitHub.");
            File.Move(partial, destination);
            return destination;
        }
        catch
        {
            try { File.Delete(partial); directory.Delete(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private async Task<HttpResponseMessage> OpenPackageAsync(Uri url, CancellationToken cancellationToken)
    {
        for (int redirect = 0; redirect <= 4; redirect++)
        {
            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.Host is not ("github.com" or "release-assets.githubusercontent.com" or
                    "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                throw new InvalidDataException("GitHub перенаправил загрузку на неизвестный адрес.");

            using var request = Request(url, "application/octet-stream");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                    response.EnsureSuccessStatusCode();
                if (response.Headers.Location is not { } location) throw new InvalidDataException("GitHub вернул перенаправление без адреса.");
                url = new Uri(url, location);
            }
        }
        throw new InvalidDataException("Слишком много перенаправлений при загрузке релиза.");
    }

    private static HttpRequestMessage Request(Uri uri, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("SlogDesktop/" + CurrentVersion.ToString(3));
        request.Headers.Accept.ParseAdd(accept);
        return request;
    }

    private static async Task<long> TransferAsync(Stream source, Stream destination, long limit,
        Action<ReadOnlyMemory<byte>, long>? transferred, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long size = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
        {
            size += read;
            if (size > limit) throw new InvalidDataException("Файл превышает допустимый размер.");
            var content = buffer.AsMemory(0, read);
            await destination.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            transferred?.Invoke(content, size);
        }
        return size;
    }

    private sealed record ReleaseData(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease,
        [property: JsonPropertyName("assets")] AssetData[]? Assets);

    private sealed record AssetData(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("digest")] string? Digest,
        [property: JsonPropertyName("state")] string? State,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl);
}

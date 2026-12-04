#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KeyFlow;

internal static class UpdateVerification
{
    public static async Task<int> VerifyAsync(string report)
    {
        var checks = new List<string>();
        byte[] bytes = "Slog update verification fixture"u8.ToArray();
        using var transport = new FakeGitHub(bytes);
        using var client = new HttpClient(transport);
        var feed = new GitHubUpdates(client);
        Version previous = new(2, 1, 0);
        var release = await feed.CheckAsync(previous, UpdatePlatform.WindowsX64, CancellationToken.None);
        Check(release?.Package?.Name == "Slog-Setup-2.2.0-x64.msi", "new Windows release selected");
        var mac = await feed.CheckAsync(previous, UpdatePlatform.MacAppleSilicon, CancellationToken.None);
        Check(mac?.Package?.Name == "Slog-2.2.0-macOS-AppleSilicon.zip", "native Mac release selected");
        Check(await feed.CheckAsync(new Version(2, 2, 0), UpdatePlatform.WindowsX64, CancellationToken.None) is null,
            "equal version skipped");
        Check(await feed.CheckAsync(new Version(3, 0, 0), UpdatePlatform.WindowsX64, CancellationToken.None) is null,
            "downgrade skipped");
        transport.Prerelease = true;
        Check(await feed.CheckAsync(previous, UpdatePlatform.WindowsX64, CancellationToken.None) is null,
            "prerelease skipped");
        transport.Prerelease = false;
        transport.AlternativeUrl = true;
        Check((await feed.CheckAsync(previous, UpdatePlatform.WindowsX64, CancellationToken.None))?.Package is null,
            "foreign download URL ignored");

        if (release?.Package is { } package)
        {
            string path = await feed.DownloadAsync(package, null, CancellationToken.None);
            Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes), "matching package downloaded over approved redirect");
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);

            transport.Tamper = true;
            Check(await RejectedAsync(() => feed.DownloadAsync(package, null, CancellationToken.None)), "tampered bytes rejected");
            transport.Tamper = false;
            transport.ForeignRedirect = true;
            Check(await RejectedAsync(() => feed.DownloadAsync(package, null, CancellationToken.None)), "foreign redirect rejected");
        }
        File.WriteAllLines(report, checks);
        return checks.Exists(line => line.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;

        void Check(bool passed, string name) => checks.Add((passed ? "PASS " : "FAIL ") + name);
    }

    public static async Task<int> VerifyLiveUpgradeAsync(string report)
    {
        var lines = new List<string>();
        try
        {
            var feed = new GitHubUpdates();
            var release = await feed.CheckAsync(new Version(2, 1, 0), UpdatePlatform.WindowsX64, CancellationToken.None);
            if (release?.Version != GitHubUpdates.CurrentVersion || release.Package is not { } package)
                throw new InvalidDataException("The public test release did not match the running verification build.");
            lines.Add($"PASS public release {release.Version} matched the Windows platform");
            string path = await feed.DownloadAsync(package, null, CancellationToken.None);
            lines.Add($"PASS downloaded {new FileInfo(path).Length} bytes with the GitHub SHA-256 digest");
            using (var installer = WindowsUpdateInstaller.Start(path, release.Version))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                await installer.WaitForExitAsync(timeout.Token);
                if (installer.ExitCode != 0) throw new InvalidDataException($"Windows Installer returned {installer.ExitCode}.");
            }
            lines.Add("PASS verified MSI product and version and installed it through the in-app update command");
            File.WriteAllLines(report, lines);
            return 0;
        }
        catch (Exception error)
        {
            lines.Add("FAIL " + error.Message);
            File.WriteAllLines(report, lines);
            return 1;
        }
    }

    private static async Task<bool> RejectedAsync(Func<Task<string>> attempt)
    {
        try { await attempt(); return false; }
        catch (InvalidDataException) { return true; }
    }

    private sealed class FakeGitHub(byte[] bytes) : HttpMessageHandler
    {
        public bool Prerelease { get; set; }
        public bool AlternativeUrl { get; set; }
        public bool Tamper { get; set; }
        public bool ForeignRedirect { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com")
            {
                string body = JsonSerializer.Serialize(new
                {
                    tag_name = "v2.2.0", draft = false, prerelease = Prerelease,
                    assets = new[] { Asset("Slog-Setup-2.2.0-x64.msi"), Asset("Slog-2.2.0-macOS-AppleSilicon.zip") }
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            }
            if (uri.Host == "github.com")
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri(ForeignRedirect ? "https://example.com/package" : "https://release-assets.githubusercontent.com/package");
                return Task.FromResult(response);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Tamper ? Encoding.UTF8.GetBytes(new string('x', bytes.Length)) : bytes)
            });
        }

        private object Asset(string name) => new
        {
            name, size = bytes.Length, state = "uploaded", digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)),
            browser_download_url = (AlternativeUrl ? "https://example.com" : GitHubUpdates.Repository) + "/releases/download/v2.2.0/" + name
        };
    }
}
#endif

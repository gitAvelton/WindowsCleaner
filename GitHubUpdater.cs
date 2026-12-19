using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsCleaner
{
    public class UpdateInfo
    {
        public bool IsUpdateAvailable { get; set; }
        public string LatestVersion { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public string HtmlUrl { get; set; } = string.Empty;
    }

    public static class GitHubUpdater
    {
        private const string Owner = "gitAvelton";
        private const string Repo = "WindowsCleaner";

        /// <summary>Für die kurze API-Abfrage: nie lange hängen.</summary>
        private static readonly HttpClient _apiClient = CreateClient(TimeSpan.FromSeconds(10));

        /// <summary>Für den Download: kein Gesamt-Timeout (große Datei), stattdessen Timeout pro Lesevorgang.</summary>
        private static readonly HttpClient _downloadClient = CreateClient(Timeout.InfiniteTimeSpan);

        private static readonly TimeSpan ReadStallTimeout = TimeSpan.FromSeconds(30);

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var client = new HttpClient { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WindowsCleaner-App");
            return client;
        }

        public static Version GetCurrentVersion()
        {
            return Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
        }

        private static Version Normalize(Version version) => new(
            version.Major,
            version.Minor,
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));

        /// <summary>
        /// Wählt aus den Release-Assets die Installations-.exe passend zur
        /// CPU-Architektur. Bevorzugt "Setup"-Assets und schließt Deinstallierer aus.
        /// </summary>
        private static bool TryPickInstallerAsset(JsonElement assets, out string downloadUrl)
        {
            downloadUrl = string.Empty;
            if (assets.ValueKind != JsonValueKind.Array)
                return false;

            string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
            {
                System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
                System.Runtime.InteropServices.Architecture.X86 => "x86",
                _ => "x64"
            };

            string? best = null;
            int bestScore = int.MinValue;

            foreach (JsonElement asset in assets.EnumerateArray())
            {
                if (!asset.TryGetProperty("name", out var nameProp) ||
                    !asset.TryGetProperty("browser_download_url", out var urlProp))
                    continue;

                string assetName = nameProp.GetString() ?? "";
                string url = urlProp.GetString() ?? "";
                if (!assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !IsTrustedDownloadUrl(url))
                    continue;
                if (assetName.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
                    assetName.Contains("deinstall", StringComparison.OrdinalIgnoreCase))
                    continue;

                int score = 0;
                if (assetName.Contains("setup", StringComparison.OrdinalIgnoreCase))
                    score += 10;
                if (assetName.Contains(arch, StringComparison.OrdinalIgnoreCase) ||
                    (arch == "x64" && assetName.Contains("amd64", StringComparison.OrdinalIgnoreCase)))
                    score += 5;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = url;
                }
            }

            if (!string.IsNullOrEmpty(best))
            {
                downloadUrl = best;
                return true;
            }
            return false;
        }

        /// <summary>Nur HTTPS-Downloads direkt von GitHub zulassen.</summary>
        private static bool IsTrustedDownloadUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

        public static async Task<UpdateInfo> CheckForUpdatesAsync()
        {
            var result = new UpdateInfo();
            try
            {
                string apiUrl = $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
                string json = await _apiClient.GetStringAsync(apiUrl);

                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;

                string tagName = root.TryGetProperty("tag_name", out var tag) ? tag.GetString() ?? "" : "";
                string cleanVersionStr = tagName.TrimStart('v', 'V');

                if (Version.TryParse(cleanVersionStr, out Version? latestVersion))
                {
                    Version normalizedCurrent = Normalize(GetCurrentVersion());
                    Version normalizedLatest = Normalize(latestVersion);

                    if (normalizedLatest > normalizedCurrent &&
                        root.TryGetProperty("assets", out JsonElement assets) &&
                        TryPickInstallerAsset(assets, out string downloadUrl))
                    {
                        result.IsUpdateAvailable = true;
                        result.LatestVersion = tagName;
                        result.DownloadUrl = downloadUrl;
                        result.HtmlUrl = root.TryGetProperty("html_url", out var htmlUrl) ? htmlUrl.GetString() ?? "" : "";
                    }
                }
            }
            catch (Exception ex)
            {
                // Bei fehlender Internetverbindung still fehlschlagen.
                Debug.WriteLine($"Update-Prüfung fehlgeschlagen: {ex.Message}");
            }
            return result;
        }

        public static async Task DownloadAndInstallUpdateAsync(string downloadUrl, IProgress<double>? progress = null)
        {
            if (!IsTrustedDownloadUrl(downloadUrl))
                throw new InvalidOperationException("Ungültige Download-Adresse.");

            // Eindeutiger Dateiname: ein noch laufender alter Installer blockiert sonst die Datei.
            string tempInstallerPath = Path.Combine(Path.GetTempPath(), $"WindowsCleaner-Setup-{Guid.NewGuid():N}.exe");

            try
            {
                using (var response = await _downloadClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();

                    long totalBytes = response.Content.Headers.ContentLength ?? -1L;
                    using var contentStream = await response.Content.ReadAsStreamAsync();
                    using var fileStream = new FileStream(tempInstallerPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                    var buffer = new byte[81920];
                    long totalBytesRead = 0L;

                    while (true)
                    {
                        // Bricht ab, wenn 30 s lang keine Daten mehr ankommen.
                        using var stallCts = new CancellationTokenSource(ReadStallTimeout);
                        int bytesRead = await contentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), stallCts.Token);
                        if (bytesRead == 0)
                            break;

                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead));
                        totalBytesRead += bytesRead;

                        if (totalBytes > 0)
                            progress?.Report((double)totalBytesRead / totalBytes * 100.0);
                    }

                    if (totalBytes > 0 && totalBytesRead != totalBytes)
                        throw new IOException("Download unvollständig.");
                }
            }
            catch
            {
                try { if (File.Exists(tempInstallerPath)) File.Delete(tempInstallerPath); } catch { }
                throw;
            }

            progress?.Report(100.0);

            Process.Start(new ProcessStartInfo
            {
                FileName = tempInstallerPath,
                Arguments = "/SILENT /SUPPRESSMSGBOXES /CLOSEAPPLICATIONS",
                UseShellExecute = true
            });

            Environment.Exit(0);
        }
    }
}

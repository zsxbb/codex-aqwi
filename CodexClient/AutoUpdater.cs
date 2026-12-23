using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace CodexClient;

internal sealed record UpdateInfo(
    Version LatestVersion,
    string TagName,
    string DownloadUrl,
    string AssetName,
    string ReleasePageUrl,
    string ReleaseNotes);

internal static class AutoUpdater
{
    private const string RepoOwner = "zsxbb";
    private const string RepoName = "codex-aqwi";
    private const string LatestReleaseApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    static AutoUpdater()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"CodexInfinity/{CurrentVersion}");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? new Version(0, 3, 1) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static async Task<UpdateInfo> CheckForUpdateAsync()
    {
        using var resp = await Http.GetAsync(LatestReleaseApi);
        if (!resp.IsSuccessStatusCode) return null;

        await using var stream = await resp.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        var root = doc.RootElement;

        if (!root.TryGetProperty("tag_name", out var tagProp)) return null;
        string tag = tagProp.GetString() ?? "";
        string clean = tag.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash > 0) clean = clean[..dash];

        if (!Version.TryParse(clean, out var latest)) return null;
        if (latest <= CurrentVersion) return null;

        string htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? "" : "";
        string notes = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";

        string zipUrl = "";
        string zipName = "";
        string exeUrl = "";
        string exeName = "";

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                string url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";

                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    name.Contains("Codex-Infinity", StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = url;
                    zipName = name;
                }
                else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                         (name.Contains("CodexClient", StringComparison.OrdinalIgnoreCase) ||
                          name.Contains("CodexInfinity", StringComparison.OrdinalIgnoreCase)))
                {
                    exeUrl = url;
                    exeName = name;
                }
            }
        }

        string downloadUrl = !string.IsNullOrEmpty(zipUrl) ? zipUrl : exeUrl;
        string assetName = !string.IsNullOrEmpty(zipName) ? zipName : exeName;
        return new UpdateInfo(latest, tag, downloadUrl, assetName, htmlUrl, notes);
    }

    public static async Task DownloadAndApplyUpdateAsync(UpdateInfo info)
    {
        if (string.IsNullOrEmpty(info.DownloadUrl))
        {
            if (!string.IsNullOrEmpty(info.ReleasePageUrl))
                Process.Start(new ProcessStartInfo(info.ReleasePageUrl) { UseShellExecute = true });
            return;
        }

        string currentExe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
        {
            if (!string.IsNullOrEmpty(info.ReleasePageUrl))
                Process.Start(new ProcessStartInfo(info.ReleasePageUrl) { UseShellExecute = true });
            return;
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"codex_update_{info.LatestVersion}");
        string tempExe = Path.Combine(Path.GetTempPath(), $"CodexClient_{info.LatestVersion}.exe");
        string tempBat = Path.Combine(Path.GetTempPath(), "codex_apply_update.cmd");

        AppLogger.Info($"Downloading update {info.TagName} ({info.AssetName})");
        byte[] data = await Http.GetByteArrayAsync(info.DownloadUrl);

        if (info.AssetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            Directory.CreateDirectory(tempRoot);

            string tempZip = Path.Combine(tempRoot, info.AssetName);
            await File.WriteAllBytesAsync(tempZip, data);
            ZipFile.ExtractToDirectory(tempZip, tempRoot, overwriteFiles: true);

            string extractedExe = Path.Combine(tempRoot, "CodexClient.exe");
            string extractedSha = Path.Combine(tempRoot, "CodexClient.exe.sha256");

            if (!File.Exists(extractedExe))
                throw new FileNotFoundException("CodexClient.exe was not found inside the downloaded update package.");

            if (File.Exists(extractedSha))
            {
                string expectedLine = (await File.ReadAllTextAsync(extractedSha)).Trim();
                string expectedHash = expectedLine.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant();
                byte[] exeBytes = await File.ReadAllBytesAsync(extractedExe);
                string actualHash = Convert.ToHexString(SHA256.HashData(exeBytes)).ToLowerInvariant();

                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.Error($"Update checksum mismatch. Expected={expectedHash}, Actual={actualHash}");
                    throw new InvalidDataException("Downloaded update failed SHA-256 integrity verification.");
                }
                AppLogger.Info($"Update SHA-256 verified: {actualHash}");
            }

            File.Copy(extractedExe, tempExe, overwrite: true);
            try { Directory.Delete(tempRoot, true); } catch { }
        }
        else
        {
            await File.WriteAllBytesAsync(tempExe, data);
        }

        int pid = Environment.ProcessId;
        string script =
            "@echo off\r\n" +
            $"set PID={pid}\r\n" +
            ":wait\r\n" +
            "tasklist /FI \"PID eq %PID%\" 2>NUL | find /I \"%PID%\" >NUL\r\n" +
            "if not errorlevel 1 (\r\n" +
            "  timeout /t 1 /nobreak >NUL\r\n" +
            "  goto wait\r\n" +
            ")\r\n" +
            $"copy /Y \"{tempExe}\" \"{currentExe}\" >NUL\r\n" +
            $"start \"\" \"{currentExe}\"\r\n" +
            $"del /F /Q \"{tempExe}\" >NUL 2>&1\r\n" +
            "(goto) 2>nul & del \"%~f0\"\r\n";

        await File.WriteAllTextAsync(tempBat, script);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{tempBat}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }
}

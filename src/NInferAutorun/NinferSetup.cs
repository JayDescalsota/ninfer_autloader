using System.IO.Compression;
using System.Text.Json;

namespace NInferAutorun;

/// <summary>
/// Installs NInfer on first run: downloads the latest Windows release zip from
/// GitHub and unpacks it into the configured root (existing models / runners
/// are left untouched).
/// </summary>
public static class NinferSetup
{
    public const string DefaultRepoUrl = "https://github.com/ashalliants/ninfer-3090";

    public static bool IsInstalled(string root) =>
        File.Exists(Path.Combine(root, "ninfer-serve.exe")) && File.Exists(Path.Combine(root, "run.bat"));

    public static async Task<bool> EnsureInstalledAsync(string root, Action<string> log, bool force = false, string repoUrl = DefaultRepoUrl)
    {
        if (!force && IsInstalled(root))
        {
            log($"NInfer found in {root}.");
            return true;
        }
        log($"NInfer {(force ? "update requested" : "not found")} in {root} — downloading latest release from GitHub...");
        try
        {
            var (owner, repo) = ParseRepo(repoUrl);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NInferAutorun");

            using var latest = await http.GetAsync($"https://api.github.com/repos/{owner}/{repo}/releases/latest");
            latest.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await latest.Content.ReadAsStringAsync());
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            string? zipUrl = null;
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (name.Contains("windows-x64", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = asset.GetProperty("browser_download_url").GetString();
                    break;
                }
            }
            if (zipUrl == null) { log("No windows-x64 zip asset found in latest release."); return false; }
            log($"Latest release: {tag}");

            var tmp = Path.Combine(Path.GetTempPath(), "ninfer-autorun");
            Directory.CreateDirectory(tmp);
            var zipPath = Path.Combine(tmp, $"ninfer-{tag}.zip");
            var extractDir = Path.Combine(tmp, "extract");
            if (Directory.Exists(extractDir)) Directory.Delete(extractDir, recursive: true);
            Directory.CreateDirectory(extractDir);

            using (var response = await http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? 0;
                await using var input = await response.Content.ReadAsStreamAsync();
                await using var output = File.Create(zipPath);
                var buffer = new byte[1024 * 1024];
                long downloaded = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer);
                    if (read == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    downloaded += read;
                    if (total > 0 && downloaded % (100L * 1024 * 1024) < read)
                        log($"Downloading NInfer {tag}: {downloaded / (1024 * 1024)} / {total / (1024 * 1024)} MB...");
                }
            }

            ZipFile.ExtractToDirectory(zipPath, extractDir);
            var srcDir = ResolveSourceDir(extractDir);
            Directory.CreateDirectory(root);
            CopyPreservingUserData(srcDir, root);
            EnsureStopScript(root);
            try { File.Delete(zipPath); Directory.Delete(extractDir, recursive: true); } catch { }
            if (!IsInstalled(root)) { log("Download finished but ninfer-serve.exe / run.bat are still missing."); return false; }
            log($"NInfer {tag} installed in {root}.");
            return true;
        }
        catch (Exception ex)
        {
            log($"NInfer download failed: {ex.Message}");
            return false;
        }
    }

    private static (string Owner, string Repo) ParseRepo(string url)
    {
        var u = (url ?? "").Trim().TrimEnd('/');
        if (u.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            var parts = u["https://github.com/".Length..].Split('/');
            if (parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0) return (parts[0], parts[1]);
        }
        return ("ashalliants", "ninfer-3090");
    }

    /// <summary>The zip is flat in practice; tolerate a single wrapper folder.</summary>
    private static string ResolveSourceDir(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, "ninfer-serve.exe"))) return extractDir;
        var subs = Directory.GetDirectories(extractDir);
        if (subs.Length == 1 && File.Exists(Path.Combine(subs[0], "ninfer-serve.exe"))) return subs[0];
        return extractDir;
    }

    /// <summary>
    /// The release zip has no stop-ninfer-on-port.ps1 (it's a local helper the
    /// generated runners call). Ship one embedded and drop it in if missing.
    /// </summary>
    private static void EnsureStopScript(string root)
    {
        var dest = Path.Combine(root, "stop-ninfer-on-port.ps1");
        if (File.Exists(dest)) return;
        using var stream = typeof(NinferSetup).Assembly.GetManifestResourceStream("NInferAutorun.stop-ninfer-on-port.ps1");
        if (stream == null) return;
        using var writer = File.Create(dest);
        stream.CopyTo(writer);
    }

    /// <summary>Copy everything except the user's own data folders.</summary>
    private static void CopyPreservingUserData(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.GetFiles(srcDir))
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.GetDirectories(srcDir))
        {
            var name = Path.GetFileName(sub);
            if (name.Equals("models", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("autorun", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("autorun-runners", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("ctx-store", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyPreservingUserData(sub, Path.Combine(dstDir, name));
        }
    }
}

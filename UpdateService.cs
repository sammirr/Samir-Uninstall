using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace SamirUninstaller.Services;

public record UpdateInfo(Version Version, string VersionText, string DownloadUrl, string Notes);

/// <summary>
/// Checks GitHub Releases for a newer version and replaces the running exe.
/// The repository (owner/name) is embedded at build time by build.ps1.
/// </summary>
public static class UpdateService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("SamirUninstaller-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>"owner/repo", or null if this build was not made on GitHub.</summary>
    public static string? Repo
    {
        get
        {
            var value = Assembly.GetExecutingAssembly()
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "UpdateRepo")?.Value;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }

    public static Version CurrentVersion => Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));

    public static string CurrentVersionText => ToText(CurrentVersion);

    /// <summary>Returns update info if a newer release exists, otherwise null.</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        var repo = Repo ?? throw new InvalidOperationException(Loc.T("UpdNoRepo"));

        string json;
        try
        {
            json = await Http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(Loc.T("UpdNoRelease"));
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return null;
        latest = Normalize(latest);

        if (latest <= CurrentVersion) return null;

        // Prefer the Setup exe; fall back to any exe
        string? url = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            var u = asset.GetProperty("browser_download_url").GetString();
            if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase)) { url = u; break; }
            url ??= u;
        }
        if (url == null) throw new InvalidOperationException(Loc.T("UpdNoExe"));

        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateInfo(latest, ToText(latest), url, notes);
    }

    /// <summary>Downloads the new exe, swaps it in place of the running one and restarts.</summary>
    public static async Task DownloadAndInstallAsync(UpdateInfo info, IProgress<int>? progress = null)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "SamirUninstaller-update");
        Directory.CreateDirectory(tempDir);
        var tempFile = Path.Combine(tempDir, $"SamirUninstaller-{info.VersionText}.exe");

        // 1) Download
        using (var response = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? -1;

            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = File.Create(tempFile);

            var buffer = new byte[81920];
            long done = 0;
            int read, lastPercent = -1;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                if (total > 0)
                {
                    int percent = (int)(done * 100 / total);
                    if (percent != lastPercent) { progress?.Report(percent); lastPercent = percent; }
                }
            }
        }

        // 2) Sanity check: a Windows exe starts with "MZ"
        using (var fs = File.OpenRead(tempFile))
        {
            if (fs.Length < 1024 || fs.ReadByte() != 'M' || fs.ReadByte() != 'Z')
                throw new InvalidOperationException(Loc.T("UpdBadFile"));
        }

        // 3a) Setup exe: run it silently — it closes this app, installs and restarts it
        if (info.DownloadUrl.Contains("Setup", StringComparison.OrdinalIgnoreCase))
        {
            Logger.Info($"Running setup {CurrentVersionText} → {info.VersionText}");
            Process.Start(new ProcessStartInfo(tempFile, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-")
            {
                UseShellExecute = true
            });
            System.Windows.Application.Current.Shutdown();
            return;
        }

        // 3b) Portable exe: a running exe can be renamed (but not overwritten) on Windows
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("ProcessPath is unknown");
        var old = exe + ".old";
        if (File.Exists(old)) File.Delete(old);

        File.Move(exe, old);
        try
        {
            File.Move(tempFile, exe);
        }
        catch
        {
            File.Move(old, exe); // roll back
            throw;
        }

        Logger.Info($"Updated {CurrentVersionText} → {info.VersionText}");

        // 4) Restart
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        System.Windows.Application.Current.Shutdown();
    }

    /// <summary>Deletes the previous version left behind by an update.</summary>
    public static void CleanupOldVersion()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        var old = exe + ".old";
        if (!File.Exists(old)) return;

        Task.Run(async () =>
        {
            // The old process may still be closing — retry for a few seconds
            for (int i = 0; i < 10; i++)
            {
                try { File.Delete(old); return; }
                catch { await Task.Delay(1000); }
            }
        });
    }

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static string ToText(Version v) =>
        v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
}

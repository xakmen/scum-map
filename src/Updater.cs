using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ScumMap;

/// <summary>
/// Updates the program from the latest GitHub release of its repository. It only
/// looks for a newer version on its own; downloading and installing wait for a click.
/// The release must carry an asset named "*-update.zip" with the program files, and
/// may carry "*-update.zip.sha256" with its checksum.
/// </summary>
public sealed class Updater
{
    private static readonly HttpClient Http = CreateClient();
    private readonly Config cfg;
    private string? downloadUrl, checksumUrl;

    public Updater(Config cfg) => this.cfg = cfg;

    public static Version Current
    {
        get
        {
            Version v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    /// <summary>The repository built into this copy of the program ("owner/name"), if any.</summary>
    public static string BuiltInRepo =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateRepo")?.Value ?? "";

    public string Repo => string.IsNullOrWhiteSpace(cfg.UpdateRepo) ? BuiltInRepo : cfg.UpdateRepo.Trim();
    public Version? Latest { get; private set; }
    /// <summary>The latest release carries an update package this program can install.</summary>
    public bool PackageFound => downloadUrl is not null;
    public bool UpdateAvailable => Latest is not null && Latest > Current && PackageFound;
    public bool Busy { get; private set; }
    public string Status { get; private set; } = "";
    /// <summary>Raised on the calling (UI) thread whenever the status changes.</summary>
    public event Action? Changed;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ScumMap-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private void Report(string status, bool busy)
    {
        Status = status;
        Busy = busy;
        Changed?.Invoke();
    }

    public static bool IsValidRepo(string repo) => Regex.IsMatch(repo, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$");

    /// <summary>"v1.2.3" or "1.2" to a version; null when the tag is not a version.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        Match m = Regex.Match(tag, @"^v?(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    public async Task CheckAsync()
    {
        if (Busy) return;
        string repo = Repo;
        if (!IsValidRepo(repo))
        {
            Report("Репозиторій оновлень не задано", false);
            return;
        }

        Report("Перевіряю оновлення…", true);
        try
        {
            string json = await Http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
            using JsonDocument doc = JsonDocument.Parse(json);
            Latest = ParseTag(doc.RootElement.GetProperty("tag_name").GetString());
            downloadUrl = checksumUrl = null;

            // Only take files that really live under this repository's releases.
            string prefix = $"https://github.com/{repo}/releases/download/";
            foreach (JsonElement asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                string url = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith("-update.zip", StringComparison.OrdinalIgnoreCase)) downloadUrl = url;
                else if (name.EndsWith("-update.zip.sha256", StringComparison.OrdinalIgnoreCase)) checksumUrl = url;
            }

            Report(Latest is null ? "У релізі немає номера версії"
                : UpdateAvailable ? $"Доступна версія {Latest}"
                : Latest > Current ? $"Версія {Latest} без файлу оновлення"
                : $"Встановлено останню версію ({Current})", false);
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Report("Релізів ще немає", false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
                                      or System.Collections.Generic.KeyNotFoundException or InvalidOperationException)
        {
            Report("Не вдалося перевірити оновлення", false);
        }
    }

    /// <summary>Downloads the update, checks it, and hands over to a script that swaps the files once this process has exited.</summary>
    /// <returns>True when the caller should now close the program.</returns>
    public async Task<bool> DownloadAndApplyAsync(bool restart = true)
    {
        if (Busy || !UpdateAvailable) return false;
        Report($"Завантажую {Latest}…", true);
        string work = Path.Combine(Path.GetTempPath(), "ScumMapUpdate");
        try
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
            Directory.CreateDirectory(work);
            string zip = Path.Combine(work, "update.zip");
            await File.WriteAllBytesAsync(zip, await Http.GetByteArrayAsync(downloadUrl));

            if (checksumUrl is not null)
            {
                string expected = (await Http.GetStringAsync(checksumUrl)).Trim().Split(' ', '\t', '\n')[0];
                string actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zip)));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    Report("Оновлення пошкоджене: контрольна сума не збігається", false);
                    return false;
                }
            }

            string staging = Path.Combine(work, "files");
            Report("Встановлюю…", true);
            Apply(zip, staging, AppContext.BaseDirectory, restart);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException
                                      or InvalidDataException or UnauthorizedAccessException)
        {
            Report("Не вдалося встановити оновлення", false);
            return false;
        }
    }

    /// <summary>
    /// Unpacks the update and starts a script that waits for this process to end, copies the
    /// new files over the installation (leaving settings and map data alone) and optionally restarts.
    /// </summary>
    public static void Apply(string zipPath, string staging, string appDir, bool restart)
    {
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, staging); // refuses entries that would escape the folder
        if (!File.Exists(Path.Combine(staging, "ScumMap.exe")))
            throw new InvalidDataException("The update does not contain ScumMap.exe.");

        appDir = appDir.TrimEnd('\\');
        int pid = Environment.ProcessId;
        string script = Path.Combine(Path.GetDirectoryName(staging)!, "apply.cmd");
        File.WriteAllText(script, string.Join("\r\n",
            "@echo off",
            ":wait",
            $"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)",
            $"robocopy \"{staging}\" \"{appDir}\" /E /R:5 /W:1 /NFL /NDL /NJH /NJS >nul",
            restart ? $"start \"\" \"{appDir}\\ScumMap.exe\"" : "rem no restart",
            $"rmdir /s /q \"{staging}\"",
            "del \"%~f0\"",
            ""));

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        });
    }
}

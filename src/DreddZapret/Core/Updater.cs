using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DreddZapret.Core;

public sealed record ReleaseInfo(string Version, string ZipUrl, string PageUrl,
    string ExeUrl = "", string? ExeSha256 = null, long ExeSize = 0, string Notes = "");

/// <summary>Скачивание и обновление zapret из релизов GitHub.</summary>
public static class Updater
{
    public const string ZapretRepo = "Flowseal/zapret-discord-youtube";

    /// <summary>Репозиторий самого GUI для проверки его обновлений. Пусто — не проверяем.</summary>
    public const string AppRepo = "PiloTDredd/DreddZapret";

    /// <summary>Имя exe в релизах GUI — его же собирает GitHub Actions.</summary>
    public const string AppAssetName = "DreddZapret.exe";

    private const string IpsetUrl =
        "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/ipset-service.txt";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // таймауты ставим сами
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DreddZapret");
        return c;
    }

    private static async Task<string> GetStringAsync(string url, int timeoutSec = 20)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        try { return await Http.GetStringAsync(url, cts.Token); }
        catch (OperationCanceledException) { throw new TimeoutException($"{new Uri(url).Host} не ответил за {timeoutSec} с"); }
    }

    public static string? LocalVersion()
    {
        if (!File.Exists(Paths.ServiceBat)) return null;
        var m = Regex.Match(File.ReadAllText(Paths.ServiceBat), @"set ""LOCAL_VERSION=([^""]+)""");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    public static async Task<ReleaseInfo> GetLatestAsync(string repo)
    {
        var json = await GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest", 8);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var page = root.GetProperty("html_url").GetString() ?? "";
        var assets = root.GetProperty("assets").EnumerateArray().ToList();
        var zip = assets
            .Select(a => a.GetProperty("browser_download_url").GetString() ?? "")
            .FirstOrDefault(u => u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ?? "";

        string exeUrl = ""; string? sha = null; long size = 0;
        foreach (var a in assets)
        {
            if (!string.Equals(a.GetProperty("name").GetString(), AppAssetName, StringComparison.OrdinalIgnoreCase)) continue;
            exeUrl = a.GetProperty("browser_download_url").GetString() ?? "";
            size = a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
            // GitHub отдаёт "digest": "sha256:..." для файлов релиза
            if (a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String &&
                dg.GetString() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = d[7..].ToLowerInvariant();
        }
        var notes = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "";
        return new ReleaseInfo(tag.TrimStart('v', 'V'), zip, page, exeUrl, sha, size, notes);
    }

    /// <summary>Последний релиз zapret. Если API GitHub недоступен — версия из raw version.txt.</summary>
    public static async Task<ReleaseInfo> GetLatestZapretAsync()
    {
        try { return await GetLatestAsync(ZapretRepo); }
        catch
        {
            var v = (await GetStringAsync(
                "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/main/.service/version.txt")).Trim();
            return new ReleaseInfo(v,
                $"https://github.com/{ZapretRepo}/releases/download/{v}/zapret-discord-youtube-{v}.zip",
                $"https://github.com/{ZapretRepo}/releases/tag/{v}");
        }
    }

    // ---------- Самообновление GUI ----------

    public static string AppVersion =>
        typeof(Updater).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    /// <summary>
    /// Скачивает новый exe рядом с текущим, проверяет SHA-256, подменяет файл
    /// (запущенный exe в Windows можно переименовать) и возвращает путь к новому exe.
    /// </summary>
    public static async Task<string> DownloadSelfUpdateAsync(ReleaseInfo rel, IProgress<string>? status)
    {
        if (string.IsNullOrEmpty(rel.ExeUrl)) throw new Exception($"В релизе нет файла {AppAssetName}");
        var exe = Environment.ProcessPath ?? throw new Exception("Не удалось определить путь к программе");
        var dir = Path.GetDirectoryName(exe)!;
        var fresh = Path.Combine(dir, "DreddZapret.new.exe");
        var old = Path.Combine(dir, "DreddZapret.old.exe");

        await DownloadAsync(rel.ExeUrl, fresh, status);

        var info = new FileInfo(fresh);
        if (rel.ExeSize > 0 && info.Length != rel.ExeSize)
        {
            File.Delete(fresh);
            throw new IOException("Файл скачался не полностью");
        }
        if (rel.ExeSha256 != null)
        {
            await using var fs = File.OpenRead(fresh);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs)).ToLowerInvariant();
            if (hash != rel.ExeSha256)
            {
                fs.Close();
                File.Delete(fresh);
                throw new IOException("Контрольная сумма не совпала — обновление отменено");
            }
        }

        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try { File.Move(fresh, exe); }
        catch { File.Move(old, exe); throw; }
        return exe;
    }

    /// <summary>Убрать остаток прошлого обновления.</summary>
    public static void CleanupSelfUpdate()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        var old = Path.Combine(Path.GetDirectoryName(exe)!, "DreddZapret.old.exe");
        for (int i = 0; i < 10 && File.Exists(old); i++)
        {
            try { File.Delete(old); }
            catch { Thread.Sleep(300); }
        }
    }

    public static bool IsNewer(string remote, string? local)
    {
        if (local == null) return true;
        if (Version.TryParse(remote, out var r) && Version.TryParse(local, out var l)) return r > l;
        return !string.Equals(remote, local, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ставит релиз в Paths.CoreDir. Обход останавливает <paramref name="stopBypass"/> — когда новая версия уже
    /// скачана и распакована: сбой загрузки не должен оставить человека без обхода.
    /// Пользовательские списки и флаги настроек переносятся в новую версию.
    /// </summary>
    public static async Task InstallAsync(ReleaseInfo release, IProgress<string> log, IProgress<string>? status = null,
        Func<Task>? stopBypass = null)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "DreddZapret-dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var zipPath = Path.Combine(tmp, "zapret.zip");
            // архив тега (там есть bin, lists, lua) и zip из релиза — что первое ответит
            var urls = new[]
            {
                $"https://codeload.github.com/{ZapretRepo}/zip/refs/tags/{release.Version}", // самый шустрый
                release.ZipUrl,
                $"https://github.com/{ZapretRepo}/archive/refs/tags/{release.Version}.zip",
            }.Where(u => !string.IsNullOrEmpty(u)).Distinct().ToArray();

            Exception? last = null;
            foreach (var url in urls)
            {
                try
                {
                    log.Report($"Скачиваю zapret {release.Version}: {new Uri(url).Host}");
                    await DownloadAsync(url, zipPath, status);
                    last = null;
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    log.Report($"   не вышло: {ex.Message}");
                }
            }
            if (last != null) throw new Exception("Не удалось скачать zapret с GitHub. " + last.Message);

            await InstallFromZipAsync(zipPath, log, stopBypass);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    /// <summary>Файл из последнего релиза репозитория: версия, ссылка, sha256 (если GitHub его отдал), размер.</summary>
    public static async Task<(string Version, string Url, string? Sha256, long Size)> GetLatestAssetAsync(string repo, string assetName)
    {
        var json = await GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest", 10);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = (root.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(a.GetProperty("name").GetString(), assetName, StringComparison.OrdinalIgnoreCase)) continue;
            string? sha = null;
            if (a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String &&
                dg.GetString() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = d[7..].ToLowerInvariant();
            return (tag, a.GetProperty("browser_download_url").GetString() ?? "", sha,
                    a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0);
        }
        throw new Exception($"В релизе {repo} {tag} нет файла {assetName}");
    }

    /// <summary>Скачать файл и сверить размер и SHA-256 (если известны). При несовпадении файл удаляется.</summary>
    public static async Task DownloadVerifiedAsync(string url, string path, string? sha256, long size, IProgress<string>? status)
    {
        await DownloadAsync(url, path, status);
        if (size > 0 && new FileInfo(path).Length != size)
        {
            File.Delete(path);
            throw new IOException("Файл скачался не полностью");
        }
        if (sha256 == null) return;
        string hash;
        await using (var fs = File.OpenRead(path))
            hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs)).ToLowerInvariant();
        if (hash != sha256)
        {
            File.Delete(path);
            throw new IOException("Контрольная сумма не совпала — файл не установлен");
        }
    }

    /// <summary>SHA-256 файла в нижнем регистре (для ссылки на VirusTotal).</summary>
    public static async Task<string> Sha256Async(string path)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs)).ToLowerInvariant();
    }

    /// <summary>Скачивание с прогрессом. Обрывает загрузку, только если данные не идут 30 секунд.</summary>
    private static async Task DownloadAsync(string url, string path, IProgress<string>? status)
    {
        var stall = TimeSpan.FromSeconds(30);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        HttpResponseMessage resp;
        try { resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token); }
        catch (OperationCanceledException) { throw new TimeoutException("сервер не ответил за 15 с"); }
        using var _ = resp;
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength;

        await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
        await using var f = File.Create(path);
        var buf = new byte[81920];
        long done = 0;
        var lastReport = DateTime.MinValue;
        while (true)
        {
            cts.CancelAfter(stall);
            int n;
            try { n = await s.ReadAsync(buf, cts.Token); }
            catch (OperationCanceledException) { throw new TimeoutException("загрузка зависла (30 с без данных)"); }
            if (n == 0) break;
            await f.WriteAsync(buf.AsMemory(0, n));
            done += n;
            if (status != null && (DateTime.Now - lastReport).TotalMilliseconds > 200)
            {
                lastReport = DateTime.Now;
                status.Report(total is > 0
                    ? $"Скачиваю… {done / 1048576.0:0.0} / {total.Value / 1048576.0:0.0} МБ"
                    : $"Скачиваю… {done / 1048576.0:0.0} МБ");
            }
        }
        if (total is > 0 && done != total) throw new IOException("файл скачался не полностью");
    }

    /// <summary>Установка из готового zip (скачанного или выбранного вручную).</summary>
    public static async Task InstallFromZipAsync(string zipPath, IProgress<string> log, Func<Task>? stopBypass = null)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "DreddZapret-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            log.Report("Распаковываю…");
            var extractDir = Path.Combine(tmp, "x");
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDir));
            await InstallFromFolderAsync(extractDir, log, stopBypass);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    /// <summary>Установка из распакованной папки zapret (её можно выбрать и вручную).</summary>
    public static Task InstallFromFolderAsync(string folder, IProgress<string> log, Func<Task>? stopBypass = null) => Task.Run(async () =>
    {
        {
            // в архиве может быть папка верхнего уровня
            var srcDir = folder;
            if (!File.Exists(Path.Combine(srcDir, "service.bat")))
            {
                srcDir = Directory.GetDirectories(folder)
                    .FirstOrDefault(d => File.Exists(Path.Combine(d, "service.bat")))
                    ?? throw new Exception("Не найден service.bat — это точно zapret-discord-youtube?");
            }
            if (Path.GetFullPath(srcDir).TrimEnd('\\').Equals(Path.GetFullPath(Paths.CoreDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return;

            if (stopBypass != null) await stopBypass();

            // переносим пользовательское из старой версии
            if (Directory.Exists(Paths.CoreDir))
            {
                CopyMatching(Paths.ListsDir, Path.Combine(srcDir, "lists"), "*-user.txt");
                CopyMatching(Paths.UtilsDir, Path.Combine(srcDir, "utils"), "*.enabled");
            }

            log.Report("Устанавливаю…");
            var old = Paths.CoreDir + ".old";
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(Paths.CoreDir)) Directory.Move(Paths.CoreDir, old);
            try
            {
                CopyDir(srcDir, Paths.CoreDir);
            }
            catch
            {
                // откат
                if (Directory.Exists(Paths.CoreDir)) Directory.Delete(Paths.CoreDir, true);
                if (Directory.Exists(old)) Directory.Move(old, Paths.CoreDir);
                throw;
            }
            if (Directory.Exists(old)) Directory.Delete(old, true);
            ZapretSettings.EnsureUserLists();
            log.Report($"zapret {LocalVersion()} установлен");
        }
    });

    public static async Task UpdateIpsetAsync()
    {
        var data = await GetStringAsync(IpsetUrl);
        if (string.IsNullOrWhiteSpace(data)) throw new Exception("Пустой ответ");
        await File.WriteAllTextAsync(Path.Combine(Paths.ListsDir, "ipset-all.txt"), data);
        var backup = Path.Combine(Paths.ListsDir, "ipset-all.txt.backup");
        if (File.Exists(backup)) File.Delete(backup);
    }

    private static void CopyMatching(string from, string to, string pattern)
    {
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from, pattern))
            File.Copy(f, Path.Combine(to, Path.GetFileName(f)), overwrite: true);
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }
}

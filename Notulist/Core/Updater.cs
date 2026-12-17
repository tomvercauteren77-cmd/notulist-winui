using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Notulist;

/// <summary>
/// Updates via GitHub-releases (publieke repo, geen sleutel nodig). Bij het opstarten: is er een nieuwere release met
/// een Windows-zip, dan vraagt het venster of die mag worden geïnstalleerd. Installeren = zip downloaden en de SHA-256
/// nakijken die GitHub opgeeft, uitpakken in %TEMP%, en install.ps1 uit die nieuwe versie starten; dat wacht tot
/// Notulist gesloten is, zet de nieuwe bestanden in de installatiemap en start Notulist opnieuw.
/// Alleen een geïnstalleerde Notulist (install.ps1 staat naast Notulist.exe) werkt zichzelf bij.
/// </summary>
public static class Updater
{
    const string DefaultFeed = "https://api.github.com/repos/tomvercauteren77-cmd/notulist-winui/releases/latest";

    public record Release(Version Version, string Tag, string Notes, string ZipUrl, long Size, string? Sha256);

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Notulist-updater");
        return h;
    }

    /// <summary>Tests (eigen config.json): NOTULIST_UPDATE_FEED wijst naar een lokale nepserver.</summary>
    static string Feed => Keys.ProcessOnly && Environment.GetEnvironmentVariable("NOTULIST_UPDATE_FEED") is { Length: > 0 } f
        ? f : DefaultFeed;

    public static Version Current =>
        Environment.GetEnvironmentVariable("NOTULIST_FAKE_VERSION") is { Length: > 0 } fv && Keys.ProcessOnly && Version.TryParse(fv, out var v)
            ? v : Norm(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static string InstallDir => AppContext.BaseDirectory.TrimEnd('\\', '/');

    /// <summary>Notulist is geïnstalleerd met install.ps1 (en kan zichzelf dus bijwerken).</summary>
    public static bool CanUpdate => File.Exists(Path.Combine(InstallDir, "install.ps1"));

    static Version Norm(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public static Version? ParseTag(string tag) =>
        Version.TryParse(tag.Trim().TrimStart('v', 'V'), out var v) ? Norm(v) : null;

    /// <summary>Releasegegevens uit het antwoord van GitHub; null als er geen bruikbare Windows-zip bij zit.</summary>
    public static Release? Parse(JsonNode data)
    {
        if (data["draft"]?.GetValue<bool>() == true || data["prerelease"]?.GetValue<bool>() == true) return null;
        var tag = data["tag_name"]?.GetValue<string>() ?? "";
        if (ParseTag(tag) is not Version ver) return null;
        foreach (var a in data["assets"]?.AsArray() ?? new JsonArray())
        {
            var name = a?["name"]?.GetValue<string>() ?? "";
            if (!name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)) continue;
            var url = a!["browser_download_url"]?.GetValue<string>() ?? "";
            var digest = a["digest"]?.GetValue<string>();
            return new(ver, tag, data["body"]?.GetValue<string>() ?? "", url, a["size"]?.GetValue<long>() ?? 0,
                       digest is { } d && d.StartsWith("sha256:") ? d[7..].ToLowerInvariant() : null);
        }
        return null;
    }

    /// <summary>De nieuwste release als die nieuwer is dan deze versie, anders null.</summary>
    public static async Task<Release?> CheckAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var req = new HttpRequestMessage(HttpMethod.Get, Feed);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, cts.Token);
        if ((int)resp.StatusCode == 404) return null;          // nog geen release
        resp.EnsureSuccessStatusCode();
        var r = Parse(JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token))!);
        return r != null && r.Version > Current ? r : null;
    }

    /// <summary>Zip downloaden, grootte en SHA-256 nakijken en uitpakken. Geeft het pad naar install.ps1.</summary>
    public static async Task<string> DownloadAsync(Release r, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(r.ZipUrl, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == "https" && uri.Host is "github.com" or "objects.githubusercontent.com" or "release-assets.githubusercontent.com" ||
              Keys.ProcessOnly && uri.IsLoopback))
            throw new InvalidOperationException("Onverwacht downloadadres: " + r.ZipUrl);
        // zonder controlegetal geen automatische installatie: dan kan niet nagegaan worden dat de download klopt
        if (r.Sha256 is not { Length: 64 })
            throw new InvalidOperationException("Deze release heeft geen SHA-256-controlegetal; Notulist installeert ze niet automatisch. " +
                                                "Download ze eventueel zelf van GitHub.");
        // eigen map per download: twee pogingen (of twee vensters) zitten elkaar niet in de weg
        var root = Path.Combine(Path.GetTempPath(), "Notulist-update-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        foreach (var old in Directory.GetDirectories(Path.GetTempPath(), "Notulist-update*"))
            if (old != root && (DateTime.Now - Directory.GetCreationTime(old)).TotalDays > 1)
                try { Directory.Delete(old, true); } catch { }
        var zip = Path.Combine(root, $"Notulist-{r.Version}.zip");
        using (var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? r.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zip);
            var buf = new byte[1 << 16];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        var size = new FileInfo(zip).Length;
        if (r.Size > 0 && size != r.Size) throw new InvalidOperationException($"Download onvolledig ({size} van {r.Size} bytes).");
        {
            await using var fs = File.OpenRead(zip);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            if (hash != r.Sha256) throw new InvalidOperationException("Controle (SHA-256) van de download mislukt.");
        }
        var dir = Path.Combine(root, "uitgepakt");
        ZipFile.ExtractToDirectory(zip, dir);
        var script = Directory.GetFiles(dir, "install.ps1", SearchOption.AllDirectories).FirstOrDefault()
                     ?? throw new InvalidOperationException("Geen install.ps1 in de download.");
        // het hele pakket nakijken voor er iets vervangen wordt: programma aanwezig en van de verwachte versie
        var exe = Path.Combine(Path.GetDirectoryName(script)!, "app", "Notulist.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("Onvolledige download: app\\Notulist.exe ontbreekt.");
        if (ParseTag(FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0] ?? "") is { } got && got != r.Version)
            throw new InvalidOperationException($"De download bevat versie {got} in plaats van {r.Version}.");
        Log.Write($"update {r.Tag}: gedownload en nagekeken ({size} bytes, SHA-256 klopt)");
        return script;
    }

    /// <summary>
    /// Na een geslaagde start: de vorige versie die install.ps1 als terugvaloptie liet staan (".vorige"), en een
    /// mislukte nieuwe versie (".mislukt"), opruimen.
    /// </summary>
    public static void CleanupPrevious()
    {
        if (!CanUpdate) return;
        foreach (var suffix in new[] { ".vorige", ".mislukt", ".nieuw" })
        {
            var d = InstallDir.TrimEnd('\\', '/') + suffix;
            if (!Directory.Exists(d)) continue;
            try
            {
                Directory.Delete(d, true);
                Log.Write($"update: {Path.GetFileName(d)} opgeruimd");
            }
            catch (Exception e) { Log.Write($"update: {Path.GetFileName(d)} niet opgeruimd: {e.Message}"); }
        }
    }

    /// <summary>install.ps1 van de nieuwe versie starten; dat wacht tot dit proces gesloten is en start Notulist opnieuw.</summary>
    public static void StartInstall(string script)
    {
        var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -NoKey -WaitPid {Environment.ProcessId} -Start " +
                   $"-InstallDir \"{InstallDir}\"" + (Keys.ProcessOnly ? " -NoShortcuts" : "");
        Process.Start(new ProcessStartInfo("powershell.exe", args)
        {
            UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(script)!,
        });
        Log.Write("update: installatie gestart, Notulist sluit af");
    }
}

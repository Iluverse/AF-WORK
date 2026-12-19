using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;

namespace AFWork.Core;

/// <summary>
/// Mises à jour : interroge la dernière « release » GitHub du dépôt configuré
/// (Paramètres > Mises à jour), compare les versions et propose l'installeur.
/// </summary>
public static class Updater
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    public sealed record Release(Version Version, string Tag, string Notes, string AssetUrl, string AssetName, string PageUrl);

    /// <summary>Dernière version publiée, ou null si le dépôt n'est pas configuré / pas de version plus récente.</summary>
    public static async Task<Release> CheckAsync(string repo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repo) || !System.Text.RegularExpressions.Regex.IsMatch(repo.Trim(), @"^[\w.-]+/[\w.-]+$")) return null;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo.Trim()}/releases/latest");
        req.Headers.UserAgent.ParseAdd("AF-WORK/" + Current.ToString(3));
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        var j = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
        var tag = j?["tag_name"]?.ToString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v) || v <= Current) return null;
        var asset = (j?["assets"] as JsonArray)?.FirstOrDefault(a => a?["name"]?.ToString() is { } n && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && n.Contains("Setup", StringComparison.OrdinalIgnoreCase))
            ?? (j?["assets"] as JsonArray)?.FirstOrDefault(a => a?["name"]?.ToString()?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true);
        return new Release(v, tag, j?["body"]?.ToString() ?? "", asset?["browser_download_url"]?.ToString(), asset?["name"]?.ToString(), j?["html_url"]?.ToString());
    }

    /// <summary>Télécharge l'installeur dans le dossier temporaire et le lance (l'application se ferme ensuite).</summary>
    public static async Task<string> DownloadAsync(Release r, IProgress<double> progress, CancellationToken ct = default)
    {
        if (r.AssetUrl == null) throw new InvalidOperationException("Cette version ne contient pas d'installeur.");
        var path = Path.Combine(Path.GetTempPath(), r.AssetName ?? "AF-WORK-Setup.exe");
        using var resp = await Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 0;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(path);
        var buf = new byte[81920];
        long done = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (total > 0) progress?.Report(done / (double)total);
        }
        return path;
    }

    public static void RunInstaller(string path) =>
        Process.Start(new ProcessStartInfo(path, "/SILENT /CLOSEAPPLICATIONS") { UseShellExecute = true });
}

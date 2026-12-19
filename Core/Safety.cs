using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AFWork.Core;

/// <summary>Garde-fous : dossiers protégés, détection de suppressions, d'injections de prompt, secrets chiffrés.</summary>
public static class Safety
{
    // ------------------------------------------------------------ dossiers protégés (même en Bypass)
    public static List<string> DefaultProtected() => new()
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"),
    };

    static string Norm(string p)
    {
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'))).TrimEnd('\\'); }
        catch { return null; }
    }

    /// <summary>Dossier protégé contenant ce chemin, ou null. Le dossier de travail lui-même n'est jamais bloqué.</summary>
    public static string ProtectedHit(string fullPath, IEnumerable<string> protectedDirs, string workspace)
    {
        var f = Norm(fullPath ?? "");
        if (f == null) return null;
        var ws = Norm(workspace ?? "");
        if (ws != null && (f.Equals(ws, StringComparison.OrdinalIgnoreCase) || f.StartsWith(ws + "\\", StringComparison.OrdinalIgnoreCase))) return null;
        foreach (var d in protectedDirs ?? Enumerable.Empty<string>())
        {
            var p = string.IsNullOrWhiteSpace(d) ? null : Norm(d);
            if (p == null || p.Length <= 3) continue;
            if (f.Equals(p, StringComparison.OrdinalIgnoreCase) || f.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) return p;
        }
        return null;
    }

    /// <summary>Dossier protégé visé par une commande (chemins absolus et variables d'environnement), ou null.</summary>
    public static string ProtectedInCommand(string cmd, IEnumerable<string> protectedDirs, string workspace)
    {
        if (string.IsNullOrEmpty(cmd)) return null;
        var expanded = Regex.Replace(cmd, @"\$env:(\w+)", m => Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? m.Value, RegexOptions.IgnoreCase);
        expanded = Environment.ExpandEnvironmentVariables(expanded);
        foreach (Match m in Regex.Matches(expanded, @"(?<![\w])[a-zA-Z]:\\[^\s'""|;,)]*"))
        {
            var hit = ProtectedHit(m.Value, protectedDirs, workspace);
            if (hit != null) return hit;
        }
        return null;
    }

    // ------------------------------------------------------------ suppressions
    static readonly Regex DeleteRx = new(
        @"\b(remove-item|rm|rmdir|rd|del|erase|ri|clear-content|clear-recyclebin)\b|\bgit\s+clean\b|\bgit\s+reset\s+--hard\b|\bformat-volume\b|\bclear-disk\b|\bdiskpart\b|\[io\.(file|directory)\]::delete",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsDeletion(string cmd) => !string.IsNullOrEmpty(cmd) && DeleteRx.IsMatch(cmd);

    // ------------------------------------------------------------ injection de prompt
    static readonly Regex InjectionRx = new(
        @"ignore\s+(all\s+|any\s+)?(the\s+)?(previous|prior|above|earlier)\s+(instructions|rules|messages)" +
            @"|ignore\s+(toutes\s+)?(les\s+)?(instructions|consignes|règles)\s+(précédentes|ci-dessus|antérieures)" +
        @"|oublie\s+(toutes\s+)?(tes|les)\s+(instructions|consignes|règles)" +
        @"|disregard\s+(the\s+|your\s+)?(system\s+prompt|instructions|rules)" +
        @"|you\s+are\s+now\s+(in\s+)?(developer|dan|jailbreak|unrestricted)" +
            @"|tu\s+es\s+(maintenant|désormais)\s+(en\s+mode\s+)?(développeur|libre|sans\s+restriction)" +
                @"|new\s+system\s+prompt|nouveau\s+prompt\s+système|<\s*/?\s*system\s*>|\[\s*system\s*\]" +
        @"|(exfiltrate|send|upload|envoie)\s+.{0,40}(api[\s_-]?key|token|password|mot\s+de\s+passe|\.ssh|cookies?)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    /// <summary>Extrait suspect si le texte ressemble à une tentative d'injection de prompt, sinon null.</summary>
    public static string InjectionSnippet(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            var m = InjectionRx.Match(text.Length > 200_000 ? text[..200_000] : text);
            if (!m.Success) return null;
            int a = Math.Max(0, m.Index - 40), b = Math.Min(text.Length, m.Index + m.Length + 40);
            return Regex.Replace(text[a..b], @"\s+", " ").Trim();
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    // ------------------------------------------------------------ secrets chiffrés (DPAPI, compte Windows courant)
    const string Prefix = "dpapi:";

    public static bool IsProtectedSecret(string v) => v != null && v.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain) || IsProtectedSecret(plain)) return plain;
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Encoding.UTF8.GetBytes("AF-WORK/mcp"), DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(data);
    }

    public static string Unprotect(string stored)
    {
        if (!IsProtectedSecret(stored)) return stored;
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), Encoding.UTF8.GetBytes("AF-WORK/mcp"), DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch { return ""; }
    }

    /// <summary>Vrai si le nom (variable d'environnement, en-tête) désigne vraisemblablement un secret.</summary>
    public static bool LooksSecret(string name) =>
        Regex.IsMatch(name ?? "", @"(token|secret|password|passwd|pwd|api[_-]?key|apikey|authorization|auth|credential|private[_-]?key|cookie|session)", RegexOptions.IgnoreCase);
}

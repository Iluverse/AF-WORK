using System.IO;
using System.Text.RegularExpressions;

namespace AFWork.Core;

public enum PermMode { Ask, Plan, Auto, Project, Bypass }

public enum Verdict { Allow, Ask, Deny }

/// <summary>
/// Modes d'autorisation. Ce sont des règles heuristiques, pas un jugement du modèle :
/// en cas de doute, l'application demande.
/// </summary>
public static class Policy
{
    public static string Label(PermMode m) => m switch
    {
        PermMode.Ask => "Demander",
        PermMode.Plan => "Plan",
        PermMode.Auto => "Auto",
        PermMode.Project => "Projet",
        PermMode.Bypass => "Bypass",
        _ => m.ToString(),
    };

    public static string Description(PermMode m) => m switch
    {
        PermMode.Ask => "Confirmation avant chaque modification ou commande.",
        PermMode.Plan => "Lecture seule : l'IA explore et propose un plan, sans rien modifier.",
        PermMode.Auto => "Modifications du projet et commandes sûres sans confirmation ; le reste est demandé.",
        PermMode.Project => "Tout dans le projet sans confirmation, sauf les commandes dangereuses ou hors projet.",
        PermMode.Bypass => "Aucune confirmation : toutes les modifications et commandes s'exécutent directement.",
        _ => "",
    };

    /// <summary>Phrase transmise au modèle pour qu'il adapte sa façon de travailler.</summary>
    public static string ForModel(PermMode m) => m switch
    {
        PermMode.Ask => "Demander — l'utilisateur valide chaque écriture et chaque commande ; un refus doit être respecté.",
        PermMode.Plan => "Plan — lecture seule : n'utilise pas edit_file, write_file ni run_command (ils seront refusés). Explore puis présente un plan détaillé.",
        PermMode.Auto => "Auto — les écritures dans le dossier et les commandes sûres passent directement ; les autres commandes sont soumises à l'utilisateur.",
        PermMode.Project => "Projet — les actions dans le dossier passent directement ; les commandes dangereuses ou hors du dossier sont soumises à l'utilisateur.",
        PermMode.Bypass => "Bypass — toutes les actions s'exécutent sans confirmation. Sois d'autant plus prudent : évite toute commande destructive ou irréversible que l'utilisateur n'a pas demandée.",
        _ => "",
    };

    /// <summary>Indique si une commande commence par une entrée de la liste « toujours autorisées »
    /// sans enchaîner d'autres commandes, de redirection ni de sous-expression.</summary>
    public static bool IsAllowListed(string cmd, IEnumerable<string> allowed)
    {
        if (allowed == null || string.IsNullOrWhiteSpace(cmd)) return false;
        var c = Regex.Replace(cmd.Trim(), @"\s+", " ");
        if (Regex.IsMatch(c, @"[;|&\r\n`]|\$\(|(?<![0-9])>")) return false;
        foreach (var a in allowed)
        {
            var p = Regex.Replace((a ?? "").Trim(), @"\s+", " ");
            if (p.Length == 0) continue;
            if (c.Equals(p, StringComparison.OrdinalIgnoreCase) || c.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    static readonly Regex Risky = new(
        @"\b(remove-item|rm|rmdir|rd|del|erase|ri)\b" +
            @"|\bformat-volume\b|\bformat(\.com)?\s+[a-z]:|\bdiskpart\b|\b(clear|initialize)-disk\b|\b(remove|new|resize)-partition\b" +
                @"|\b(stop|restart)-computer\b|\bshutdown\b" +
                    @"|\breg(\.exe)?\s+(add|delete|import)\b|\b(set|new|remove)-itemproperty\b" +
        @"|\bbcdedit\b|\btakeown\b|\bicacls\b|\bcipher\b|\bschtasks\b|\bsc(\.exe)?\s+(create|delete|config)\b|\bnet\s+(user|localgroup)\b" +
        @"|\bgit\s+push\b.*(--force|\s-f\b)|\bgit\s+reset\s+--hard\b|\bgit\s+clean\b" +
        @"|\b(invoke-expression|iex)\b|\brunas\b|-verb\s+runas|\bset-executionpolicy\b" +
        @"|\b(invoke-webrequest|iwr|invoke-restmethod|irm|curl|wget|bitsadmin|certutil)\b" +
        @"|\b(stop-process|taskkill|kill)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex Writes = new(
        @"(?<![0-9&])>{1,2}|\b(out-file|set-content|add-content|new-item|ni|copy-item|cp|copy|move-item|mv|move|rename-item|ren|mkdir|md)\b|\$\(|`",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly HashSet<string> SafeCmds = new(StringComparer.OrdinalIgnoreCase)
    {
        "get-childitem", "gci", "dir", "ls", "get-content", "gc", "cat", "type", "select-string", "sls",
        "get-location", "pwd", "echo", "write-output", "write-host", "test-path", "resolve-path", "get-item", "gi",
            "measure-object", "measure", "sort-object", "sort", "select-object", "select", "where-object", "where", "?",
        "foreach-object", "%", "format-table", "ft", "format-list", "fl", "out-string", "get-date", "get-command", "gcm",
        "findstr", "tree", "whoami", "hostname", "get-filehash", "split-path", "join-path", "convertfrom-json",
        "convertto-json", "group-object", "get-unique", "compare-object", "get-help",
    };

    static readonly Dictionary<string, string[]> SafeSub = new(StringComparer.OrdinalIgnoreCase)
    {
        ["git"] = new[] { "status", "diff", "log", "show", "branch", "ls-files", "rev-parse", "blame", "grep", "describe" },
        ["dotnet"] = new[] { "build", "test", "--version", "--info", "--list-sdks", "list", "restore" },
        ["npm"] = new[] { "test", "ls", "list", "--version", "-v", "outdated", "view" },
        ["node"] = new[] { "--version", "-v" },
        ["python"] = new[] { "--version", "-V" },
        ["py"] = new[] { "--version", "-V" },
        ["pip"] = new[] { "list", "show", "--version", "freeze" },
        ["cargo"] = new[] { "build", "test", "check", "clippy", "--version" },
        ["tsc"] = new[] { "--noEmit", "--version", "-v" },
        ["pytest"] = null,
    };

    /// <summary>Outils MCP marqués « toujours autoriser » (« serveur/outil »), partagés avec l'interface.</summary>
    public static ICollection<string> TrustedMcp { get; set; } = new List<string>();

    public static Verdict Decide(PermMode mode, PreparedCall p, ToolRunner r, out string reason, IEnumerable<string> allowed = null, AFWork.Mcp.McpManager mcp = null)
    {
        reason = null;
        if (mode == PermMode.Bypass) return Verdict.Allow;
        if (p.Name is "list_directory" or "read_file" or "search_files") return Verdict.Allow;

        // commandes interceptées : MCP et skills
        if (p.Name == "run_command" && AFWork.Mcp.PluginManager.IsSkillCommand(p.Command)) return Verdict.Allow;
        if (p.Name == "run_command" && AFWork.Mcp.McpManager.IsMcpCommand(p.Command))
        {
            var c = AFWork.Mcp.McpManager.ParseCommand(p.Command);
            if (c.Verb != "call") return Verdict.Allow; // list / tools : lecture
            var tool = mcp?.KnownTool(c.Server, c.Tool);
            if (TrustedMcp.Contains(c.Server + "/" + c.Tool)) return Verdict.Allow;
            if (tool?.ReadOnly == true && !tool.Destructive && mode != PermMode.Ask) return Verdict.Allow;
            if (mode == PermMode.Plan) { reason = tool?.ReadOnly == true ? null : "Mode Plan : seuls les outils MCP en lecture seule sont permis."; return tool?.ReadOnly == true ? Verdict.Allow : Verdict.Deny; }
            if (mode == PermMode.Project && tool?.Destructive != true) return Verdict.Allow;
            reason = tool?.Destructive == true ? "Outil MCP signalé comme destructif." : null;
            return Verdict.Ask;
        }

        if (mode == PermMode.Plan) { reason = "Mode Plan : lecture seule."; return Verdict.Deny; }
        if (mode == PermMode.Ask) return Verdict.Ask;
        if (p.Name is "edit_file" or "write_file") return Verdict.Allow; // chemin déjà confiné au dossier

        var risk = RiskOf(p.Command ?? "", r, p.Cwd);
        if (risk != null) { reason = risk; return Verdict.Ask; }
        if (mode == PermMode.Project) return Verdict.Allow;
        if (IsSafeCommand(p.Command ?? "") || IsAllowListed(p.Command, allowed)) return Verdict.Allow;
        reason = "Commande non reconnue comme sûre.";
        return Verdict.Ask;
    }

    public static string RiskOf(string cmd, ToolRunner r, string cwd)
    {
        if (Risky.IsMatch(cmd)) return "Commande potentiellement destructive ou sensible.";
        foreach (Match m in Regex.Matches(cmd, @"(?<![\w])[a-zA-Z]:\\[^\s'""|;,)]*"))
        {
            try
            {
                var f = Path.GetFullPath(m.Value).TrimEnd('\\');
                if (!r.IsInside(f)) return "La commande vise un chemin hors du dossier de travail.";
            }
            catch { return "La commande contient un chemin non reconnu."; }
        }
        if (Regex.IsMatch(cmd, @"\\\\[\w.-]+\\")) return "La commande vise un chemin réseau.";
        if (Regex.IsMatch(cmd, @"\$env:(userprofile|appdata|localappdata|windir|systemroot|programfiles|programdata|temp|tmp|homepath)\b|%(userprofile|appdata|localappdata|windir|systemroot|programfiles|programdata|temp|tmp)%|(^|[\s'""])~[\\/]", RegexOptions.IgnoreCase))
            return "La commande vise des dossiers système ou personnels.";
        if (cwd != null && cwd.Equals(r.Root, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(cmd, @"\.\.[\\/]"))
            return "La commande remonte au-dessus du dossier de travail.";
        return null;
    }

    public static bool IsSafeCommand(string cmd)
    {
        if (Risky.IsMatch(cmd) || Writes.IsMatch(cmd)) return false;
        foreach (var seg in Regex.Split(cmd, @"\|\||&&|[;|\r\n]"))
        {
            var t = seg.Trim().TrimStart('&', ' ');
            if (t.Length == 0 || t == "{" || t == "}") continue;
            var words = Regex.Split(t, @"\s+");
            var w0 = words[0].Trim('"', '\'').ToLowerInvariant();
            if (w0.EndsWith(".exe")) w0 = w0[..^4];
            if (SafeCmds.Contains(w0)) continue;
            if (SafeSub.TryGetValue(w0, out var subs))
            {
                if (subs == null) continue;
                if (words.Length > 1 && subs.Contains(words[1], StringComparer.OrdinalIgnoreCase)) continue;
                if ((w0 is "python" or "py") && words.Length > 2 && words[1] == "-m" && words[2] == "pytest") continue;
            }
            if ((w0 is "python" or "py") && words.Length > 2 && words[1] == "-m" && words[2] == "pytest") continue;
            return false;
        }
        return true;
    }
}

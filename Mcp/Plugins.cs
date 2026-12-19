using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AFWork.Core;

namespace AFWork.Mcp;

public sealed class Skill
{
    public string Name;
    public string Description;
    public string Dir;
    public string Plugin;
}

public sealed class SlashCommand
{
    public string Name;
    public string Description;
    public string Body;
    public string Plugin;
}

public sealed class Plugin
{
    public string Id;
    public string Name;
    public string Description;
    public string Version;
    public string Author;
    public string Dir;
    public bool Enabled;
    public List<McpServerConfig> Servers = new();
    public List<Skill> Skills = new();
    public List<SlashCommand> Commands = new();
    public string LoadError;
}

/// <summary>
/// Plugins au format des plugins Claude Code : un dossier avec
/// <c>.claude-plugin/plugin.json</c> (ou <c>plugin.json</c>), et éventuellement
/// <c>.mcp.json</c> (serveurs MCP), <c>skills/&lt;nom&gt;/SKILL.md</c> et <c>commands/&lt;nom&gt;.md</c>.
/// </summary>
public sealed class PluginManager
{
    /// <summary>Dossier d'installation remplaçable par les tests (null = dossier normal).</summary>
    public static string TestDir { get; set; }
    public static string Dir => TestDir ?? Path.Combine(AppPaths.Data, "plugins");
    readonly AppConfig _cfg;
    public List<Plugin> All { get; private set; } = new();
    public event Action Changed;

    public PluginManager(AppConfig cfg) => _cfg = cfg;

    public IEnumerable<Plugin> Enabled => All.Where(p => p.Enabled && p.LoadError == null);
    public IEnumerable<McpServerConfig> Servers => Enabled.SelectMany(p => p.Servers);
    public IEnumerable<Skill> Skills => Enabled.SelectMany(p => p.Skills);
    public IEnumerable<SlashCommand> Commands => Enabled.SelectMany(p => p.Commands);

    public void Load()
    {
        Directory.CreateDirectory(Dir);
        All = Directory.EnumerateDirectories(Dir).Select(d => LoadPlugin(d, _cfg.DisabledPlugins)).Where(p => p != null)
     .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static Plugin LoadPlugin(string dir, ICollection<string> disabled = null)
    {
        var id = Path.GetFileName(dir);
        var p = new Plugin { Id = id, Name = id, Dir = dir, Enabled = disabled == null || !disabled.Contains(id) };
        try
        {
            var manifest = new[] { Path.Combine(dir, ".claude-plugin", "plugin.json"), Path.Combine(dir, "plugin.json") }.FirstOrDefault(File.Exists);
            if (manifest == null) throw new InvalidDataException("plugin.json introuvable");
            var m = JsonNode.Parse(File.ReadAllText(manifest), documentOptions: Lenient);
            p.Name = m?["name"]?.ToString() is { Length: > 0 } n ? n : id;
            p.Description = m?["description"]?.ToString();
            p.Version = m?["version"]?.ToString();
            p.Author = m?["author"] is JsonObject ao ? ao["name"]?.ToString() : m?["author"]?.ToString();

            // serveurs MCP : .mcp.json, mcp.json, ou « mcpServers » dans le manifeste
            var mcpFile = new[] { Path.Combine(dir, ".mcp.json"), Path.Combine(dir, "mcp.json") }.FirstOrDefault(File.Exists);
            var servers = mcpFile != null ? McpManager.Parse(File.ReadAllText(mcpFile), dir)
         : m?["mcpServers"] is JsonObject inline ? McpManager.Parse(new JsonObject { ["mcpServers"] = inline.DeepClone() }.ToJsonString(), dir)
         : new List<McpServerConfig>();
            foreach (var s in servers) { s.Plugin = p.Name; s.Name = Slug(p.Name) + "." + s.Name; }
            p.Servers = servers;

            var skillsDir = Path.Combine(dir, "skills");
            if (Directory.Exists(skillsDir))
                foreach (var sd in Directory.EnumerateDirectories(skillsDir))
                {
                    var f = Path.Combine(sd, "SKILL.md");
                    if (!File.Exists(f)) continue;
                    var (fm, _) = FrontMatter(File.ReadAllText(f));
                    p.Skills.Add(new Skill
                    {
                        Name = fm.GetValueOrDefault("name") ?? Path.GetFileName(sd),
                        Description = fm.GetValueOrDefault("description") ?? "",
                        Dir = sd,
                        Plugin = p.Name,
                    });
                }

            var cmdDir = Path.Combine(dir, "commands");
            if (Directory.Exists(cmdDir))
                foreach (var f in Directory.EnumerateFiles(cmdDir, "*.md", SearchOption.AllDirectories))
                {
                    var (fm, body) = FrontMatter(File.ReadAllText(f));
                    p.Commands.Add(new SlashCommand
                    {
                        Name = Path.GetFileNameWithoutExtension(f),
                        Description = fm.GetValueOrDefault("description") ?? FirstLine(body),
                        Body = body,
                        Plugin = p.Name,
                    });
                }
        }
        catch (Exception e) { p.LoadError = e.Message; }
        return p;
    }

    static string Slug(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9_-]+", "-").Trim('-');

    static string FirstLine(string s) => (s ?? "").Split('\n').Select(l => l.Trim().TrimStart('#').Trim()).FirstOrDefault(l => l.Length > 0) ?? "";

    public static (Dictionary<string, string> Meta, string Body) FrontMatter(string text)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var t = text.Replace("\r\n", "\n");
        if (!t.StartsWith("---\n")) return (meta, t);
        int end = t.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) return (meta, t);
        foreach (var line in t[4..end].Split('\n'))
        {
            var m = Regex.Match(line, @"^([\w-]+)\s*:\s*(.*)$");
            if (m.Success) meta[m.Groups[1].Value] = m.Groups[2].Value.Trim().Trim('"', '\'');
        }
        var body = t[(end + 4)..];
        return (meta, body.TrimStart('\n'));
    }

    public void SetEnabled(Plugin p, bool on)
    {
        p.Enabled = on;
        _cfg.DisabledPlugins.RemoveAll(x => x == p.Id);
        if (!on) _cfg.DisabledPlugins.Add(p.Id);
        _cfg.Save();
        Changed?.Invoke();
    }

    /// <summary>Installe un plugin depuis un dossier ou une archive .zip (copie dans le dossier des plugins).</summary>
    public Plugin Install(string source)
    {
        Directory.CreateDirectory(Dir);
        string tempDir = null;
        try
        {
            string root = source;
            if (File.Exists(source) && source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                tempDir = Path.Combine(Path.GetTempPath(), "fs-plugin-" + Guid.NewGuid().ToString("N"));
                ZipFile.ExtractToDirectory(source, tempDir);
                root = FindRoot(tempDir) ?? throw new InvalidDataException("Aucun plugin.json dans l'archive.");
            }
            else if (Directory.Exists(source))
            {
                root = FindRoot(source) ?? throw new InvalidDataException("Aucun plugin.json dans ce dossier.");
            }
            else throw new FileNotFoundException("Source introuvable : " + source);

            var probe = LoadPlugin(root);
            if (probe.LoadError != null) throw new InvalidDataException(probe.LoadError);
            var id = Slug(probe.Name);
            if (id.Length == 0) id = "plugin-" + Guid.NewGuid().ToString("N")[..6];
            var dest = Path.Combine(Dir, id);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            CopyDir(root, dest);
            Load();
            Changed?.Invoke();
            return All.First(x => x.Id == id);
        }
        finally
        {
            if (tempDir != null) try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    static string FindRoot(string dir)
    {
        bool IsRoot(string d) => File.Exists(Path.Combine(d, ".claude-plugin", "plugin.json")) || File.Exists(Path.Combine(d, "plugin.json"));
        if (IsRoot(dir)) return dir;
        var subs = Directory.GetDirectories(dir);
        return subs.Length == 1 && IsRoot(subs[0]) ? subs[0] : null;
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src))
        {
            var name = Path.GetFileName(d);
            if (name is ".git" or "node_modules") continue;
            CopyDir(d, Path.Combine(dst, name));
        }
    }

    /// <summary>
    /// Synchronise les skills du compte France Student (GET /skills + /skills/{id}/content, ZIP)
    /// dans un plugin local « Skills du compte ». Renvoie le nombre de skills importés.
    /// </summary>
    public async Task<int> SyncAccountSkillsAsync(Api.FsApi api, CancellationToken ct = default)
    {
        var list = new List<JsonNode>();
        foreach (var path in new[] { "/skills?limit=100", "/skills/shared?limit=100" })
        {
            try
            {
                var j = await api.GetJsonAsync(path, ct);
                if ((j?["data"] ?? j) is JsonArray arr) list.AddRange(arr.Where(x => x != null)!);
            }
            catch { }
        }
        var dir = Path.Combine(Dir, "compte-france-student");
        var tmp = dir + ".tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(Path.Combine(tmp, ".claude-plugin"));
        File.WriteAllText(Path.Combine(tmp, ".claude-plugin", "plugin.json"),
            new JsonObject { ["name"] = "Skills du compte", ["description"] = "Skills enregistrés sur ton compte France Student (synchronisés par AF-WORK).", ["version"] = DateTime.Now.ToString("yyyy.MM.dd") }.ToJsonString());
        int n = 0;
        foreach (var s in list.DistinctBy(x => x["id"]?.ToString()))
        {
            var id = s["id"]?.ToString();
            if (string.IsNullOrEmpty(id)) continue;
            var name = Slug(s["name"]?.ToString() ?? s["title"]?.ToString() ?? id);
            var target = Path.Combine(tmp, "skills", name.Length > 0 ? name : id);
            try
            {
                var zip = await api.GetBytesAsync($"/skills/{Uri.EscapeDataString(id)}/content", ct);
                var zpath = Path.Combine(Path.GetTempPath(), $"af-skill-{Guid.NewGuid():N}.zip");
                await File.WriteAllBytesAsync(zpath, zip, ct);
                var ex = target + ".x";
                ZipFile.ExtractToDirectory(zpath, ex, true);
                File.Delete(zpath);
                // le SKILL.md peut être à la racine ou dans un sous-dossier unique
                var md = Directory.EnumerateFiles(ex, "SKILL.md", SearchOption.AllDirectories).OrderBy(f => f.Length).FirstOrDefault();
                if (md == null) { Directory.Delete(ex, true); continue; }
                Directory.Move(Path.GetDirectoryName(md)!, target);
                if (Directory.Exists(ex)) Directory.Delete(ex, true);
                n++;
            }
            catch { }
        }
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.Move(tmp, dir);
        Load();
        Changed?.Invoke();
        return n;
    }

    public void Uninstall(Plugin p)
    {
        try { Directory.Delete(p.Dir, true); } catch (Exception e) { throw new IOException("Suppression impossible : " + e.Message); }
        _cfg.DisabledPlugins.RemoveAll(x => x == p.Id);
        _cfg.Save();
        Load();
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- skills et commandes
    public static bool IsSkillCommand(string cmd) => Regex.IsMatch(cmd ?? "", @"^\s*skill(\s|$)", RegexOptions.IgnoreCase);

    public (string Output, bool IsError) ExecuteSkill(string cmd)
    {
        var name = Regex.Replace(cmd ?? "", @"^\s*skill\s*", "", RegexOptions.IgnoreCase).Trim().Trim('"', '\'');
        if (name.Length == 0 || name == "list")
        {
            var all = Skills.ToList();
            if (all.Count == 0) return ("Aucun skill disponible.", false);
            return ("Skills disponibles :\n" + string.Join("\n", all.Select(s => $"- {s.Name} : {s.Description}")) + "\nUtilise « skill <nom> » pour lire ses instructions.", false);
        }
        var sk = Skills.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (sk == null) return ($"Erreur : skill « {name} » inconnu. Utilise « skill list ».", true);
        var sb = new StringBuilder();
        sb.AppendLine($"# Skill {sk.Name} (plugin {sk.Plugin})");
        sb.AppendLine(File.ReadAllText(Path.Combine(sk.Dir, "SKILL.md")));
        var files = Directory.EnumerateFiles(sk.Dir, "*", SearchOption.AllDirectories)
     .Select(f => f[(sk.Dir.Length + 1)..].Replace('\\', '/')).Where(f => f != "SKILL.md").Take(50).ToList();
        if (files.Count > 0)
        {
            sb.AppendLine("\nFichiers du skill (lisibles avec « skill " + sk.Name + " <fichier> » n'est pas disponible : le contenu utile est ci-dessous) :");
            foreach (var f in files.Take(10))
            {
                var full = Path.Combine(sk.Dir, f);
                if (new FileInfo(full).Length > 60_000) { sb.AppendLine($"- {f} (trop volumineux)"); continue; }
                try
                {
                    var (text, _, _) = ToolRunner.ReadText(full);
                    sb.AppendLine($"\n--- {f} ---\n{text}");
                }
                catch { sb.AppendLine($"- {f} (binaire)"); }
            }
            if (files.Count > 10) sb.AppendLine($"… et {files.Count - 10} autres fichiers.");
        }
        return (ToolRunner.Cut(sb.ToString()), false);
    }

    public string ContextBlock()
    {
        var skills = Skills.ToList();
        if (skills.Count == 0) return null;
        var sb = new StringBuilder("Skills disponibles (lis les instructions avec run_command « skill <nom> » avant de t'en servir) :\n");
        foreach (var s in skills.Take(40)) sb.AppendLine($"- {s.Name} : {s.Description}");
        return sb.ToString();
    }

    /// <summary>Développe « /commande arguments » à partir des commandes des plugins.</summary>
    public string ExpandSlash(string text, out SlashCommand used)
    {
        used = null;
        var m = Regex.Match(text ?? "", @"^/([\w.:-]+)(?:\s+([\s\S]*))?$");
        if (!m.Success) return text;
        var name = m.Groups[1].Value;
        var c = Commands.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            || (Slug(x.Plugin) + ":" + x.Name).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (c == null) return text;
        used = c;
        var args = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "";
        var body = c.Body.Contains("$ARGUMENTS") ? c.Body.Replace("$ARGUMENTS", args) : (args.Length > 0 ? c.Body.TrimEnd() + "\n\n" + args : c.Body);
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < 9; i++) body = body.Replace("$" + (i + 1), i < parts.Length ? parts[i] : "");
        return body.Trim();
    }
}

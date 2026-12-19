using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AFWork.Core;

namespace AFWork.Mcp;

/// <summary>Définition d'un serveur MCP local (format mcp.json de Claude Desktop / Claude Code).</summary>
public sealed class McpServerConfig
{
    public string Name;
    public string Command;
    public List<string> Args = new();
    public Dictionary<string, string> Env = new();
    public string Cwd;
    public string Url;
    public Dictionary<string, string> Headers = new();
    public bool Disabled;
    /// <summary>Plugin d'origine (null = configuré par l'utilisateur).</summary>
    public string Plugin;
    public bool IsHttp => !string.IsNullOrWhiteSpace(Url);

    public string Summary => IsHttp ? Url : string.Join(" ", new[] { Command }.Concat(Args));

    public JsonObject ToJson()
    {
        var o = new JsonObject();
        if (IsHttp)
        {
            o["type"] = "http";
            o["url"] = Url;
            if (Headers.Count > 0) o["headers"] = ToObj(Headers);
        }
        else
        {
            o["command"] = Command;
            if (Args.Count > 0) o["args"] = new JsonArray(Args.Select(a => (JsonNode)a).ToArray());
            if (Env.Count > 0) o["env"] = ToObj(Env);
            if (!string.IsNullOrEmpty(Cwd)) o["cwd"] = Cwd;
        }
        if (Disabled) o["disabled"] = true;
        return o;
    }

    public static McpServerConfig FromJson(string name, JsonNode n, string baseDir = null)
    {
        if (n is not JsonObject o) return null;
        var c = new McpServerConfig { Name = name };
        c.Url = o["url"]?.ToString() ?? o["serverUrl"]?.ToString();
        c.Command = o["command"]?.ToString();
        if (o["args"] is JsonArray a) c.Args = a.Select(x => x?.ToString() ?? "").ToList();
        c.Env = Dict(o["env"]);
        c.Headers = Dict(o["headers"]);
        c.Cwd = o["cwd"]?.ToString();
        c.Disabled = o["disabled"] is JsonValue d && d.TryGetValue(out bool b) && b;
        if (baseDir != null)
        {
            // variables des plugins Claude Code
            string X(string s) => s?.Replace("${CLAUDE_PLUGIN_ROOT}", baseDir).Replace("${PLUGIN_ROOT}", baseDir);
            c.Command = X(c.Command);
            c.Args = c.Args.Select(X).ToList();
            c.Cwd = X(c.Cwd) ?? baseDir;
            c.Env = c.Env.ToDictionary(kv => kv.Key, kv => X(kv.Value));
        }
        if (string.IsNullOrWhiteSpace(c.Url) && string.IsNullOrWhiteSpace(c.Command)) return null;
        return c;
    }

    static JsonObject ToObj(Dictionary<string, string> d)
    {
        var o = new JsonObject();
        // les valeurs qui ressemblent à des secrets sont chiffrées pour le compte Windows (DPAPI)
        foreach (var kv in d) o[kv.Key] = Safety.LooksSecret(kv.Key) ? Safety.Protect(kv.Value) : kv.Value;
        return o;
    }

    static Dictionary<string, string> Dict(JsonNode n)
    {
        var d = new Dictionary<string, string>();
        if (n is JsonObject o) foreach (var kv in o) if (kv.Value != null) d[kv.Key] = Safety.Unprotect(kv.Value.ToString());
        return d;
    }
}

public sealed class McpStatus
{
    public string State = "stopped"; // stopped | starting | ready | error
    public string Error;
    public List<McpTool> Tools;
}

/// <summary>
/// Serveurs MCP locaux : configuration (mcp.json), démarrage à la demande, appels d'outils.
/// L'IA y accède par des commandes interceptées localement : « mcp list », « mcp tools &lt;serveur&gt; »,
/// « mcp call &lt;serveur&gt; &lt;outil&gt; &lt;json&gt; » (le catalogue d'outils client de France Student étant fixe).
/// </summary>
public sealed class McpManager : IDisposable
{
    public static string ConfigFile => Path.Combine(AppPaths.Data, "mcp.json");
    public static string ClaudeDesktopConfig => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json");

    readonly Dictionary<string, McpClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, McpStatus> _status = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim _lock = new(1, 1);

    public List<McpServerConfig> UserServers { get; private set; } = new();
    public Func<IEnumerable<McpServerConfig>> PluginServers { get; set; } = () => Enumerable.Empty<McpServerConfig>();
    public event Action Changed;

    public IEnumerable<McpServerConfig> All => UserServers.Concat(PluginServers());
    public IEnumerable<McpServerConfig> Enabled => All.Where(s => !s.Disabled);

    public McpStatus Status(string name) => _status.TryGetValue(name, out var s) ? s : new McpStatus();

    public void Load()
    {
        UserServers = new();
        try
        {
            if (File.Exists(ConfigFile)) UserServers = Parse(File.ReadAllText(ConfigFile));
        }
        catch { }
    }

    public static List<McpServerConfig> Parse(string json, string baseDir = null)
    {
        var list = new List<McpServerConfig>();
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var servers = root?["mcpServers"] as JsonObject ?? root?["servers"] as JsonObject;
        if (servers == null) return list;
        foreach (var kv in servers)
        {
            var c = McpServerConfig.FromJson(kv.Key, kv.Value, baseDir);
            if (c != null) list.Add(c);
        }
        return list;
    }

    public void Save()
    {
        var servers = new JsonObject();
        foreach (var s in UserServers) servers[s.Name] = s.ToJson();
        Directory.CreateDirectory(AppPaths.Data);
        File.WriteAllText(ConfigFile, new JsonObject { ["mcpServers"] = servers }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Changed?.Invoke();
    }

    public static string ValidName(string n) => Regex.IsMatch(n ?? "", @"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$") ? n : null;

    public void Upsert(McpServerConfig c, string oldName = null)
    {
        if (oldName != null) { UserServers.RemoveAll(x => x.Name.Equals(oldName, StringComparison.OrdinalIgnoreCase)); Stop(oldName); }
        UserServers.RemoveAll(x => x.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
        UserServers.Add(c);
        Stop(c.Name);
        Save();
    }

    public void Remove(string name)
    {
        UserServers.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        Stop(name);
        Save();
    }

    /// <summary>Importe les serveurs de Claude Desktop (ceux qui n'existent pas encore).</summary>
    public (int Added, int Skipped) ImportClaudeDesktop()
    {
        if (!File.Exists(ClaudeDesktopConfig)) throw new McpException("Configuration de Claude Desktop introuvable (%APPDATA%\\Claude\\claude_desktop_config.json).");
        var found = Parse(File.ReadAllText(ClaudeDesktopConfig));
        int added = 0, skipped = 0;
        foreach (var s in found)
        {
            if (All.Any(x => x.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase))) { skipped++; continue; }
            UserServers.Add(s);
            added++;
        }
        if (added > 0) Save();
        return (added, skipped);
    }

    // ---------------------------------------------------------------- exécution
    public McpServerConfig Find(string name) =>
        Enabled.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public async Task<(McpClient Client, List<McpTool> Tools)> EnsureAsync(string name, string workspace, CancellationToken ct)
    {
        var cfg = Find(name) ?? throw new McpException($"Serveur MCP inconnu ou désactivé : {name}. Utilise « mcp list ».");
        await _lock.WaitAsync(ct);
        try
        {
            if (_clients.TryGetValue(cfg.Name, out var existing) && _status.TryGetValue(cfg.Name, out var st) && st.State == "ready")
                return (existing, st.Tools);
            Stop(cfg.Name, locked: true);
            var status = new McpStatus { State = "starting" };
            _status[cfg.Name] = status;
            McpClient client = null;
            try
            {
                client = cfg.IsHttp
                    ? new HttpMcpClient(cfg.Url, cfg.Headers)
                    : new StdioMcpClient(Environment.ExpandEnvironmentVariables(cfg.Command), cfg.Args.Select(Environment.ExpandEnvironmentVariables).ToList(), cfg.Env, cfg.Cwd ?? workspace);
                await client.InitializeAsync(ct);
                var tools = await client.ListToolsAsync(ct);
                _clients[cfg.Name] = client;
                status.State = "ready";
                status.Tools = tools;
                status.Error = null;
                Changed?.Invoke();
                return (client, tools);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var tail = (client as StdioMcpClient)?.StdErrTail;
                client?.Dispose();
                status.State = "error";
                status.Error = e.Message + (!string.IsNullOrEmpty(tail) && !e.Message.Contains(tail) ? "\n" + tail : "");
                Changed?.Invoke();
                throw new McpException($"Le serveur MCP « {cfg.Name} » n'a pas pu démarrer : {status.Error}");
            }
            catch
            {
                client?.Dispose();
                status.State = "stopped";
                throw;
            }
        }
        finally { _lock.Release(); }
    }

    public void Stop(string name, bool locked = false)
    {
        if (_clients.Remove(name, out var c)) { try { c.Dispose(); } catch { } }
        _status.Remove(name);
        if (!locked) Changed?.Invoke();
    }

    public void StopAll()
    {
        foreach (var n in _clients.Keys.ToList()) Stop(n, true);
        Changed?.Invoke();
    }

    public void Dispose() => StopAll();

    // ---------------------------------------------------------------- commandes « mcp … »
    public static bool IsMcpCommand(string cmd) => Regex.IsMatch(cmd ?? "", @"^\s*mcp(\s|$)", RegexOptions.IgnoreCase);

    public sealed record ParsedCommand(string Verb, string Server, string Tool, JsonObject Args, string Error);

    public static ParsedCommand ParseCommand(string cmd)
    {
        var m = Regex.Match(cmd ?? "", @"^\s*mcp\s+(\w+)(?:\s+(\S+))?(?:\s+(\S+))?(?:\s+([\s\S]*))?$", RegexOptions.IgnoreCase);
        if (!m.Success) return new("help", null, null, null, null);
        var verb = m.Groups[1].Value.ToLowerInvariant();
        string server = m.Groups[2].Success ? Unquote(m.Groups[2].Value) : null;
        string tool = m.Groups[3].Success ? Unquote(m.Groups[3].Value) : null;
        JsonObject args = null;
        string error = null;
        if (verb == "call")
        {
            var raw = m.Groups[4].Success ? m.Groups[4].Value.Trim() : "";
            if (raw.Length >= 2 && ((raw[0] == '\'' && raw[^1] == '\'') || (raw[0] == '"' && raw[^1] == '"' && !raw.StartsWith("\"{"))))
                raw = raw[1..^1];
            if (raw.Length == 0) args = new JsonObject();
            else
            {
                try { args = JsonNode.Parse(raw) as JsonObject; } catch (JsonException e) { error = "arguments JSON invalides : " + e.Message; }
                if (args == null && error == null) error = "les arguments doivent être un objet JSON, par exemple {\"query\":\"…\"}";
            }
            if (server == null || tool == null) error = "usage : mcp call <serveur> <outil> <json>";
        }
        return new(verb, server, tool, args, error);
    }

    static string Unquote(string s) => s.Length >= 2 && (s[0] == '"' || s[0] == '\'') && s[^1] == s[0] ? s[1..^1] : s;

    /// <summary>Outil MCP visé par une commande « mcp call » (pour les autorisations), s'il est déjà connu.</summary>
    public McpTool KnownTool(string server, string tool) =>
        _status.TryGetValue(server ?? "", out var st) ? st.Tools?.FirstOrDefault(t => t.Name == tool) : null;

    public async Task<(string Output, bool IsError)> ExecuteAsync(string cmd, string workspace, int timeoutSeconds, CancellationToken ct)
    {
        var p = ParseCommand(cmd);
        if (p.Error != null) return ("Erreur : " + p.Error, true);
        try
        {
            switch (p.Verb)
            {
                case "list":
                    {
                        var en = Enabled.ToList();
                        if (en.Count == 0) return ("Aucun serveur MCP local activé.", false);
                        var sb = new StringBuilder("Serveurs MCP locaux :\n");
                        foreach (var s in en)
                        {
                            var st = Status(s.Name);
                            sb.Append("- ").Append(s.Name);
                            if (s.Plugin != null) sb.Append($" (plugin {s.Plugin})");
                            sb.Append(st.State == "ready" ? $" — {st.Tools?.Count ?? 0} outils" : st.State == "error" ? " — en erreur" : " — démarré à la demande");
                            sb.AppendLine();
                        }
                        sb.Append("Utilise « mcp tools <serveur> » pour voir les outils et leurs paramètres.");
                        return (sb.ToString(), false);
                    }
                case "tools":
                    {
                        if (p.Server == null) return ("Erreur : usage : mcp tools <serveur>", true);
                        var (_, tools) = await EnsureAsync(p.Server, workspace, ct);
                        if (tools.Count == 0) return ($"Le serveur « {p.Server} » n'expose aucun outil.", false);
                        var sb = new StringBuilder($"Outils de « {p.Server} » :\n");
                        foreach (var t in tools)
                        {
                            sb.Append("\n## ").Append(t.Name);
                            if (t.ReadOnly) sb.Append(" (lecture seule)");
                            if (t.Destructive) sb.Append(" (destructif)");
                            sb.AppendLine();
                            if (!string.IsNullOrWhiteSpace(t.Description)) sb.AppendLine(t.Description.Trim());
                            if (t.Schema != null) sb.AppendLine("Paramètres : " + t.Schema.ToJsonString());
                        }
                        sb.Append($"\nAppel : mcp call {p.Server} <outil> {{…arguments JSON…}}");
                        return (ToolRunner.Cut(sb.ToString()), false);
                    }
                case "call":
                    {
                        var (client, tools) = await EnsureAsync(p.Server, workspace, ct);
                        if (!tools.Any(t => t.Name == p.Tool))
                            return ($"Erreur : outil « {p.Tool} » inconnu sur « {p.Server} ». Outils : {string.Join(", ", tools.Select(t => t.Name))}", true);
                        var (text, isErr) = await client.CallToolAsync(p.Tool, p.Args, TimeSpan.FromSeconds(Math.Max(30, timeoutSeconds)), ct);
                        return (text, isErr);
                    }
                default:
                    return ("Commandes MCP : « mcp list », « mcp tools <serveur> », « mcp call <serveur> <outil> <json> ».", p.Verb != "help");
            }
        }
        catch (McpException e) { return ("Erreur MCP : " + e.Message, true); }
    }

    /// <summary>Bloc de contexte décrivant les serveurs MCP au modèle.</summary>
    public string ContextBlock()
    {
        var en = Enabled.ToList();
        if (en.Count == 0) return null;
        var sb = new StringBuilder();
        sb.AppendLine("Serveurs MCP locaux disponibles via run_command (commandes interceptées par l'application, pas PowerShell) :");
        foreach (var s in en)
        {
            var st = Status(s.Name);
            sb.Append("- ").Append(s.Name);
            if (st.Tools is { Count: > 0 }) sb.Append(" : ").Append(string.Join(", ", st.Tools.Take(25).Select(t => t.Name))).Append(st.Tools.Count > 25 ? ", …" : "");
            sb.AppendLine();
        }
        sb.AppendLine("Usage : « mcp tools <serveur> » (paramètres des outils), puis « mcp call <serveur> <outil> {json} ». Une commande mcp par appel run_command.");
        return sb.ToString();
    }

    public string Signature() => string.Join("|", Enabled.Select(s => s.Name + ":" + (Status(s.Name).Tools?.Count ?? -1)));
}

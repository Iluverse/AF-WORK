using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AFWork.Mcp;

public sealed class McpException(string message) : Exception(message);

public sealed class McpTool
{
    public string Name;
    public string Description;
    public JsonObject Schema;
    public bool ReadOnly;
    public bool Destructive;
}

/// <summary>Client MCP (JSON-RPC 2.0) : initialisation, liste et appel d'outils.</summary>
public abstract class McpClient : IDisposable
{
    public const string ProtocolVersion = "2025-06-18";
    public string ServerName { get; protected set; }
    public string NegotiatedVersion { get; protected set; }

    protected abstract Task<JsonNode> RequestAsync(string method, JsonObject prms, TimeSpan timeout, CancellationToken ct);
    protected abstract Task NotifyAsync(string method, JsonObject prms);
    public abstract void Dispose();

    public async Task InitializeAsync(CancellationToken ct)
    {
        var r = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "AF-WORK", ["version"] = "0.2.0" },
        }, TimeSpan.FromSeconds(90), ct);
        ServerName = r?["serverInfo"]?["name"]?.ToString();
        NegotiatedVersion = r?["protocolVersion"]?.ToString() ?? ProtocolVersion;
        await NotifyAsync("notifications/initialized", null);
    }

    public async Task<List<McpTool>> ListToolsAsync(CancellationToken ct)
    {
        var list = new List<McpTool>();
        string cursor = null;
        for (int page = 0; page < 20; page++)
        {
            var p = new JsonObject();
            if (cursor != null) p["cursor"] = cursor;
            var r = await RequestAsync("tools/list", p, TimeSpan.FromSeconds(60), ct);
            if (r?["tools"] is JsonArray arr)
            {
                foreach (var t in arr)
                {
                    var name = t?["name"]?.ToString();
                    if (string.IsNullOrEmpty(name)) continue;
                    var ann = t["annotations"];
                    list.Add(new McpTool
                    {
                        Name = name,
                        Description = t["description"]?.ToString() ?? t["title"]?.ToString() ?? "",
                        Schema = t["inputSchema"]?.DeepClone() as JsonObject,
                        ReadOnly = Flag(ann, "readOnlyHint"),
                        Destructive = Flag(ann, "destructiveHint"),
                    });
                }
            }
            cursor = r?["nextCursor"]?.ToString();
            if (string.IsNullOrEmpty(cursor)) break;
        }
        return list;
    }

    public async Task<(string Text, bool IsError)> CallToolAsync(string name, JsonObject args, TimeSpan timeout, CancellationToken ct)
    {
        var r = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args ?? new JsonObject() }, timeout, ct);
        return (FormatContent(r), Flag(r, "isError"));
    }

    static bool Flag(JsonNode n, string k) => n?[k] is JsonValue v && v.TryGetValue(out bool b) && b;

    public static string FormatContent(JsonNode r)
    {
        var sb = new StringBuilder();
        if (r?["content"] is JsonArray content)
        {
            foreach (var c in content)
            {
                switch (c?["type"]?.ToString())
                {
                    case "text": sb.AppendLine(c["text"]?.ToString()); break;
                    case "image":
                    case "audio":
                        var len = c["data"]?.ToString()?.Length ?? 0;
                        sb.AppendLine($"[{c["type"]} {c["mimeType"]}, ~{len * 3 / 4} octets — non affiché]");
                        break;
                    case "resource":
                        var res = c["resource"];
                        sb.AppendLine(res?["text"]?.ToString() ?? $"[ressource {res?["uri"]}]");
                        break;
                    case "resource_link":
                        sb.AppendLine($"[lien] {c["name"]} {c["uri"]}");
                        break;
                    default:
                        sb.AppendLine(c?.ToJsonString());
                        break;
                }
            }
        }
        if (sb.Length == 0 && r?["structuredContent"] is JsonNode sc) sb.Append(sc.ToJsonString());
        if (sb.Length == 0) sb.Append("(aucun contenu)");
        return sb.ToString().TrimEnd();
    }

    protected static McpException RpcError(JsonNode err) =>
        new((err?["message"]?.ToString() ?? "erreur du serveur MCP") + (err?["code"] != null ? $" (code {err["code"]})" : ""));

    protected static bool TryId(JsonNode n, out long id)
    {
        id = 0;
        if (n is not JsonValue v) return false;
        if (v.TryGetValue(out long l)) { id = l; return true; }
        if (v.TryGetValue(out int i)) { id = i; return true; }
        return v.TryGetValue(out string s) && long.TryParse(s, out id);
    }
}

/// <summary>Serveur MCP local lancé comme processus (transport stdio, JSON délimité par lignes).</summary>
public sealed class StdioMcpClient : McpClient
{
    readonly Process _p;
    readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode>> _pending = new();
    readonly StringBuilder _err = new();
    readonly object _wlock = new();
    long _next;
    volatile bool _dead;
    string _deadReason;

    public StdioMcpClient(string command, IList<string> args, IDictionary<string, string> env, string cwd)
    {
        var psi = BuildStartInfo(command, args ?? new List<string>());
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = psi.StandardInputEncoding = new UTF8Encoding(false);
        if (!string.IsNullOrEmpty(cwd) && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
        if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        _p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _p.ErrorDataReceived += (s, e) =>
        {
            if (e.Data == null) return;
            lock (_err)
            {
                _err.AppendLine(e.Data);
                if (_err.Length > 6000) _err.Remove(0, _err.Length - 6000);
            }
        };
        try
        {
            if (!_p.Start()) throw new McpException("Impossible de lancer le serveur.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new McpException($"Impossible de lancer « {command} » : {e.Message}. Vérifie que le programme est installé et dans le PATH.");
        }
        _p.BeginErrorReadLine();
        _ = Task.Run(ReadLoop);
    }

    public string StdErrTail
    {
        get { lock (_err) { var s = _err.ToString().Trim(); return s.Length > 1500 ? "…" + s[^1500..] : s; } }
    }

    async Task ReadLoop()
    {
        try
        {
            while (true)
            {
                var line = await _p.StandardOutput.ReadLineAsync();
                if (line == null) break;
                line = line.Trim();
                if (line.Length == 0 || line[0] != '{') continue;
                JsonNode n;
                try { n = JsonNode.Parse(line); } catch { continue; }
                if (n is not JsonObject o) continue;
                bool isRequest = o["method"] != null;
                if (!isRequest && TryId(o["id"], out var id) && _pending.TryRemove(id, out var tcs))
                {
                    if (o["error"] is JsonNode err) tcs.TrySetException(RpcError(err));
                    else tcs.TrySetResult(o["result"]);
                }
                else if (isRequest && o["id"] != null)
                {
                    // requête du serveur : on répond au ping, on refuse le reste (sampling, elicitation…)
                    var method = o["method"]?.ToString();
                    var resp = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = o["id"]!.DeepClone() };
                    if (method == "ping") resp["result"] = new JsonObject();
                    else resp["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Méthode non prise en charge par AF-WORK" };
                    Write(resp);
                }
            }
        }
        catch { }
        Fail("le serveur s'est arrêté");
    }

    void Fail(string reason)
    {
        if (_dead) return;
        _dead = true;
        int? code = null;
        try { if (_p.HasExited) code = _p.ExitCode; } catch { }
        var tail = StdErrTail;
        _deadReason = reason + (code != null ? $" (code {code})" : "") + (tail.Length > 0 ? "\n" + tail : "");
        foreach (var kv in _pending) kv.Value.TrySetException(new McpException(_deadReason));
        _pending.Clear();
    }

    void Write(JsonObject o)
    {
        try
        {
            lock (_wlock)
            {
                _p.StandardInput.WriteLine(o.ToJsonString());
                _p.StandardInput.Flush();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Fail("impossible d'écrire vers le serveur");
        }
    }

    protected override async Task<JsonNode> RequestAsync(string method, JsonObject prms, TimeSpan timeout, CancellationToken ct)
    {
        if (_dead) throw new McpException(_deadReason ?? "serveur arrêté");
        long id = Interlocked.Increment(ref _next);
        var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = prms ?? new JsonObject() });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var reg = cts.Token.Register(() => tcs.TrySetCanceled());
        try
        {
            return await tcs.Task;
        }
        catch (TaskCanceledException)
        {
            Write(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/cancelled", ["params"] = new JsonObject { ["requestId"] = id } });
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new McpException($"délai dépassé ({timeout.TotalSeconds:0} s) pour {method}");
        }
        finally { _pending.TryRemove(id, out _); }
    }

    protected override Task NotifyAsync(string method, JsonObject prms)
    {
        var o = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (prms != null) o["params"] = prms;
        Write(o);
        return Task.CompletedTask;
    }

    public override void Dispose()
    {
        Fail("serveur arrêté");
        try { _p.StandardInput.Close(); } catch { }
        try { if (!_p.WaitForExit(1500)) _p.Kill(true); } catch { }
        try { _p.Dispose(); } catch { }
    }

    // ---------------------------------------------------------------- lancement sous Windows
    static ProcessStartInfo BuildStartInfo(string command, IList<string> args)
    {
        var resolved = ResolveExecutable(command);
        if (resolved != null && Path.GetExtension(resolved).ToLowerInvariant() is ".exe" or ".com")
        {
            var psi = new ProcessStartInfo(resolved);
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }
        // scripts .cmd / .bat (npx, npm, uvx…) ou commande non trouvée : passage par cmd.exe
        var line = Quote(resolved ?? command) + string.Concat(args.Select(a => " " + Quote(a)));
        return new ProcessStartInfo("cmd.exe") { Arguments = "/d /s /c \"" + line + "\"" };
    }

    static string Quote(string a) =>
        a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c is '"' or '&' or '|' or '<' or '>' or '^' or '(' or ')')
     ? a
            : "\"" + a.Replace("\"", "\\\"") + "\"";

    public static string ResolveExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var exts = Path.HasExtension(command)
     ? new[] { "" }
            : (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<string> Candidates(string basePath) => exts.Select(e => basePath + e);
        if (Path.IsPathRooted(command) || command.Contains('\\') || command.Contains('/'))
            return Candidates(Path.GetFullPath(command)).FirstOrDefault(File.Exists);
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var d in dirs)
        {
            string dir;
            try { dir = Environment.ExpandEnvironmentVariables(d.Trim().Trim('"')); } catch { continue; }
            foreach (var c in Candidates(Path.Combine(dir, command)))
                if (File.Exists(c)) return c;
        }
        return null;
    }
}

/// <summary>Serveur MCP distant (transport « Streamable HTTP »).</summary>
public sealed class HttpMcpClient : McpClient
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly Uri _url;
    readonly Dictionary<string, string> _headers;
    string _session;
    long _next;

    public HttpMcpClient(string url, IDictionary<string, string> headers)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out _url) || (_url.Scheme != "https" && _url.Scheme != "http"))
            throw new McpException($"URL invalide : {url}");
        _headers = headers != null ? new Dictionary<string, string>(headers) : new();
    }

    HttpRequestMessage Build(HttpMethod m, JsonObject body)
    {
        var req = new HttpRequestMessage(m, _url);
        if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        if (_session != null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
        if (NegotiatedVersion != null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", NegotiatedVersion);
        foreach (var kv in _headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        return req;
    }

    protected override async Task<JsonNode> RequestAsync(string method, JsonObject prms, TimeSpan timeout, CancellationToken ct)
    {
        long id = Interlocked.Increment(ref _next);
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = prms ?? new JsonObject() };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var req = Build(HttpMethod.Post, body);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (resp.Headers.TryGetValues("Mcp-Session-Id", out var sid)) _session = sid.FirstOrDefault() ?? _session;
            if (!resp.IsSuccessStatusCode)
            {
                var t = await resp.Content.ReadAsStringAsync(cts.Token);
                t = Regex.Replace(t, @"\s+", " ").Trim();
                throw new McpException($"HTTP {(int)resp.StatusCode}" + (t.Length > 0 ? " — " + (t.Length > 200 ? t[..200] + "…" : t) : "") +
             ((int)resp.StatusCode == 401 ? " (authentification requise : ajoute un en-tête Authorization)" : ""));
            }
            var ctype = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (ctype.Contains("event-stream"))
            {
                using var rd = new StreamReader(await resp.Content.ReadAsStreamAsync(cts.Token), Encoding.UTF8);
                var data = new StringBuilder();
                while (true)
                {
                    var line = await rd.ReadLineAsync(cts.Token);
                    if (line == null) break;
                    if (line.Length == 0)
                    {
                        if (data.Length > 0 && Match(data.ToString(), id) is JsonNode found) return Result(found);
                        data.Clear();
                        continue;
                    }
                    if (line.StartsWith("data:")) { if (data.Length > 0) data.Append('\n'); data.Append(line[5..].TrimStart()); }
                }
                if (data.Length > 0 && Match(data.ToString(), id) is JsonNode last) return Result(last);
                throw new McpException("flux terminé sans réponse du serveur MCP");
            }
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            var m = Match(text, id) ?? throw new McpException("réponse inattendue du serveur MCP");
            return Result(m);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new McpException($"délai dépassé ({timeout.TotalSeconds:0} s) pour {method}");
        }
        catch (HttpRequestException e)
        {
            throw new McpException("connexion impossible : " + e.Message);
        }
    }

    static JsonNode Match(string json, long id)
    {
        JsonNode n;
        try { n = JsonNode.Parse(json); } catch { return null; }
        if (n is JsonArray arr) return arr.FirstOrDefault(x => TryId(x?["id"], out var i) && i == id);
        return n is JsonObject o && TryId(o["id"], out var j) && j == id ? o : null;
    }

    static JsonNode Result(JsonNode o) => o?["error"] is JsonNode e ? throw RpcError(e) : o?["result"];

    protected override async Task NotifyAsync(string method, JsonObject prms)
    {
        var o = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (prms != null) o["params"] = prms;
        try
        {
            using var req = Build(HttpMethod.Post, o);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var resp = await Http.SendAsync(req, cts.Token);
        }
        catch { }
    }

    public override void Dispose()
    {
        if (_session == null) return;
        try
        {
            var req = Build(HttpMethod.Delete, null);
            _ = Http.SendAsync(req).ContinueWith(t => req.Dispose());
        }
        catch { }
    }
}

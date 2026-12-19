using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AFWork.Api;

public sealed class ApiException(int status, string body, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Body { get; } = body;
}

/// <summary>Client HTTP de l'API France Student (api.francestudent.ai), authentifié par le jeton de FsAuth.</summary>
public sealed class FsApi
{
    public const string BaseUrl = "https://api.francestudent.ai";
    readonly HttpClient _http;
    readonly FsAuth _auth;

    public FsApi(FsAuth auth)
    {
        _auth = auth;
        _http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
        })
        {
            BaseAddress = new Uri(BaseUrl),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AF-WORK/0.3 (Windows)");
    }

    async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, bool stream, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var token = await _auth.GetTokenAsync(attempt > 0);
            var req = make();
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (_auth.DeviceId != null) req.Headers.TryAddWithoutValidation("francestudent-device-id", _auth.DeviceId);
            HttpResponseMessage resp;
            try
            {
                using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
                first.CancelAfter(TimeSpan.FromSeconds(stream ? 90 : 45));
                resp = await _http.SendAsync(req, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, first.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ApiException(0, null, "France Student ne répond pas (délai dépassé).");
            }
            catch (HttpRequestException e)
            {
                throw new ApiException(0, null, "Connexion à l'API impossible : " + e.Message);
            }
            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) { resp.Dispose(); continue; }
            return resp;
        }
    }

    public async Task<JsonNode> GetJsonAsync(string path, CancellationToken ct = default)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), false, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, body);
        return string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
    }

    public async Task<byte[]> GetBytesAsync(string path, CancellationToken ct = default)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), false, ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task PostAsync(string path, JsonObject body = null, CancellationToken ct = default)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = body == null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        }, false, ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }

    public async Task<JsonNode> PostJsonAsync(string path, JsonObject body = null, CancellationToken ct = default)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = body == null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        }, false, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, text);
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    public async Task<JsonNode> PatchJsonAsync(string path, JsonObject body, CancellationToken ct = default)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Patch, path)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        }, false, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, text);
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    public async Task DeleteAsync(string path, CancellationToken ct = default)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, path), false, ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// POST suivi de la lecture du flux SSE. Appelle onEvent(type, data, id) pour chaque événement.
    /// Renvoie vrai si un événement terminal (completed / error / cancelled) a été reçu.
    /// Une coupure réseau pendant la lecture lève ApiException(0) : l'appelant peut se rattacher.
    /// </summary>
    public async Task<bool> StreamAsync(string path, JsonObject body, Action<string, JsonNode, string> onEvent, CancellationToken ct)
    {
        var json = body.ToJsonString();
        using var resp = await SendAsync(() =>
        {
            var r = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            return r;
        }, true, ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var rd = new StreamReader(stream, Encoding.UTF8);
        return await ReadSseAsync(rd, onEvent, ct);
    }

    /// <summary>Se rattache au flux d'une génération en cours (GET /chats/{id}/stream), sans relancer le modèle.</summary>
    public async Task<bool> AttachAsync(string path, string lastEventId, Action<string, JsonNode, string> onEvent, CancellationToken ct)
    {
        using var resp = await SendAsync(() =>
               {
                   var r = new HttpRequestMessage(HttpMethod.Get, path);
                   r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                   if (!string.IsNullOrEmpty(lastEventId)) r.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);
                   return r;
               }, true, ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var rd = new StreamReader(stream, Encoding.UTF8);
        return await ReadSseAsync(rd, onEvent, ct);
    }

    /// <summary>Envoie un fichier (POST /filesv2, multipart). Renvoie son identifiant.</summary>
    public async Task<string> UploadAsync(string filePath, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, ct);
        var name = Path.GetFileName(filePath);
        using var resp = await SendAsync(() =>
        {
            var form = new MultipartFormDataContent();
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue(MimeOf(name));
            form.Add(part, "file", name);
            return new HttpRequestMessage(HttpMethod.Post, "/filesv2") { Content = form };
        }, false, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw Fail((int)resp.StatusCode, body);
        var j = JsonNode.Parse(body);
        return j?["id"]?.ToString() ?? j?["uuid"]?.ToString() ?? throw new ApiException(0, body, "Réponse inattendue après l'envoi du fichier.");
    }

    public static string MimeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".txt" or ".log" => "text/plain",
        ".md" => "text/markdown",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".html" or ".htm" => "text/html",
        ".xml" => "application/xml",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".py" or ".cs" or ".js" or ".ts" or ".java" or ".c" or ".cpp" or ".h" or ".rs" or ".go" or ".php" or ".rb" or ".sql" or ".ps1" or ".sh" => "text/plain",
        _ => "application/octet-stream",
    };

    /// <summary>Lit un flux Server-Sent Events. Les lignes de commentaire (« : keepalive ») sont ignorées.</summary>
    public static async Task<bool> ReadSseAsync(TextReader rd, Action<string, JsonNode, string> onEvent, CancellationToken ct, int idleSeconds = 150)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        string ev = null, id = null;
        var data = new StringBuilder();
        bool terminal = false;

        void Dispatch()
        {
            if (data.Length == 0) { ev = null; id = null; return; }
            JsonNode node = null;
            try { node = JsonNode.Parse(data.ToString()); } catch { }
            data.Clear();
            var evId = id;
            id = null;
            if (node is null) { ev = null; return; }
            var type = (node is JsonObject o && o["type"] is JsonValue tv && tv.TryGetValue(out string t)) ? t : ev;
            ev = null;
            if (type is "completed" or "error" or "cancelled") terminal = true;
            onEvent(type ?? "", node, evId);
        }

        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(idleSeconds));
            string line;
            try { line = await rd.ReadLineAsync(idle.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ApiException(0, null, $"Le flux ne répond plus ({idleSeconds} s sans données).");
            }
            catch (Exception e) when ((e is IOException || e is HttpRequestException) && !ct.IsCancellationRequested)
            {
                throw new ApiException(0, null, "Connexion interrompue pendant la réponse.");
            }
            if (line == null) break;
            if (line.Length == 0) { Dispatch(); if (terminal) break; continue; }
            if (line[0] == ':') continue;
            int i = line.IndexOf(':');
            var field = i < 0 ? line : line[..i];
            var value = i < 0 ? "" : line[(i + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            if (field == "event") ev = value;
            else if (field == "id") id = value;
            else if (field == "data") { if (data.Length > 0) data.Append('\n'); data.Append(value); }
        }
        if (!terminal) Dispatch();
        return terminal;
    }

    /// <summary>Message d'erreur lisible, d'après le statut et le corps de la réponse.</summary>
    public static ApiException Fail(int status, string body)
    {
        string msg = null, reset = null;
        try
        {
            var j = JsonNode.Parse(body ?? "");
            msg = Pick(j, "message") ?? Pick(j, "error") ?? Pick(j, "detail") ?? Pick(j, "title");
            reset = Pick(j, "resetAt") ?? Pick(j, "reset_at");
        }
        catch
        {
            var t = Regex.Replace(Regex.Replace(body ?? "", "<[^>]+>", " "), @"\s+", " ").Trim();
            if (t.Length > 0) msg = t.Length > 200 ? t[..200] + "…" : t;
        }
        var server = string.IsNullOrWhiteSpace(msg) ? "" : $" — {msg}";
        string text = status switch
        {
            401 => "Session expirée : reconnecte-toi.",
            403 when Regex.IsMatch(body ?? "", "client.?tool|2026_11", RegexOptions.IgnoreCase) =>
         "Les outils client (modes Work et Code) ne sont pas activés sur ton compte France Student." + server,
            403 => "Accès refusé par France Student (403)." + server +
            "\nSi cela arrive à chaque envoi, les outils client (modes Work et Code) ne sont probablement pas activés sur ton compte.",
            400 when Regex.IsMatch(body ?? "", "not supported by this model", RegexOptions.IgnoreCase) =>
         "Ce modèle ne prend pas en charge les outils. Choisis un modèle GPT ou Claude.",
            400 => "Requête refusée (400)." + server,
            402 or 429 => "Quota ou limite atteinte (" + status + ")." + server + (reset != null ? $" Réinitialisation : {FormatDate(reset)}." : ""),
            404 => "Conversation introuvable (404)." + server,
            409 => "Aucun appel d'outil en attente (409)." + server,
            >= 500 => $"Erreur du serveur France Student ({status})." + server,
            _ => $"Erreur HTTP {status}." + server,
        };
        return new ApiException(status, body, text);
    }

    static string Pick(JsonNode j, string k)
    {
        var n = j?[k];
        if (n is JsonValue v && v.TryGetValue(out string s) && !string.IsNullOrWhiteSpace(s)) return s;
        if (n is JsonObject o) return Pick(o, "message");
        return null;
    }

    public static string FormatDate(string iso) =>
        DateTimeOffset.TryParse(iso, out var d) ? d.ToLocalTime().ToString("dd/MM HH:mm") : iso;
}

using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using AFWork.Core;
using Microsoft.Web.WebView2.Core;

namespace AFWork.Api;

public sealed class AuthException(string message, bool needsLogin = false) : Exception(message)
{
    public bool NeedsLogin { get; } = needsLogin;
}

/// <summary>
/// Authentification France Student, comme le SDK officiel du dépôt FranceStudent :
/// cookie de session <c>next-auth.session-token</c> de ia.francestudent.org, échangé contre un
/// jeton d'accès court (JWT) via <c>GET /api/auth/api-token</c>, renouvelé 60 s avant expiration.
///
/// Tout passe par un vrai navigateur (WebView2/Edge) sur le vrai site : connexion WHMCS,
/// captcha et double authentification éventuels, appel api-token (avec les en-têtes client du site,
/// comme le SDK : sans eux le serveur répond « Invalid client metadata »). Pas de faux User-Agent.
/// Les cookies restent dans le profil WebView2 de l'application, chiffré par Windows (DPAPI).
/// </summary>
public sealed class FsAuth : IDisposable
{
    public const string Origin = "https://ia.francestudent.org";
    const string Host = "ia.francestudent.org";
    const string DeviceCookie = "francestudent-device-id";
    // En-têtes client de l'application web officielle (mêmes valeurs que le SDK) : sans eux, api-token répond 400.
    public const string ClientPlatform = "web_fs_ai";
    public const string ClientVersion = "4005601";
    static readonly Regex SessionCookieName = new(@"^(__Secure-)?next-auth\.session-token(\.\d+)?$", RegexOptions.Compiled);

    Window _win;
    Border _host;
    TextBlock _banner;
    CoreWebView2Controller _ctl;
    CoreWebView2 _web;
    readonly Channel<string> _navs = Channel.CreateUnbounded<string>();
    readonly SemaphoreSlim _lock = new(1, 1);
    string _token;
    DateTime _expUtc;
    bool _disposing;
    bool _userClosed;

    public string DeviceId { get; private set; }
    public string UserLabel { get; private set; }
    public Action<string> Status { get; set; }

    // ------------------------------------------------------------ navigateur
    /// <summary>Nom du profil WebView2 d'un compte (null pour le compte d'origine, qui utilise le profil par défaut).</summary>
    public static string ProfileName(string accountId) => accountId == "default" ? null : "fs-" + accountId;

    /// <summary>Compte associé (profil navigateur séparé : cookies et session propres à chaque compte).</summary>
    public string AccountId { get; private set; } = "default";

    public async Task InitAsync(Window owner, string profileDir = null, string accountId = null)
    {
        if (!string.IsNullOrEmpty(accountId)) AccountId = accountId;
        _banner = new TextBlock
        {
            Padding = new Thickness(14, 9, 14, 9),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xE6, 0xDE)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x1E, 0x1D)),
        };
        _host = new Border();
        var dock = new DockPanel();
        DockPanel.SetDock(_banner, Dock.Top);
        dock.Children.Add(_banner);
        dock.Children.Add(_host);

        _win = new Window
        {
            Title = "Connexion — France Student",
            Width = 560,
            Height = 780,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
            Content = dock,
        };
        if (owner != null && owner.IsVisible) _win.Owner = owner;
        _win.Closing += (s, e) =>
        {
            if (_disposing) return;
            e.Cancel = true;
            _userClosed = true;
            _win.Hide();
        };
        _host.SizeChanged += (s, e) => Resize();

        var hwnd = new WindowInteropHelper(_win).EnsureHandle();
        var profile = profileDir ?? AppPaths.WebView;
        Directory.CreateDirectory(profile);
        var env = await CoreWebView2Environment.CreateAsync(null, profile, new CoreWebView2EnvironmentOptions { Language = "fr-FR" });
        // un profil WebView2 par compte : les cookies de session ne se mélangent pas
        // Le compte d'origine garde le profil par défaut (dossier « Default ») : nommer ce profil
        // « Default » créerait un autre dossier (WV2Profile_default) et perdrait la session existante.
        if (AccountId == "default")
            _ctl = await env.CreateCoreWebView2ControllerAsync(hwnd);
        else
        {
            var opts = env.CreateCoreWebView2ControllerOptions();
            opts.ProfileName = ProfileName(AccountId);
            _ctl = await env.CreateCoreWebView2ControllerAsync(hwnd, opts);
        }
        _web = _ctl.CoreWebView2;
        _web.Settings.IsStatusBarEnabled = false;
        _web.Settings.AreDevToolsEnabled = false;
        _web.Settings.IsPasswordAutosaveEnabled = false;
        _web.Settings.IsGeneralAutofillEnabled = false;
        _web.NewWindowRequested += (s, e) => { e.Handled = true; _web.Navigate(e.Uri); };
        _web.NavigationCompleted += (s, e) => _navs.Writer.TryWrite(_web.Source);
        _ctl.IsVisible = true;
    }

    void Resize()
    {
        if (_ctl == null || _host == null) return;
        var src = PresentationSource.FromVisual(_host);
        double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        var top = _host.TranslatePoint(new Point(0, 0), _win);
        _ctl.Bounds = new System.Drawing.Rectangle((int)(top.X * sx), (int)(top.Y * sy),
            Math.Max(1, (int)(_host.ActualWidth * sx)), Math.Max(1, (int)(_host.ActualHeight * sy)));
    }

    void ShowBrowser(string message)
    {
        _banner.Text = message;
        _userClosed = false;
        if (!_win.IsVisible) _win.Show();
        _win.Activate();
        Resize();
        Status?.Invoke(message);
    }

    void HideBrowser()
    {
        if (_win.IsVisible) _win.Hide();
    }

    void DrainNavs()
    {
        while (_navs.Reader.TryRead(out _)) { }
    }

    async Task<string> NextNavAsync(int timeoutMs)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try { return await _navs.Reader.ReadAsync(cts.Token); }
        catch (OperationCanceledException) { return null; }
    }

    async Task GoAsync(string url, int timeoutMs = 30000)
    {
        DrainNavs();
        _web.Navigate(url);
        if (await NextNavAsync(timeoutMs) == null)
            throw new AuthException("Le site France Student ne répond pas. Vérifie ta connexion Internet.");
    }

    /// <summary>Exécute du JavaScript asynchrone dans la page et renvoie sa valeur (JSON).</summary>
    async Task<JsonNode> EvalAsync(string asyncBody, int timeoutMs = 30000)
    {
        var id = "r" + Guid.NewGuid().ToString("N");
        var start =
            "(function(){window.__fs=window.__fs||{};(async()=>{" + asyncBody + "})()" +
            ".then(v=>{window.__fs['" + id + "']={ok:true,v:(v===undefined?null:v)}}," +
            "e=>{window.__fs['" + id + "']={ok:false,v:String((e&&e.message)||e)}});return 1;})()";
        await _web.ExecuteScriptAsync(start);
        var poll = "(function(){var x=window.__fs&&window.__fs['" + id + "'];if(!x)return null;delete window.__fs['" + id + "'];return JSON.stringify(x);})()";
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(120);
            string raw;
            try { raw = await _web.ExecuteScriptAsync(poll); }
            catch { continue; }
            if (raw == null || raw == "null") continue;
            var s = JsonSerializer.Deserialize<string>(raw);
            var o = JsonNode.Parse(s)!;
            if (o["ok"]?.GetValue<bool>() != true) throw new AuthException("Erreur dans la page : " + o["v"]);
            return o["v"];
        }
        throw new TimeoutException("La page n'a pas répondu à temps.");
    }

    bool OnOrigin()
    {
        try { return new Uri(_web.Source).Host.Equals(Host, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    async Task EnsureOnOriginAsync()
    {
        if (!OnOrigin()) await GoAsync(Origin + "/api/auth/session");
        await PassChallengeAsync();
    }

    const string AnalyzeJs = @"
const t=((document.body&&document.body.innerText)||'').slice(0,20000);
const head=(document.title||'')+' '+t.slice(0,600);
const vis=e=>!!(e&&(e.offsetWidth||e.offsetHeight||e.getClientRects().length));
const pws=[...document.querySelectorAll('input[type=password]')];
const pw=pws.some(vis)||pws.length>0;
const captcha=!!document.querySelector('.g-recaptcha,.h-captcha,.cf-turnstile,iframe[src*=""recaptcha""],iframe[src*=""hcaptcha""],iframe[src*=""turnstile""]');
const twofa=/double authentification|authentification (?:à|a) deux|two-?factor|\b2fa\b|code de v[ée]rification|authenticator|totp/i.test(t);
const al=[...document.querySelectorAll('.alert-danger,.alert-error,.login-error,.errorbox,.alert.alert-warning')].find(e=>vis(e)&&!e.closest('.modal,[hidden],[aria-hidden=""true""]')&&(e.innerText||'').trim());
const challenge=/just a moment|un instant|cf-chl|attention required|checking your browser|vérification que vous êtes humain|verify you are human/i.test(head)||!!document.querySelector('#challenge-form,#cf-challenge-running');
let consent=false;
for(const f of document.forms){
  const hasIn=[...f.querySelectorAll('input')].some(i=>{const ty=(i.getAttribute('type')||'text').toLowerCase();return ['text','email','tel','password'].includes(ty)&&!i.disabled&&i.name;});
  if(hasIn)continue;
  const b=[...f.querySelectorAll('button,input[type=submit]')].find(b=>/autoris|authori[sz]e|approve|allow|accepter|accept/i.test((b.name||'')+' '+(b.value||'')+' '+(b.innerText||'')));
  if(b){consent=true;break;}
}
return {url:location.href,title:document.title,pw,captcha,twofa,alert:al?al.innerText.trim().slice(0,200):'',challenge,consent};";

    const string ConsentJs = @"
for(const f of document.forms){
  const b=[...f.querySelectorAll('button,input[type=submit]')].find(b=>/autoris|authori[sz]e|approve|allow|accepter|accept/i.test((b.name||'')+' '+(b.value||'')+' '+(b.innerText||'')));
  if(b){setTimeout(()=>b.click(),50);return true;}
}
return false;";

    static string FillJs(string email, string password) =>
        "const EMAIL=" + JsonSerializer.Serialize(email) + ",PASS=" + JsonSerializer.Serialize(password) + @";
const vis=e=>!!(e&&(e.offsetWidth||e.offsetHeight||e.getClientRects().length));
const pws=[...document.querySelectorAll('input[type=password]')];
const pw=pws.find(vis)||pws[0];
if(!pw)return false;
const form=pw.form||pw.closest('form')||document;
const cands=[...form.querySelectorAll('input')].filter(i=>['text','email','tel',''].includes((i.getAttribute('type')||'text').toLowerCase())&&i.name&&!i.disabled);
const user=cands.find(i=>/user|mail|login|ident/i.test(i.name+' '+i.id))||cands[0];
const setv=(el,v)=>{const d=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value');d.set.call(el,v);el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));};
if(user)setv(user,EMAIL);
setv(pw,PASS);
const rem=form.querySelector('input[type=checkbox][name*=remember i],input[type=checkbox][id*=remember i]');
if(rem&&!rem.checked)rem.click();
const btn=form.querySelector('button[type=submit],input[type=submit],button:not([type])');
setTimeout(()=>{if(btn)btn.click();else if(form.requestSubmit)form.requestSubmit();else if(form.submit)form.submit();},60);
return true;";

    async Task<JsonNode> AnalyzeAsync()
    {
        try { return await EvalAsync(AnalyzeJs, 5000); }
        catch { return null; }
    }

    static bool B(JsonNode n, string k) => n?[k] is JsonValue v && v.TryGetValue(out bool b) && b;
    static string S(JsonNode n, string k) => n?[k] is JsonValue v && v.TryGetValue(out string s) ? s : null;

    /// <summary>Si Cloudflare affiche une vérification, on la montre à l'utilisateur.</summary>
    async Task PassChallengeAsync()
    {
        var pg = await AnalyzeAsync();
        if (!B(pg, "challenge")) return;
        ShowBrowser("France Student vérifie ton navigateur. Termine la vérification si elle te le demande.");
        var until = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < until)
        {
            if (_userClosed) throw new AuthException("Vérification annulée.");
            await NextNavAsync(3000);
            pg = await AnalyzeAsync();
            if (pg != null && !B(pg, "challenge")) { HideBrowser(); return; }
        }
        HideBrowser();
        throw new AuthException("La vérification anti-robot de France Student n'a pas abouti.");
    }

    // ------------------------------------------------------------ cookies
    async Task<List<CoreWebView2Cookie>> CookiesAsync() => await _web.CookieManager.GetCookiesAsync(Origin);

    public async Task<bool> HasSessionCookieAsync() =>
        (await CookiesAsync()).Any(c => SessionCookieName.IsMatch(c.Name) && c.Value.Length > 0);

    async Task EnsureDeviceIdAsync()
    {
        var c = (await CookiesAsync()).FirstOrDefault(x => x.Name == DeviceCookie);
        if (c != null && c.Value.Length > 0) { DeviceId = c.Value; return; }
        DeviceId = Guid.NewGuid().ToString();
        var nc = _web.CookieManager.CreateCookie(DeviceCookie, DeviceId, Host, "/");
        nc.IsSecure = true;
        nc.SameSite = CoreWebView2CookieSameSiteKind.Lax;
        nc.Expires = DateTime.Now.AddYears(1);
        _web.CookieManager.AddOrUpdateCookie(nc);
    }

    /// <summary>Extrait les cookies de session d'une valeur brute ou d'un en-tête Cookie complet.</summary>
    public static List<(string Name, string Value)> ParseTokenInput(string input)
    {
        var s = (input ?? "").Trim().Trim('"', '\'');
        if (s.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)) s = s[7..].Trim();
        if (s.Length == 0) throw new AuthException("Colle d'abord ton jeton de session.");
        var list = new List<(string, string)>();
        if (s.Contains('='))
        {
            foreach (var part in s.Split(';'))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                var name = part[..i].Trim();
                var value = part[(i + 1)..].Trim();
                if (SessionCookieName.IsMatch(name) && value.Length > 0) list.Add((name, value));
            }
            if (list.Count == 0) throw new AuthException("Aucun cookie « next-auth.session-token » trouvé dans le texte collé.");
        }
        else
        {
            if (Regex.IsMatch(s, @"[\s;,]")) throw new AuthException("Le jeton contient des caractères inattendus (espaces, virgules…).");
            list.Add(("next-auth.session-token", s));
        }
        return list;
    }

    // ------------------------------------------------------------ session
    /// <summary>Vrai si une session France Student valide existe déjà.</summary>
    public async Task<bool> RestoreAsync()
    {
        if (!await HasSessionCookieAsync()) return false;
        try
        {
            await EnsureOnOriginAsync();
            await EnsureDeviceIdAsync();
            await GetTokenAsync(true);
            await LoadUserAsync();
            return true;
        }
        catch (AuthException e) when (e.NeedsLogin) { return false; }
    }

    async Task LoadUserAsync()
    {
        try
        {
            var r = await EvalAsync("const r=await fetch('/api/auth/session',{credentials:'include'});return await r.text();", 15000);
            var j = JsonNode.Parse(r?.ToString() ?? "{}");
            var u = j?["user"];
            UserLabel = S(u, "email") ?? S(u, "name");
        }
        catch { }
    }

    public async Task<string> GetTokenAsync(bool force = false)
    {
        await _lock.WaitAsync();
        try
        {
            if (!force && _token != null && DateTime.UtcNow < _expUtc.AddSeconds(-60)) return _token;
            if (_web == null) throw new AuthException("Navigateur de connexion non initialisé.");
            await EnsureOnOriginAsync();
            if (DeviceId == null) await EnsureDeviceIdAsync();
            var r = await EvalAsync(TokenFetchJs(DeviceId) + "return {status:r.status,body:await r.text()};", 30000);
            int st = r?["status"]?.GetValue<int>() ?? 0;
            var body = S(r, "body") ?? "";
            if (st == 401) { _token = null; throw new AuthException("Session France Student expirée : reconnecte-toi.", true); }
            if (st != 200) throw new AuthException($"Impossible d'obtenir un jeton d'accès (HTTP {st}). {Short(body)}");
            JsonNode j;
            try { j = JsonNode.Parse(body); } catch { throw new AuthException("Réponse inattendue du serveur de connexion."); }
            var tok = S(j, "accessToken");
            if (string.IsNullOrEmpty(tok)) { _token = null; throw new AuthException("Aucune session active : connecte-toi.", true); }
            _token = tok;
            long? expAt = j?["expiresAt"] is JsonValue ea && ea.TryGetValue(out long a) ? a : null;
            long? expIn = j?["expiresIn"] is JsonValue ei && ei.TryGetValue(out long b) ? b : null;
            _expUtc = expAt is long x && x > 0 ? DateTimeOffset.FromUnixTimeSeconds(x).UtcDateTime
                : DateTime.UtcNow.AddSeconds(expIn is long y && y > 0 ? y : 300);
            return _token;
        }
        finally { _lock.Release(); }
    }

    static string TokenFetchJs(string deviceId) =>
        "const r=await fetch('/api/auth/api-token',{credentials:'include',headers:{'Accept':'*/*'," +
            "'francestudent-client-platform':" + JsonSerializer.Serialize(ClientPlatform) + "," +
                "'francestudent-client-version':" + JsonSerializer.Serialize(ClientVersion) + "," +
                    "'francestudent-device-id':" + JsonSerializer.Serialize(deviceId ?? "") + "}});";

    static string Short(string s)
    {
        s = Regex.Replace(Regex.Replace(s ?? "", "<[^>]+>", " "), @"\s+", " ").Trim();
        return s.Length > 160 ? s[..160] + "…" : s;
    }

    // ------------------------------------------------------------ connexion
    public async Task LoginWithCredentialsAsync(string email, string password, CancellationToken ct)
    {
        Status?.Invoke("Connexion à France Student…");
        _token = null;
        await GoAsync(Origin + "/api/auth/session");
        await PassChallengeAsync();
        await EnsureDeviceIdAsync();

        var start = await EvalAsync(@"
let pid='whmcs';
try{const p=await (await fetch('/api/auth/providers')).json();const k=Object.keys(p||{});const o=k.find(x=>p[x]&&(p[x].type==='oauth'||p[x].type==='oidc'));if(o)pid=o;else if(k.length)pid=k[0];}catch(e){}
const c=await (await fetch('/api/auth/csrf')).json();
const r=await fetch('/api/auth/signin/'+encodeURIComponent(pid),{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded','X-Auth-Return-Redirect':'1'},body:new URLSearchParams({csrfToken:c.csrfToken,callbackUrl:location.origin+'/'})});
const t=await r.text();let u=null;try{u=JSON.parse(t).url}catch(e){}
return {status:r.status,url:u};");
        var url = S(start, "url");
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var authUri) || authUri.Scheme != "https")
            throw new AuthException("Impossible de démarrer la connexion France Student (page de connexion introuvable).");

        Status?.Invoke("Ouverture de la page de connexion…");
        DrainNavs();
        _web.Navigate(url);

        bool submitted = false, shown = false;
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (shown && _userClosed) throw new AuthException("Connexion annulée.");
            var nav = await NextNavAsync(shown ? 2000 : 9000);

            Uri cur = null;
            try { cur = new Uri(_web.Source); } catch { }
            bool onApp = cur != null && cur.Host.Equals(Host, StringComparison.OrdinalIgnoreCase);
            if (onApp && cur.AbsolutePath.StartsWith("/api/auth/error", StringComparison.OrdinalIgnoreCase))
            {
                HideBrowser();
                throw new AuthException("France Student a refusé la connexion (" + (cur.Query.TrimStart('?') is { Length: > 0 } q ? q : "erreur inconnue") + ").");
            }
            if (onApp && await HasSessionCookieAsync())
            {
                if (cur.AbsolutePath.StartsWith("/api/auth/callback", StringComparison.OrdinalIgnoreCase)) continue;
                HideBrowser();
                Status?.Invoke("Connecté. Récupération du jeton d'accès…");
                await GetTokenAsync(true);
                await LoadUserAsync();
                return;
            }
            if (onApp) continue;

            var pg = await AnalyzeAsync();
            if (pg == null) continue;

            if (B(pg, "challenge"))
            {
                if (!shown) { ShowBrowser("Termine la vérification anti-robot dans cette fenêtre."); shown = true; deadline = DateTime.UtcNow.AddMinutes(5); }
                continue;
            }
            if (B(pg, "pw"))
            {
                if (!submitted)
                {
                    Status?.Invoke("Envoi des identifiants…");
                    bool ok = false;
                    try { ok = (await EvalAsync(FillJs(email, password), 5000))?.GetValue<bool>() == true; } catch { }
                    password = null;
                    submitted = true;
                    if (!ok || B(pg, "captcha"))
                    {
                        ShowBrowser(B(pg, "captcha")
                            ? "Résous la vérification (captcha), puis valide la connexion."
                            : "Termine la connexion dans cette fenêtre.");
                        shown = true; deadline = DateTime.UtcNow.AddMinutes(5);
                    }
                    continue;
                }
                var alert = S(pg, "alert");
                if (!shown && !string.IsNullOrWhiteSpace(alert))
                {
                    HideBrowser();
                    throw new AuthException("Connexion refusée : " + alert);
                }
                if (!shown && nav == null)
                {
                    ShowBrowser("Termine la connexion dans cette fenêtre.");
                    shown = true; deadline = DateTime.UtcNow.AddMinutes(5);
                }
                continue;
            }
            if (B(pg, "twofa"))
            {
                if (!shown) { ShowBrowser("Saisis ton code de double authentification."); shown = true; deadline = DateTime.UtcNow.AddMinutes(5); }
                continue;
            }
            if (B(pg, "consent"))
            {
                Status?.Invoke("Autorisation de l'application…");
                try { await EvalAsync(ConsentJs, 5000); } catch { }
                continue;
            }
            if (nav == null && !shown)
            {
                ShowBrowser("Termine la connexion dans cette fenêtre.");
                shown = true; deadline = DateTime.UtcNow.AddMinutes(5);
            }
        }
        HideBrowser();
        throw new AuthException("La connexion a pris trop de temps. Réessaie, ou utilise la connexion par jeton.");
    }

    public async Task LoginWithTokenAsync(string input)
    {
        var cookies = ParseTokenInput(input);
        Status?.Invoke("Vérification du jeton…");
        _token = null;
        foreach (var c in await CookiesAsync())
            if (SessionCookieName.IsMatch(c.Name)) _web.CookieManager.DeleteCookie(c);
        foreach (var (name, value) in cookies)
        {
            var c = _web.CookieManager.CreateCookie(name, value, Host, "/");
            c.IsSecure = true;
            c.IsHttpOnly = true;
            c.SameSite = CoreWebView2CookieSameSiteKind.Lax;
            c.Expires = DateTime.Now.AddDays(30);
            _web.CookieManager.AddOrUpdateCookie(c);
        }
        await GoAsync(Origin + "/api/auth/session");
        await PassChallengeAsync();
        await EnsureDeviceIdAsync();
        try { await GetTokenAsync(true); }
        catch (AuthException e) when (e.NeedsLogin)
        {
            foreach (var c in await CookiesAsync())
                if (SessionCookieName.IsMatch(c.Name)) _web.CookieManager.DeleteCookie(c);
            throw new AuthException("Jeton invalide ou expiré.", true);
        }
        await LoadUserAsync();
    }

    public async Task LogoutAsync()
    {
        try
        {
            if (OnOrigin())
                await EvalAsync("const c=await (await fetch('/api/auth/csrf')).json();await fetch('/api/auth/signout',{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded'},body:new URLSearchParams({csrfToken:c.csrfToken,callbackUrl:location.origin+'/'})});return 1;", 10000);
        }
        catch { }
        _web?.CookieManager.DeleteAllCookies();
        _token = null;
        UserLabel = null;
        DeviceId = null;
    }

    // ------------------------------------------------------------ diagnostic
    public async Task<string> ProbeAsync()
    {
        var sb = new System.Text.StringBuilder();
        await GoAsync(Origin + "/api/auth/session");
        var pg = await AnalyzeAsync();
        sb.AppendLine("origine: " + _web.Source + " | challenge=" + B(pg, "challenge"));
        var prov = await EvalAsync("const r=await fetch('/api/auth/providers');return {status:r.status,body:(await r.text()).slice(0,400)};");
        sb.AppendLine("providers: " + prov?.ToJsonString());
        await EnsureDeviceIdAsync();
        var tok = await EvalAsync(TokenFetchJs(DeviceId) + "return {status:r.status,body:(await r.text()).slice(0,200)};");
        sb.AppendLine("api-token (sans session): " + tok?.ToJsonString());
        var start = await EvalAsync(@"
const c=await (await fetch('/api/auth/csrf')).json();
const r=await fetch('/api/auth/signin/whmcs',{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded','X-Auth-Return-Redirect':'1'},body:new URLSearchParams({csrfToken:c.csrfToken,callbackUrl:location.origin+'/'})});
const t=await r.text();let u=null;try{u=JSON.parse(t).url}catch(e){}
return {status:r.status,url:u};");
        var url = S(start, "url");
        sb.AppendLine("signin: status=" + start?["status"] + " host=" + (url != null ? new Uri(url).Host + new Uri(url).AbsolutePath : "(aucune URL)"));
        if (url != null)
        {
            await GoAsync(url, 40000);
            for (int i = 0; i < 4; i++) { if (await NextNavAsync(2500) == null) break; }
            pg = await AnalyzeAsync();
            var u = new Uri(_web.Source);
            sb.AppendLine("page de connexion: " + u.Host + u.AbsolutePath + " | " + pg?.ToJsonString());
        }
        _web.CookieManager.DeleteAllCookies();
        return sb.ToString();
    }

    public void Dispose()
    {
        _disposing = true;
        try { _ctl?.Close(); } catch { }
        try { _win?.Close(); } catch { }
    }
}

using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AFWork.Api;
using AFWork.Core;
using AFWork.UI;
using Microsoft.Win32;

namespace AFWork;

public partial class MainWindow : Window, IAgentUi
{
    readonly AppConfig _cfg = AppConfig.Load();
    readonly SessionStore _store = new();
    readonly AccountStore _accounts = AccountStore.Load();
    readonly AFWork.Mcp.McpManager _mcp = new();
    AFWork.Mcp.PluginManager _plugins;
    string _previousAccount;
    readonly bool _demo;
    FsAuth _auth;
    FsApi _api;
    Agent _agent;
    List<(long Id, string Name, string Provider)> _agents = new();
    Session _current;
    CancellationTokenSource _run;
    PermMode _perm;
    string _mode;
    bool _loaded;

    ContentControl _stream;
    UIElement _thinking;

    public MainWindow(bool demo = false)
    {
        _demo = demo;
        InitializeComponent();
        AppPaths.Ensure();
        _mode = _cfg.Mode == "work" ? "work" : "code";
        // Projet n'est jamais restauré ; Bypass seulement si l'utilisateur l'a choisi dans les paramètres
        _perm = Enum.TryParse<PermMode>(_cfg.Perm, out var p) && p != PermMode.Project && (p != PermMode.Bypass || _cfg.RememberBypass) ? p : PermMode.Ask;
        ThemeManager.Apply();
        SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(this);
        _plugins = new AFWork.Mcp.PluginManager(_cfg);
        _plugins.Load();
        _mcp.PluginServers = () => _plugins.Servers;
        _mcp.Load();
        Policy.TrustedMcp = _cfg.TrustedMcpTools;
        _mcp.Changed += () => Dispatcher.BeginInvoke(RenderExt);
        _plugins.Changed += () => Dispatcher.BeginInvoke(RenderExt);
        Wire();
        WireChrome();
        WireFeatures();
        Loaded += async (s, e) => { if (!_demo) await StartAsync(); };
        Closing += (s, e) => { _run?.Cancel(); _cfg.Save(); };
        Closed += (s, e) => { _auth?.Dispose(); _mcp.Dispose(); };
    }

    static Brush R(string key) => (Brush)Application.Current.Resources[key];
    static Style S(string key) => (Style)Application.Current.Resources[key];

    // ================================================================ démarrage / connexion
    async Task StartAsync()
    {
        try
        {
            SplashText.Text = "Préparation du navigateur de connexion…";
            await ConnectAccountAsync(_accounts.Current);
        }
        catch (Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            SplashText.Text = "Le composant Microsoft Edge WebView2 est introuvable. Installe-le depuis le site de Microsoft, puis relance AF-WORK.";
        }
        catch (Exception ex)
        {
            SplashText.Text = "Démarrage impossible : " + ex.Message;
        }
    }

    /// <summary>Ouvre le profil de connexion d'un compte et restaure sa session si elle existe.</summary>
    async Task ConnectAccountAsync(Account acc)
    {
        _auth?.Dispose();
        _auth = new FsAuth { Status = t => Dispatcher.Invoke(() => { SplashText.Text = t; LoginStatus.Text = t; LoginStatus.Foreground = R("Muted"); }) };
        await _auth.InitAsync(this, null, acc.Id);
        _api = new FsApi(_auth);
        _agent = new Agent(_api);
        _accounts.CurrentId = acc.Id;
        acc.LastUsed = DateTime.Now;
        _accounts.Save();
        _agents = new();
        SplashText.Text = "Connexion à France Student…";
        bool ok;
        try { ok = await _auth.RestoreAsync(); }
        catch (Exception ex) { ShowLogin(); LoginError(ex.Message); return; }
        if (ok) await EnterAppAsync(); else ShowLogin();
    }

    /// <summary>Change de compte sans redémarrer l'application.</summary>
    async Task SwitchAccountAsync(Account acc)
    {
        if (Busy || acc == null || acc.Id == _accounts.CurrentId && AppRoot.Visibility == Visibility.Visible) return;
        _previousAccount = _accounts.CurrentId;
        _current = null;
        AppRoot.Visibility = LoginRoot.Visibility = Visibility.Collapsed;
        Splash.Visibility = Visibility.Visible;
        SplashText.Text = "Changement de compte : " + _accounts.Display(acc) + "…";
        try { await ConnectAccountAsync(acc); }
        catch (Exception ex) { ShowLogin(); LoginError(ex.Message); }
    }

    async Task AddAccountAsync()
    {
        if (Busy) return;
        var acc = _accounts.Add();
        await SwitchAccountAsync(acc);
    }

    void ShowLogin()
    {
        Splash.Visibility = Visibility.Collapsed;
        AppRoot.Visibility = Visibility.Collapsed;
        LoginRoot.Visibility = Visibility.Visible;
        EmailBox.Text = _accounts.Current?.Email ?? (_accounts.All.Count == 1 ? _cfg.Email : null) ?? "";
        BackAccountBtn.Visibility = _accounts.All.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        LoginStatus.Text = "";
        SetLoginBusy(false);
        Dispatcher.BeginInvoke(() => (string.IsNullOrEmpty(EmailBox.Text) ? (Control)EmailBox : PassBox).Focus());
    }

    void LoginError(string msg)
    {
        LoginStatus.Text = msg;
        LoginStatus.Foreground = R("Err");
    }

    void SetLoginBusy(bool busy)
    {
        LoginBtn.IsEnabled = TokenBtn.IsEnabled = EmailBox.IsEnabled = PassBox.IsEnabled = TokenBox.IsEnabled = !busy;
        ShowTokenBtn.IsEnabled = ShowCredBtn.IsEnabled = !busy;
        LoginBtn.Content = busy ? "Connexion…" : "Se connecter";
        TokenBtn.Content = busy ? "Vérification…" : "Valider le jeton";
    }

    async Task DoLoginAsync(bool withToken)
    {
        if (!LoginBtn.IsEnabled) return;
        SetLoginBusy(true);
        LoginStatus.Foreground = R("Muted");
        try
        {
            if (withToken)
            {
                await _auth.LoginWithTokenAsync(TokenBox.Text);
                TokenBox.Clear();
            }
            else
            {
                var email = EmailBox.Text.Trim();
                if (email.Length == 0 || PassBox.Password.Length == 0) { LoginError("Renseigne ton e-mail et ton mot de passe."); return; }
                var pass = PassBox.Password;
                PassBox.Clear();
                await _auth.LoginWithCredentialsAsync(email, pass, CancellationToken.None);
                _cfg.Email = email;
                if (_accounts.Current is { } ac) ac.Email = email;
                _cfg.Save();
            }
            await EnterAppAsync();
        }
        catch (Exception ex) { LoginError(ex.Message); }
        finally { SetLoginBusy(false); }
    }

    async Task EnterAppAsync()
    {
        Splash.Visibility = Visibility.Collapsed;
        LoginRoot.Visibility = Visibility.Collapsed;
        AppRoot.Visibility = Visibility.Visible;
        _store.Load();
        if (_accounts.Current is { } cur && _auth.UserLabel != null)
        {
            // le même compte connecté deux fois : on fusionne
            var dup = _accounts.All.FirstOrDefault(a => a != cur && a.Email != null && a.Email.Equals(_auth.UserLabel, StringComparison.OrdinalIgnoreCase));
            cur.Email = _auth.UserLabel;
            if (dup != null && MessageBox.Show(this, $"Le compte {_auth.UserLabel} est déjà enregistré. Garder un seul exemplaire ?", "AF-WORK", MessageBoxButton.YesNo) == MessageBoxResult.Yes) _accounts.Remove(dup);
            _accounts.Save();
        }
        RenderAccount();
        RenderExt();
        if (!_loaded)
        {
            _loaded = true;
            (_mode == "work" ? ModeWork : ModeCode).IsChecked = true;
        }
        SwitchMode(_mode, true);
        RenderFolder();
        RenderPerm();
        Input.Focus();
        await LoadAgentsAsync();
        _ = RefreshUsageAsync();
        _ = LoadProjectsAsync();
        _ = CheckUpdatesAsync();
    }

    async Task LoadAgentsAsync()
    {
        try
        {
            var j = await _api.GetJsonAsync("/chats/agents");
            var arr = j as JsonArray ?? j?["agents"] as JsonArray ?? j?["data"] as JsonArray ?? new JsonArray();
            var list = new List<(long Id, string Name, string Provider, bool Default)>();
            foreach (var a in arr)
            {
                long id = a?["id"] is JsonValue iv && iv.TryGetValue(out long l) ? l : 0;
                bool active = a?["isActive"] is not JsonValue av || !av.TryGetValue(out bool b) || b;
                if (id == 0 || !active) continue;
                list.Add((id,
                    a?["name"]?.ToString() ?? a?["model"]?.ToString() ?? "?",
                    (a?["modelProvider"]?.ToString() ?? "").ToLowerInvariant(),
                    a?["isDefault"] is JsonValue dv && dv.TryGetValue(out bool d) && d));
            }
            _agents = list.Select(a => (a.Id, a.Name, a.Provider)).ToList();
            if (_cfg.AgentId == null || !_agents.Any(a => a.Id == _cfg.AgentId))
            {
                var pick = list.FirstOrDefault(a => a.Default && !IsGemini(a.Provider, a.Name));
                if (pick.Id == 0) pick = list.FirstOrDefault(a => !IsGemini(a.Provider, a.Name));
                _cfg.AgentId = pick.Id != 0 ? pick.Id : list.FirstOrDefault().Id;
                _cfg.Save();
            }
            RenderAgent();
        }
        catch (ApiException e) when (e.Status == 401) { ForceLogin(e.Message); }
        catch (AuthException e) when (e.NeedsLogin) { ForceLogin(e.Message); }
        catch (Exception e) { AgentText.Text = "Modèles indisponibles"; AgentBtn.ToolTip = e.Message; }
    }

    static bool IsGemini(string provider, string name) =>
        provider.Contains("google") || provider.Contains("gemini") || name.Contains("Gemini", StringComparison.OrdinalIgnoreCase);

    void ForceLogin(string message)
    {
        _run?.Cancel();
        ShowLogin();
        LoginError(message);
    }

    // ================================================================ câblage
    void Wire()
    {
        LoginBtn.Click += async (s, e) => await DoLoginAsync(false);
        TokenBtn.Click += async (s, e) => await DoLoginAsync(true);
        PassBox.KeyDown += async (s, e) => { if (e.Key == Key.Enter) await DoLoginAsync(false); };
        EmailBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) PassBox.Focus(); };
        ShowTokenBtn.Click += (s, e) => { CredPanel.Visibility = Visibility.Collapsed; TokenPanel.Visibility = Visibility.Visible; LoginStatus.Text = ""; TokenBox.Focus(); };
        ShowCredBtn.Click += (s, e) => { TokenPanel.Visibility = Visibility.Collapsed; CredPanel.Visibility = Visibility.Visible; LoginStatus.Text = ""; };

        ModeWork.Checked += (s, e) => { if (_loaded) SwitchMode("work"); };
        ModeCode.Checked += (s, e) => { if (_loaded) SwitchMode("code"); };
        NewBtn.Click += (s, e) => { if (Busy) return; _current = null; RenderSessions(); ShowWelcome(); Input.Focus(); };
        SessionList.SelectionChanged += (s, e) =>
               {
                   if (SessionList.SelectedItem is ListBoxItem { Tag: string remote } && remote.StartsWith("remote:")) { _ = OpenRemoteChatAsync(remote[7..]); return; }
                   if (SessionList.SelectedItem is ListBoxItem { Tag: Session sess } && sess != _current)
                   {
                       if (Busy) { RenderSessions(); return; }
                       OpenSession(sess);
                   }
               };
        SettingsBtn.Click += (s, e) => OpenSettings();
        ExtBtn.Click += (s, e) => OpenExtensions();
        AccountBtn.Click += (s, e) => AccountMenu();
        BackAccountBtn.Click += (s, e) => AccountMenu(BackAccountBtn);
        PreviewKeyDown += OnShortcut;
        LogoutBtn.Click += async (s, e) =>
        {
            if (Busy) return;
            if (MessageBox.Show(this, "Se déconnecter de France Student ?", "AF-WORK", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            await _auth.LogoutAsync();
            _current = null;
            ShowLogin();
        };
        FolderBtn.Click += (s, e) => PickFolder();
        AgentBtn.Click += (s, e) => AgentMenu();
        PermBtn.Click += (s, e) => PermMenu();
        SendBtn.Click += async (s, e) => await SendOrStopAsync();
        Input.TextChanged += (s, e) => Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Input.PreviewKeyDown += async (s, e) =>
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                e.Handled = true;
                if (!Busy) await SendOrStopAsync();
            }
        };
    }

    bool Busy => _run != null;

    void SwitchMode(string mode, bool force = false)
    {
        if (!force && _mode == mode) return;
        if (Busy) { (_mode == "work" ? ModeWork : ModeCode).IsChecked = true; return; }
        _mode = mode;
        _cfg.Mode = mode;
        _cfg.Save();
        if (_current != null && _current.Mode != mode) _current = null;
        Placeholder.Text = mode == "code" ? "Décris la modification, le bug ou la fonctionnalité…" : "Décris la tâche à réaliser dans ton dossier…";
        RenderSessions();
        if (_current == null) ShowWelcome();
    }

    // ================================================================ rendu
    void RenderFolder()
    {
        var ws = _current?.Workspace ?? _cfg.LastWorkspace;
        FolderText.Text = string.IsNullOrEmpty(ws) ? "Choisir un dossier" : System.IO.Path.GetFileName(ws);
        FolderBtn.ToolTip = string.IsNullOrEmpty(ws) ? "Dossier de travail" : ws;
    }

    void RenderAgent()
    {
        var id = _current?.AgentId ?? _cfg.AgentId;
        var a = _agents.FirstOrDefault(x => x.Id == id);
        AgentText.Text = a.Id != 0 ? a.Name : (_agents.Count == 0 ? "Modèle" : "Choisir un modèle");
    }

    /// <summary>Change le mode d'autorisation, avec confirmation pour Projet et Bypass.</summary>
    bool SetPerm(PermMode mode, bool confirmed = false)
    {
        if (mode == _perm) return true;
        if (!confirmed && mode == PermMode.Bypass && !SettingsWindow.ConfirmBypass(this, _cfg.BypassOutside)) return false;
        if (!confirmed && mode == PermMode.Project &&
     MessageBox.Show(this, "En mode Projet, l'IA modifie les fichiers et lance des commandes dans le dossier sans te demander (sauf commandes dangereuses ou hors du dossier).\n\nActiver ce mode jusqu'à la fermeture de l'application ?",
  "AF-WORK", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
        _perm = mode;
        _cfg.Perm = mode.ToString();
        _cfg.Save();
        RenderPerm();
        return true;
    }

    void OpenSettings(string page = "general")
    {
        if (AppRoot.Visibility != Visibility.Visible) return;
        var w = new SettingsWindow(this, _cfg, _perm, _agents, _auth?.UserLabel, () =>
        {
     if (Busy) return;
     _store.DeleteAll();
     _current = null;
     RenderSessions();
            ShowWelcome();
        }, _api, _current?.ChatId, OpenExtensions, page);
        w.ShowDialog();
        if (w.LogoutRequested) { _ = LogoutAsync(); return; }
        if (w.SelectedPerm != _perm) SetPerm(w.SelectedPerm, confirmed: true);
        RenderPerm();
 RenderWeb();
 if (_current == null || _current.Entries.Count == 0) RenderAgent();
 RenderSessions();
 _ = RefreshUsageAsync();
    }

    /// <summary>Notification de test (Paramètres > Notifications).</summary>
    internal void TestNotification()
    {
        if (_tray == null) { Toast("Notifications Windows indisponibles"); return; }
        try { _tray.ShowBalloonTip(4000, "AF-WORK", "Les notifications fonctionnent.", System.Windows.Forms.ToolTipIcon.None); }
        catch { Toast("Notification impossible"); }
    }

    async Task LogoutAsync()
    {
        if (Busy) return;
        await _auth.LogoutAsync();
        _mcp.StopAll();
        _current = null;
        ShowLogin();
    }

    Agent.Options Options() => new(_cfg.MaxSteps, _cfg.CommandTimeout, _cfg.WebSearch, _cfg.CustomInstructions, _cfg.BypassOutside, _cfg.AllowedCommands, _mcp, _plugins);

    /// <summary>Nombre d'éléments affichés d'emblée ; les plus anciens se chargent à la demande.</summary>
    const int PageSize = 60;
    int _shownFrom;

    void OpenSession(Session s)
    {
        _current = s;
        if (s.Workspace != null) _cfg.LastWorkspace = s.Workspace;
        Transcript.Children.Clear();
        TitleText.Text = s.Title;
        TitleActions.Visibility = Visibility.Visible;
        RenderChanges();
        _shownFrom = Math.Max(0, s.Entries.Count - PageSize);
        if (_shownFrom > 0) Transcript.Children.Add(LoadMoreButton());
        foreach (var en in s.Entries.Skip(_shownFrom)) Transcript.Children.Add(Build(en));
        RenderFolder();
        RenderAgent();
        _ = RefreshContextAsync();
        if (_panelOpen) ShowPanelTab(_panelTab);
        Dispatcher.BeginInvoke(() => Scroller.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Background);
    }

    UIElement LoadMoreButton()
    {
        var b = new Button
        {
            Content = $"Afficher les {_shownFrom} élément(s) précédent(s)",
            Style = S("ChipBtn"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 10),
        };
        b.Click += (x, e) =>
               {
                   if (_current == null) return;
                   var from = Math.Max(0, _shownFrom - PageSize);
                   var items = _current.Entries.Skip(from).Take(_shownFrom - from).Select(Build).ToList();
                   double before = Scroller.ExtentHeight;
                   Transcript.Children.Remove(b);
                   for (int i = 0; i < items.Count; i++) Transcript.Children.Insert(i, items[i]);
                   _shownFrom = from;
                   if (_shownFrom > 0) Transcript.Children.Insert(0, LoadMoreButton());
                   Dispatcher.BeginInvoke(() => Scroller.ScrollToVerticalOffset(Scroller.ExtentHeight - before), System.Windows.Threading.DispatcherPriority.Background);
               };
        return b;
    }

    UIElement Build(Entry en) => en.Kind switch
    {
        "user" => Cards.User(en.Text, en.Attachments),
        "ai" => Cards.Ai(en.Text),
        "error" => Cards.Error(en.Text),
        "notice" => Cards.Notice(en.Text),
        "warn" => Cards.Warning(en.Text),
        "tool" => new ToolCard(en, null).Root,
        _ => new TextBlock { Text = en.Text },
    };

    void Add(UIElement el)
    {
        if (_thinking != null && Transcript.Children.Contains(_thinking))
            Transcript.Children.Insert(Transcript.Children.IndexOf(_thinking), el);
        else
            Transcript.Children.Add(el);
        if (el is FrameworkElement fe && !ReferenceEquals(fe, _stream)) FadeIn(fe);
        ScrollEnd();
    }

    void ScrollEnd()
    {
        if (Busy || Scroller.VerticalOffset >= Scroller.ScrollableHeight - 140)
            Dispatcher.BeginInvoke(() => Scroller.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Background);
    }

    void ShowThinking(bool on)
    {
        if (on && _thinking == null && Busy) { _thinking = Cards.Thinking(); Transcript.Children.Add(_thinking); ScrollEnd(); }
        else if (!on && _thinking != null) { Transcript.Children.Remove(_thinking); _thinking = null; }
    }

    // ================================================================ menus
    void PickFolder()
    {
        if (Busy) return;
        var dlg = new OpenFolderDialog { Title = "Choisis le dossier de travail" };
        var cur = _current?.Workspace ?? _cfg.LastWorkspace;
        if (!string.IsNullOrEmpty(cur) && System.IO.Directory.Exists(cur)) dlg.InitialDirectory = cur;
        if (dlg.ShowDialog(this) != true) return;
        try { ToolRunner.NormalizeRoot(dlg.FolderName); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "AF-WORK"); return; }
        _cfg.LastWorkspace = dlg.FolderName;
        _cfg.Save();
        if (_current != null && _current.Workspace != dlg.FolderName)
        {
            _current = null;
            RenderSessions();
            ShowWelcome();
        }
        RenderFolder();
    }

    void AgentMenu()
    {
        if (Busy) return;
        if (_agents.Count == 0) { _ = LoadAgentsAsync(); return; }
        var menu = new ContextMenu { PlacementTarget = AgentBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, MaxHeight = 520 };
        var cur = _current?.AgentId ?? _cfg.AgentId;
        foreach (var grp in _agents.GroupBy(a => IsGemini(a.Provider, a.Name)).OrderBy(g => g.Key))
        {
            if (grp.Key) menu.Items.Add(new Separator());
            foreach (var a in grp)
            {
                var mi = new MenuItem { Header = a.Name + (grp.Key ? "  (sans outils)" : ""), IsCheckable = true, IsChecked = a.Id == cur };
                var id = a.Id;
                mi.Click += (s, e) =>
         {
             _cfg.AgentId = id; _cfg.Save();
             if (_current != null) { _current.AgentId = id; _store.Save(_current); }
             RenderAgent();
         };
                menu.Items.Add(mi);
            }
        }
        menu.IsOpen = true;
    }

    void PermMenu()
    {
        var menu = new ContextMenu { PlacementTarget = PermBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var m in Enum.GetValues<PermMode>())
        {
            var header = new StackPanel();
            var name = new TextBlock { Text = Policy.Label(m), FontWeight = FontWeights.SemiBold };
            header.Children.Add(name);
            header.Children.Add(new TextBlock { Text = Policy.Description(m), Foreground = R("Muted"), FontSize = 12, MaxWidth = 340, TextWrapping = TextWrapping.Wrap });
            if (m == PermMode.Bypass) { menu.Items.Add(new Separator()); name.Foreground = R("Err"); name.Text = "⚠  Bypass"; }
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = m == _perm };
            var mode = m;
            mi.Click += (s, e) => SetPerm(mode);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    void Rename()
    {
        if (_current == null) return;
        var box = new TextBox { Text = _current.Title, Style = S("Field"), Margin = new Thickness(0, 0, 0, 12) };
        var ok = new Button { Content = "Renommer", Style = S("PrimaryBtn"), IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(box);
        sp.Children.Add(ok);
        var w = new Window
        {
            Title = "Renommer la session",
            Content = sp,
            Owner = this,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = R("Panel"),
        };
        ok.Click += (s, e) => w.DialogResult = true;
        w.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() == true && box.Text.Trim().Length > 0)
        {
            _current.Title = box.Text.Trim();
            _current.TitleLocked = true;
            _store.Save(_current);
            TitleText.Text = _current.Title;
            RenderSessions();
        }
    }

    void DeleteCurrent()
    {
        if (_current == null || Busy) return;
        if (MessageBox.Show(this, "Supprimer cette session de AF-WORK ?\n(Tes fichiers ne sont pas touchés.)", "AF-WORK", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Checkpoints.DeleteForSession(_current.Id);
        _store.Delete(_current);
        _current = null;
        RenderSessions();
        ShowWelcome();
    }

    // ================================================================ envoi
    async Task SendOrStopAsync()
    {
        if (Busy) { _run.Cancel(); return; }
        var text = Input.Text.Trim();
        if (text.Length > 0 && _waitQuota != null) { _waitQuota.Cancel(); _waitQuota = null; HideBanner(); }
        SlashPopup.Visibility = MentionPopup.Visibility = Visibility.Collapsed;
        if (text.Length == 0 && _attachments.Count == 0) return;
        if (text.Length == 0) text = "Voici des fichiers joints.";
        var prompt = _plugins.ExpandSlash(text, out var slash);

        var ws = _current?.Workspace ?? _cfg.LastWorkspace;
        if (string.IsNullOrEmpty(ws) || !System.IO.Directory.Exists(ws))
        {
            PickFolder();
            ws = _cfg.LastWorkspace;
            if (string.IsNullOrEmpty(ws) || !System.IO.Directory.Exists(ws)) return;
        }
        var agentId = _current?.AgentId ?? _cfg.AgentId;
        if (agentId == null) { MessageBox.Show(this, "Choisis d'abord un modèle.", "AF-WORK"); return; }

        if (_current == null)
        {
            _current = new Session
            {
                Mode = _mode,
                Workspace = ws,
                AgentId = agentId,
                AccountId = _accounts.CurrentId,
                ProjectId = _cfg.ProjectId,
                Title = text.Length > 50 ? text[..48] + "…" : text,
            };
            Transcript.Children.Clear();
            TitleText.Text = _current.Title;
            TitleActions.Visibility = Visibility.Visible;
        }
        var s = _current;
        prompt = ExpandMentions(prompt, s.Workspace);
        if (_pendingNote != null) { prompt = _pendingNote + prompt; _pendingNote = null; }

        _run = new CancellationTokenSource();
        SetBusy(true);
        var attachNames = _attachments.Select(System.IO.Path.GetFileName).ToList();
        var userEntry = new Entry { Kind = "user", Text = text, Attachments = attachNames.Count > 0 ? attachNames : null };
        Input.Clear();
        s.Entries.Add(userEntry);
        _store.Save(s);
        RenderSessions();
        Add(Cards.User(text, attachNames));
        try
        {
            ShowThinking(true);
            List<string> fileIds = null;
            if (_attachments.Count > 0)
            {
                try { fileIds = (await UploadAttachmentsAsync()).Ids; }
                catch (Exception ex) { Error("Envoi des pièces jointes impossible : " + ex.Message); return; }
            }
            if (slash != null) Notice($"Commande /{slash.Name} du plugin {slash.Plugin}.");
            var opt = FullOptions() with { Files = fileIds, ProjectId = s.ProjectId };
            _webOnce = false;
            RenderWeb();
            await _agent.RunAsync(s, prompt, _perm, this, _run.Token, opt);
            if (!IsActive)
            {
                if (_cfg.NotifyOnDone) { FlashTaskbar(); System.Media.SystemSounds.Asterisk.Play(); }
                Notify("Tâche terminée", s.Title);
            }
        }
        catch (AuthException e) when (e.NeedsLogin) { Error(e.Message); ForceLogin(e.Message); }
        catch (ApiException e) when (e.Status == 401) { Error(e.Message); ForceLogin(e.Message); }
        catch (OperationCanceledException) { Notice("Tâche interrompue."); }
        catch (Exception e) { Error(e.Message); }
        finally
        {
            bool quota = _cfg.AutoResume && s.Entries.LastOrDefault() is { Kind: "error" } lastErr && IsQuotaError(lastErr.Text);
            EndText(null);
            ShowThinking(false);
            _run.Dispose();
            _run = null;
            SetBusy(false);
            _store.Save(s);
            RenderSessions();
            _ = RefreshUsageAsync();
            _ = RefreshContextAsync();
            if (_panelOpen && _panelTab == "restore") RenderRestore();
            Input.Focus();
            if (quota) _ = WaitForQuotaAsync(s);
        }
    }

    // ================================================================ IAgentUi (appelée sur le thread de l'interface)
    // Rendu en direct : le texte reçu est remis en forme (Markdown) au plus toutes les 120 ms.
    readonly StringBuilder _streamText = new();
    System.Windows.Threading.DispatcherTimer _streamTimer;
    bool _streamDirty;

    public void Delta(string text)
    {
        if (_stream == null)
        {
            ShowThinking(false);
            _stream = new ContentControl();
            _streamText.Clear();
            Add(_stream);
            _streamTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(120), System.Windows.Threading.DispatcherPriority.Background, (s, e) => RenderStream(), Dispatcher);
            _streamTimer.Start();
        }
        _streamText.Append(text);
        _streamDirty = true;
    }

    void RenderStream()
    {
        if (_stream == null || !_streamDirty) return;
        _streamDirty = false;
        var md = _streamText.ToString();
        // bloc de code encore ouvert : on le ferme le temps de l'affichage
        if (System.Text.RegularExpressions.Regex.Matches(md, @"(?m)^\s*```").Count % 2 == 1) md += "\n```";
        _stream.Content = Cards.Ai(md + " ▍");
        ScrollEnd();
    }

    public void EndText(string finalText)
    {
        _streamTimer?.Stop();
        if (_stream == null) return;
        var full = finalText ?? _streamText.ToString();
        if (string.IsNullOrEmpty(full)) full = _streamText.ToString();
        int idx = Transcript.Children.IndexOf(_stream);
        Transcript.Children.Remove(_stream);
        _stream = null;
        _streamText.Clear();
        if (string.IsNullOrWhiteSpace(full)) return;
        var el = Cards.Ai(full);
        if (idx >= 0 && idx <= Transcript.Children.Count) Transcript.Children.Insert(idx, el); else Add(el);
        _current?.Entries.Add(new Entry { Kind = "ai", Text = full });
        if (_perm == PermMode.Plan && _current != null) Add(PlanActions());
        ShowThinking(true);
    }

    /// <summary>Après une réponse en mode Plan : bouton pour exécuter le plan validé.</summary>
    UIElement PlanActions()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 8) };
        var run = new Button { Style = S("PrimaryBtn"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        run.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "\uE768", Style = (Style)FindResource("Icon"), FontSize = 12, Foreground = Brushes.White, Margin = new Thickness(0, 0, 8, 0) }, new TextBlock { Text = "Exécuter ce plan" } } };
        run.ToolTip = "Passe en mode Demander et demande à l'IA d'appliquer le plan";
        run.Click += async (s, e) =>
        {
            if (Busy) return;
            sp.Visibility = Visibility.Collapsed;
            SetPerm(PermMode.Ask);
            Input.Text = "Le plan est validé. Applique-le maintenant, étape par étape, puis vérifie le résultat.";
            await SendOrStopAsync();
        };
        var edit = new Button { Content = "Modifier le plan…", Style = S("ChipBtn") };
        edit.Click += (s, e) => { Input.Text = "Modifie le plan : "; Input.CaretIndex = Input.Text.Length; Input.Focus(); };
        sp.Children.Add(run);
        sp.Children.Add(edit);
        return sp;
    }

    public void Notice(string text)
    {
        Add(Cards.Notice(text));
        _current?.Entries.Add(new Entry { Kind = "notice", Text = text });
    }

    public void SetTitle(string title)
    {
        if (_current == null) return;
        _current.Title = title;
        TitleText.Text = title;
        RenderSessions();
    }

    public object ToolStart(PreparedCall call)
    {
        EndText(null);
        var en = new Entry { Kind = "tool", Tool = call.Name, Label = call.Label, Status = "running", Diff = call.Diff };
        _current?.Entries.Add(en);
        var card = new ToolCard(en, call);
        Add(card.Root);
        return card;
    }

    public async Task<bool> Approve(object card, PreparedCall call, string reason)
    {
        var c = (ToolCard)card;
        ShowThinking(false);
        if (_cfg.SoundOnApproval) System.Media.SystemSounds.Asterisk.Play();
        if (!IsActive) FlashTaskbar();
        ScrollEnd();
        bool ok = await c.AskAsync(reason, _run?.Token ?? CancellationToken.None);
        c.SetStatus(ok ? "running" : "denied");
        ShowThinking(true);
        return ok;
    }

    public void ToolEnd(object card, string status, string output)
    {
        var c = (ToolCard)card;
        c.SetStatus(status);
        c.SetOutput(output);
        if (c.Entry.Tool is "edit_file" or "write_file") RenderChanges();
        if (_current != null) _store.Save(_current);
    }

    public void Error(string message)
    {
        EndText(null);
        ShowThinking(false);
        Add(Cards.Error(message));
        _current?.Entries.Add(new Entry { Kind = "error", Text = message });
    }



    void OnShortcut(object sender, KeyEventArgs e)
    {
        if (AppRoot.Visibility != Visibility.Visible) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.OemComma) { e.Handled = true; if (!Busy) OpenSettings(); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.A) { e.Handled = true; if (!Busy) AccountMenu(); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.E) { e.Handled = true; if (!Busy) OpenExtensions(); }
        else if (ctrl && e.Key == Key.B) { e.Handled = true; ToggleSidebar(); }
        else if (ctrl && e.Key == Key.J) { e.Handled = true; if (_current != null) TogglePanel(!_panelOpen); }
        else if (ctrl && e.Key == Key.K) { e.Handled = true; if (!_sidebarOpen) ToggleSidebar(); SearchBox.Focus(); }
        else if (ctrl && e.Key == Key.N) { e.Handled = true; if (!Busy) { _current = null; RenderSessions(); ShowWelcome(); Input.Focus(); } }
        else if (e.Key == Key.Escape && Busy) { e.Handled = true; _run.Cancel(); }
    }

    void FlashTaskbar()
    {
        try
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var fi = new FLASHWINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FLASHWINFO>(), hwnd = h, dwFlags = 3 | 12, uCount = 3 };
            FlashWindowEx(ref fi);
        }
        catch { }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
}

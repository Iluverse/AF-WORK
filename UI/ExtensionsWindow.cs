using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFWork.Core;
using AFWork.Mcp;
using Microsoft.Win32;

namespace AFWork.UI;

/// <summary>Fenêtre « Extensions » : serveurs MCP locaux, connecteurs MCP du compte France Student, plugins.</summary>
public sealed class ExtensionsWindow : Window
{
    static Brush R(string key) => (Brush)Application.Current.Resources[key];
    static Style S(string key) => (Style)Application.Current.Resources[key];

    readonly McpManager _mcp;
    readonly PluginManager _plugins;
    readonly Api.FsApi _api;
    readonly AppConfig _cfg;
    readonly string _workspace;
    readonly StackPanel _local = new(), _remote = new(), _pluginList = new();
    readonly TabControl _tabs = new();

    public ExtensionsWindow(Window owner, McpManager mcp, PluginManager plugins, Api.FsApi api, AppConfig cfg, string workspace, int tab = 0)
    {
        _mcp = mcp; _plugins = plugins; _api = api; _cfg = cfg; _workspace = workspace;
        Owner = owner;
        Title = "Extensions — AF-WORK";
        Width = 760; Height = 700; MinWidth = 560; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = R("Bg"); Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI"); FontSize = 14; UseLayoutRounding = true;
        SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(this);

        _tabs.Background = R("Bg");
        _tabs.BorderThickness = new Thickness(0);
        _tabs.Items.Add(Tab("Serveurs MCP locaux", LocalPage()));
        _tabs.Items.Add(Tab("Connecteurs du compte", RemotePage()));
        _tabs.Items.Add(Tab("Plugins", PluginPage()));
        _tabs.SelectedIndex = tab;
        _tabs.SelectionChanged += async (s, e) => { if (e.Source == _tabs && _tabs.SelectedIndex == 1) await LoadRemoteAsync(); };
        Content = new Border { Padding = new Thickness(18, 12, 18, 12), Child = _tabs };

        _mcp.Changed += OnChanged;
        Closed += (s, e) => _mcp.Changed -= OnChanged;
        RenderLocal();
        RenderPlugins();
        if (tab == 1) Loaded += async (s, e) => await LoadRemoteAsync();
    }

    void OnChanged() => Dispatcher.BeginInvoke(RenderLocal);

    static TabItem Tab(string header, UIElement content) => new()
    {
        Header = new TextBlock { Text = header, Margin = new Thickness(6, 3, 6, 3) },
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(4, 12, 8, 8) },
    };

    // ================================================================ MCP locaux
    UIElement LocalPage()
    {
        var sp = new StackPanel();
        sp.Children.Add(Hint("Serveurs MCP lancés sur ton PC (stdio) ou joints en HTTP. L'IA les utilise en mode Code via les commandes « mcp list », « mcp tools » et « mcp call » ; chaque appel suit le mode d'autorisation. Les serveurs démarrent seulement quand l'IA en a besoin (ou avec « Tester »)."));
        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        var add = Btn("+ Ajouter un serveur", primary: true);
        add.Click += (s, e) => Edit(null);
        var import = Btn("Importer depuis Claude Desktop");
        import.Click += (s, e) =>
        {
            try
            {
                var (added, skipped) = _mcp.ImportClaudeDesktop();
                MessageBox.Show(this, $"{added} serveur(s) importé(s)" + (skipped > 0 ? $", {skipped} déjà présent(s)." : "."), "AF-WORK");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "AF-WORK"); }
        };
        var json = Btn("Modifier mcp.json");
        json.Click += (s, e) =>
        {
            if (!File.Exists(McpManager.ConfigFile)) _mcp.Save();
            try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + McpManager.ConfigFile + "\"") { UseShellExecute = true })?.WaitForExitAsync().ContinueWith(_ => Dispatcher.Invoke(() => { _mcp.Load(); RenderLocal(); })); } catch { }
        };
        var stop = Btn("Arrêter tous les serveurs");
        stop.Click += (s, e) => _mcp.StopAll();
        bar.Children.Add(add); bar.Children.Add(import); bar.Children.Add(json); bar.Children.Add(stop);
        sp.Children.Add(bar);
        sp.Children.Add(_local);
        return sp;
    }

    void RenderLocal()
    {
        _local.Children.Clear();
        var all = _mcp.All.ToList();
        if (all.Count == 0) { _local.Children.Add(Hint("Aucun serveur configuré.")); return; }
        foreach (var s in all)
        {
            var st = _mcp.Status(s.Name);
            var card = Card();
            var stack = new StackPanel();
            var head = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actions, Dock.Right);
            head.Children.Add(actions);
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(Dot(s.Disabled ? "Muted" : st.State switch { "ready" => "Ok", "error" => "Err", "starting" => "Accent", _ => "Line" }));
            title.Children.Add(new TextBlock { Text = s.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var tag = s.Disabled ? "désactivé" : st.State switch { "ready" => $"{st.Tools?.Count ?? 0} outils", "error" => "erreur", "starting" => "démarrage…", _ => "arrêté" };
            title.Children.Add(new TextBlock { Text = "  ·  " + tag + (s.Plugin != null ? "  ·  plugin " + s.Plugin : "") + (s.IsHttp ? "  ·  HTTP" : ""), Foreground = R("Muted"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(title);

            var test = Btn("Tester");
            test.Click += async (x, e) =>
            {
                test.IsEnabled = false; test.Content = "…";
                try { await _mcp.EnsureAsync(s.Name, _workspace, CancellationToken.None); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "AF-WORK — MCP"); }
                finally { RenderLocal(); }
            };
            if (!s.Disabled) actions.Children.Add(test);
            if (s.Plugin == null)
            {
                var tog = Btn(s.Disabled ? "Activer" : "Désactiver");
                tog.Click += (x, e) => { s.Disabled = !s.Disabled; _mcp.Upsert(s); };
                var edit = Btn("Modifier");
                edit.Click += (x, e) => Edit(s);
                var del = Btn("Supprimer");
                del.Foreground = R("Err");
                del.Click += (x, e) =>
                {
                    if (MessageBox.Show(this, $"Supprimer le serveur « {s.Name} » ?", "AF-WORK", MessageBoxButton.YesNo) == MessageBoxResult.Yes) _mcp.Remove(s.Name);
                };
                actions.Children.Add(tog); actions.Children.Add(edit); actions.Children.Add(del);
            }
            stack.Children.Add(head);
            stack.Children.Add(new TextBlock { Text = s.Summary, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(16, 4, 0, 0), ToolTip = s.Summary });
            if (st.State == "error" && st.Error != null)
                stack.Children.Add(new TextBox { Text = st.Error, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Foreground = R("Err"), Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 12, Margin = new Thickness(12, 6, 0, 0), MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            if (st.Tools is { Count: > 0 })
            {
                var exp = new Expander { Header = $"Outils ({st.Tools.Count})", Margin = new Thickness(12, 6, 0, 0), Foreground = R("Text") };
                var tl = new StackPanel { Margin = new Thickness(8, 4, 0, 4) };
                foreach (var t in st.Tools)
                {
                    var key = s.Name + "/" + t.Name;
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                    var trust = new CheckBox { Content = "toujours autoriser", IsChecked = _cfg.TrustedMcpTools.Contains(key), FontSize = 12, Foreground = R("Muted"), VerticalAlignment = VerticalAlignment.Top };
                    trust.Checked += (x, e) => { if (!_cfg.TrustedMcpTools.Contains(key)) _cfg.TrustedMcpTools.Add(key); _cfg.Save(); };
                    trust.Unchecked += (x, e) => { _cfg.TrustedMcpTools.Remove(key); _cfg.Save(); };
                    DockPanel.SetDock(trust, Dock.Right);
                    row.Children.Add(trust);
                    var info = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
                    info.Inlines.Add(new System.Windows.Documents.Run(t.Name) { FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Cascadia Mono, Consolas") });
                    if (t.ReadOnly) info.Inlines.Add(new System.Windows.Documents.Run("  lecture seule") { Foreground = R("Ok") });
                    if (t.Destructive) info.Inlines.Add(new System.Windows.Documents.Run("  destructif") { Foreground = R("Err") });
                    if (!string.IsNullOrWhiteSpace(t.Description)) info.Inlines.Add(new System.Windows.Documents.Run("\n" + Trim(t.Description, 220)) { Foreground = R("Muted") });
                    row.Children.Add(info);
                    tl.Children.Add(row);
                }
                exp.Content = tl;
                stack.Children.Add(exp);
            }
            card.Child = stack;
            _local.Children.Add(card);
        }
    }

    void Edit(McpServerConfig existing)
    {
        var w = new Window
        {
            Title = existing == null ? "Ajouter un serveur MCP" : "Modifier « " + existing.Name + " »",
            Owner = this,
            Width = 560,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = R("Bg"),
            Foreground = R("Text"),
            FontFamily = FontFamily,
            FontSize = 13.5,
        };
        w.SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(w);
        var sp = new StackPanel { Margin = new Thickness(20) };
        var name = Field(existing?.Name ?? "");
        var kind = new ComboBox { Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(8, 5, 8, 5) };
        kind.Items.Add("Local (commande, stdio)");
        kind.Items.Add("Distant (URL, HTTP)");
        kind.SelectedIndex = existing?.IsHttp == true ? 1 : 0;
        var cmd = Field(existing?.Command ?? "");
        var args = Field(existing != null ? JoinArgs(existing.Args) : "");
        var env = Area(existing != null ? string.Join("\n", existing.Env.Select(kv => kv.Key + "=" + kv.Value)) : "");
        var cwd = Field(existing?.Cwd ?? "");
        var url = Field(existing?.Url ?? "");
        var headers = Area(existing != null ? string.Join("\n", existing.Headers.Select(kv => kv.Key + ": " + kv.Value)) : "");
        var localPanel = new StackPanel();
        localPanel.Children.Add(Lbl("Commande (ex. npx, uvx, node, python, chemin d'un .exe)")); localPanel.Children.Add(cmd);
        localPanel.Children.Add(Lbl("Arguments (séparés par des espaces, guillemets pour les espaces)")); localPanel.Children.Add(args);
        localPanel.Children.Add(Lbl("Variables d'environnement (NOM=valeur, une par ligne)")); localPanel.Children.Add(env);
        localPanel.Children.Add(Lbl("Dossier de lancement (facultatif, par défaut le dossier de travail)")); localPanel.Children.Add(cwd);
        var httpPanel = new StackPanel();
        httpPanel.Children.Add(Lbl("URL du serveur (https://…/mcp)")); httpPanel.Children.Add(url);
        httpPanel.Children.Add(Lbl("En-têtes (Nom: valeur, un par ligne — ex. Authorization: Bearer …)")); httpPanel.Children.Add(headers);
        void Sync() { localPanel.Visibility = kind.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed; httpPanel.Visibility = kind.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; }
        kind.SelectionChanged += (s, e) => Sync();
        Sync();
        sp.Children.Add(Lbl("Nom (lettres, chiffres, - _ . :)")); sp.Children.Add(name);
        sp.Children.Add(Lbl("Type")); sp.Children.Add(kind);
        sp.Children.Add(localPanel); sp.Children.Add(httpPanel);
        sp.Children.Add(Hint("Les secrets (jetons, clés) sont enregistrés dans mcp.json, dans ton profil Windows."));
        var ok = Btn("Enregistrer", primary: true); ok.IsDefault = true;
        var cancel = Btn("Annuler"); cancel.IsCancel = true;
        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        foot.Children.Add(cancel); foot.Children.Add(ok);
        sp.Children.Add(foot);
        w.Content = sp;
        ok.Click += (s, e) =>
            {
     var n = McpManager.ValidName(name.Text.Trim());
     if (n == null) { MessageBox.Show(w, "Nom invalide.", "AF-WORK"); return; }
     if (_mcp.All.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && x != existing)) { MessageBox.Show(w, "Ce nom est déjà utilisé.", "AF-WORK"); return; }
     var c = new McpServerConfig { Name = n, Disabled = existing?.Disabled ?? false };
     if (kind.SelectedIndex == 1)
     {
         if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) { MessageBox.Show(w, "URL invalide.", "AF-WORK"); return; }
         c.Url = u.ToString();
         c.Headers = ParsePairs(headers.Text, ':');
     }
     else
     {
         if (string.IsNullOrWhiteSpace(cmd.Text)) { MessageBox.Show(w, "Indique la commande à lancer.", "AF-WORK"); return; }
         c.Command = cmd.Text.Trim();
         c.Args = SplitArgs(args.Text);
         c.Env = ParsePairs(env.Text, '=');
         c.Cwd = string.IsNullOrWhiteSpace(cwd.Text) ? null : cwd.Text.Trim();
     }
     _mcp.Upsert(c, existing?.Name is { } old && !old.Equals(n, StringComparison.OrdinalIgnoreCase) ? old : null);
     w.DialogResult = true;
         };
        w.ShowDialog();
    }

    // ================================================================ connecteurs du compte (API France Student)
    UIElement RemotePage()
    {
        var sp = new StackPanel();
        sp.Children.Add(Hint("Connecteurs MCP distants enregistrés sur ton compte France Student (/mcp/servers). Ils sont appelés par les serveurs de France Student, pas par ton PC : le serveur doit donc être joignable sur Internet. Ils sont aussi disponibles sur le site."));
        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        var add = Btn("+ Ajouter un connecteur", primary: true);
        add.Click += async (s, e) => await EditRemoteAsync(null);
        var refresh = Btn("Actualiser");
        refresh.Click += async (s, e) => await LoadRemoteAsync();
        bar.Children.Add(add); bar.Children.Add(refresh);
        sp.Children.Add(bar);
        sp.Children.Add(_remote);
        return sp;
    }

    async Task LoadRemoteAsync()
    {
        _remote.Children.Clear();
        _remote.Children.Add(Hint("Chargement…"));
        try
        {
            var j = await _api.GetJsonAsync("/mcp/servers");
            _remote.Children.Clear();
            var data = j?["data"] as JsonArray ?? j as JsonArray ?? new JsonArray();
            if (data.Count == 0) { _remote.Children.Add(Hint("Aucun connecteur sur ce compte.")); return; }
            foreach (var srv in data)
            {
                var id = srv?["id"]?.ToString();
                var enabled = srv?["enabled"] is not JsonValue ev || !ev.TryGetValue(out bool en) || en;
                var card = Card();
                var stack = new StackPanel();
                var head = new DockPanel();
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(actions, Dock.Right);
                head.Children.Add(actions);
                var title = new StackPanel { Orientation = Orientation.Horizontal };
                title.Children.Add(Dot(enabled ? "Ok" : "Muted"));
                title.Children.Add(new TextBlock { Text = srv?["server_label"]?.ToString(), FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0) });
                var tools = srv?["available_tools"] as JsonArray;
                var oauth = srv?["oauth_status"]?.ToString();
                title.Children.Add(new TextBlock { Text = "  ·  " + (enabled ? "activé" : "désactivé") + (tools != null ? $"  ·  {tools.Count} outils" : "") + (!string.IsNullOrEmpty(oauth) ? "  ·  OAuth " + oauth : "") + (srv?["managed_by"]?.ToString() is { Length: > 0 } mb ? "  ·  géré par " + mb : ""), Foreground = R("Muted"), FontSize = 12.5 });
                head.Children.Add(title);
                var tog = Btn(enabled ? "Désactiver" : "Activer");
                tog.Click += async (s, e) => { await SafeAsync(() => _api.PostAsync($"/mcp/servers/{id}", new JsonObject { ["enabled"] = !enabled })); await LoadRemoteAsync(); };
                var edit = Btn("Modifier");
                edit.Click += async (s, e) => await EditRemoteAsync(srv as JsonObject);
                var del = Btn("Supprimer"); del.Foreground = R("Err");
                del.Click += async (s, e) =>
                {
                    if (MessageBox.Show(this, $"Supprimer le connecteur « {srv?["server_label"]} » de ton compte ?", "AF-WORK", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                    await SafeAsync(() => _api.DeleteAsync($"/mcp/servers/{id}"));
                    await LoadRemoteAsync();
                };
                actions.Children.Add(tog); actions.Children.Add(edit); actions.Children.Add(del);
                stack.Children.Add(head);
                stack.Children.Add(new TextBlock { Text = srv?["server_url"]?.ToString(), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(16, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
                if (srv?["server_description"]?.ToString() is { Length: > 0 } desc)
                    stack.Children.Add(new TextBlock { Text = desc, Foreground = R("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 4, 0, 0) });
                if (tools is { Count: > 0 })
                    stack.Children.Add(new TextBlock { Text = string.Join(", ", tools.Select(t => t?["name"]?.ToString())), FontSize = 12, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 4, 0, 0) });
                card.Child = stack;
                _remote.Children.Add(card);
            }
        }
        catch (Exception e)
        {
            _remote.Children.Clear();
            _remote.Children.Add(new TextBlock { Text = "Impossible de charger les connecteurs : " + e.Message, Foreground = R("Err"), TextWrapping = TextWrapping.Wrap });
        }
    }

    async Task EditRemoteAsync(JsonObject existing)
    {
        var w = new Window
        {
            Title = existing == null ? "Ajouter un connecteur" : "Modifier le connecteur",
            Owner = this,
            Width = 540,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = R("Bg"),
            Foreground = R("Text"),
            FontFamily = FontFamily,
            FontSize = 13.5,
        };
        w.SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(w);
        var sp = new StackPanel { Margin = new Thickness(20) };
        var label = Field(existing?["server_label"]?.ToString() ?? "");
        var url = Field(existing?["server_url"]?.ToString() ?? "");
        var desc = Field(existing?["server_description"]?.ToString() ?? "");
        var auth = new PasswordBox { Style = S("PassField"), Margin = new Thickness(0, 0, 0, 10) };
        sp.Children.Add(Lbl("Nom")); sp.Children.Add(label);
        sp.Children.Add(Lbl("URL du serveur MCP (https://…)")); sp.Children.Add(url);
        sp.Children.Add(Lbl("Description (facultatif)")); sp.Children.Add(desc);
        sp.Children.Add(Lbl(existing?["has_authorization"] is JsonValue ha && ha.TryGetValue(out bool h) && h
     ? "Jeton d'autorisation (laisser vide pour conserver l'actuel)" : "Jeton d'autorisation (facultatif, envoyé en Authorization)"));
        sp.Children.Add(auth);
        var ok = Btn("Enregistrer", primary: true); ok.IsDefault = true;
        var cancel = Btn("Annuler"); cancel.IsCancel = true;
        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        foot.Children.Add(cancel); foot.Children.Add(ok);
        sp.Children.Add(foot);
        w.Content = sp;
        JsonObject body = null;
        ok.Click += (s, e) =>
        {
            if (string.IsNullOrWhiteSpace(label.Text) || label.Text.Trim().Length > 64) { MessageBox.Show(w, "Nom requis (64 caractères max).", "AF-WORK"); return; }
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var u) || u.Scheme != "https") { MessageBox.Show(w, "URL https:// requise.", "AF-WORK"); return; }
            body = new JsonObject { ["server_label"] = label.Text.Trim(), ["server_url"] = u.ToString(), ["server_description"] = desc.Text.Trim() };
            if (existing == null) body["enabled"] = true;
            if (auth.Password.Length > 0) body["authorization"] = auth.Password;
            w.DialogResult = true;
        };
        if (w.ShowDialog() != true || body == null) return;
        var path = existing == null ? "/mcp/servers" : $"/mcp/servers/{existing["id"]}";
        await SafeAsync(() => _api.PostAsync(path, body));
        await LoadRemoteAsync();
    }

    async Task SafeAsync(Func<Task> f)
    {
        try { await f(); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "AF-WORK"); }
    }

    // ================================================================ plugins
    UIElement PluginPage()
    {
        var sp = new StackPanel();
        sp.Children.Add(Hint("Plugins au format des plugins Claude Code : un dossier avec .claude-plugin/plugin.json, et éventuellement .mcp.json (serveurs MCP), skills/<nom>/SKILL.md (instructions que l'IA peut consulter) et commands/<nom>.md (commandes « /nom » dans la zone de saisie)."));
        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        var fromZip = Btn("+ Installer depuis un .zip", primary: true);
        fromZip.Click += (s, e) =>
               {
                   var dlg = new OpenFileDialog { Filter = "Archive de plugin (*.zip)|*.zip", Title = "Choisir un plugin" };
                   if (dlg.ShowDialog(this) == true) Install(dlg.FileName);
               };
        var fromDir = Btn("Installer depuis un dossier");
        fromDir.Click += (s, e) =>
            {
     var dlg = new OpenFolderDialog { Title = "Dossier du plugin" };
     if (dlg.ShowDialog(this) == true) Install(dlg.FolderName);
         };
        var open = Btn("Ouvrir le dossier des plugins");
        open.Click += (s, e) => { Directory.CreateDirectory(PluginManager.Dir); try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + PluginManager.Dir + "\"") { UseShellExecute = true }); } catch { } };
        var sync = Btn("Importer les skills de mon compte");
        sync.Click += async (s, e) =>
        {
            if (_api == null) return;
            sync.IsEnabled = false; sync.Content = "Import…";
            try
            {
                var n = await _plugins.SyncAccountSkillsAsync(_api);
                MessageBox.Show(this, n == 0 ? "Aucun skill trouvé sur ton compte." : $"{n} skill(s) importé(s) dans le plugin « Skills du compte ».", "AF-WORK");
            }
            catch (Exception ex) { MessageBox.Show(this, "Import impossible : " + ex.Message, "AF-WORK"); }
            finally { sync.IsEnabled = true; sync.Content = "Importer les skills de mon compte"; RenderPlugins(); RenderLocal(); }
        };
        var reload = Btn("Recharger");
        reload.Click += (s, e) => { _plugins.Load(); RenderPlugins(); RenderLocal(); };
        bar.Children.Add(fromZip); bar.Children.Add(fromDir); bar.Children.Add(sync); bar.Children.Add(open); bar.Children.Add(reload);
        sp.Children.Add(bar);
        sp.Children.Add(_pluginList);
        return sp;
    }

    void Install(string source)
    {
        try
        {
            var p = _plugins.Install(source);
            RenderPlugins(); RenderLocal();
            MessageBox.Show(this, $"Plugin « {p.Name} » installé : {p.Servers.Count} serveur(s) MCP, {p.Skills.Count} skill(s), {p.Commands.Count} commande(s).", "AF-WORK");
        }
        catch (Exception e) { MessageBox.Show(this, "Installation impossible : " + e.Message, "AF-WORK"); }
    }

    void RenderPlugins()
    {
        _pluginList.Children.Clear();
        if (_plugins.All.Count == 0) { _pluginList.Children.Add(Hint("Aucun plugin installé.")); return; }
        foreach (var p in _plugins.All)
        {
            var card = Card();
            var stack = new StackPanel();
            var head = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actions, Dock.Right);
            head.Children.Add(actions);
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(Dot(p.LoadError != null ? "Err" : p.Enabled ? "Ok" : "Muted"));
            title.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0) });
            title.Children.Add(new TextBlock { Text = (p.Version != null ? "  v" + p.Version : "") + (p.Author != null ? "  ·  " + p.Author : ""), Foreground = R("Muted"), FontSize = 12.5 });
            head.Children.Add(title);
            if (p.LoadError == null)
            {
                var tog = Btn(p.Enabled ? "Désactiver" : "Activer");
                tog.Click += (s, e) => { _plugins.SetEnabled(p, !p.Enabled); RenderPlugins(); RenderLocal(); };
                actions.Children.Add(tog);
            }
            var del = Btn("Désinstaller"); del.Foreground = R("Err");
            del.Click += (s, e) =>
            {
                if (MessageBox.Show(this, $"Désinstaller « {p.Name} » ?", "AF-WORK", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                foreach (var srv in p.Servers) _mcp.Stop(srv.Name);
                try { _plugins.Uninstall(p); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "AF-WORK"); }
                RenderPlugins(); RenderLocal();
            };
            actions.Children.Add(del);
            stack.Children.Add(head);
            if (p.LoadError != null) stack.Children.Add(new TextBlock { Text = "Erreur : " + p.LoadError, Foreground = R("Err"), Margin = new Thickness(16, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(p.Description)) stack.Children.Add(new TextBlock { Text = p.Description, Foreground = R("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 4, 0, 0) });
            var parts = new List<string>();
            if (p.Servers.Count > 0) parts.Add("MCP : " + string.Join(", ", p.Servers.Select(x => x.Name)));
            if (p.Skills.Count > 0) parts.Add("Skills : " + string.Join(", ", p.Skills.Select(x => x.Name)));
            if (p.Commands.Count > 0) parts.Add("Commandes : " + string.Join(", ", p.Commands.Select(x => "/" + x.Name)));
            if (parts.Count > 0) stack.Children.Add(new TextBlock { Text = string.Join("\n", parts), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 6, 0, 0) });
            card.Child = stack;
            _pluginList.Children.Add(card);
        }
    }

    // ================================================================ utilitaires
    static string Trim(string s, int n) { s = s.Replace("\r", " ").Replace("\n", " ").Trim(); return s.Length > n ? s[..n] + "…" : s; }

    static Border Card() => new()
    {
        Background = R("Panel"),
        BorderBrush = R("Line"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14, 10, 12, 10),
        Margin = new Thickness(0, 0, 0, 8),
    };

    static System.Windows.Shapes.Ellipse Dot(string brush) => new() { Width = 9, Height = 9, Fill = R(brush), VerticalAlignment = VerticalAlignment.Center };

    static TextBlock Hint(string t) => new() { Text = t, Foreground = R("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    static TextBlock Lbl(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
    static TextBox Field(string v) => new() { Text = v, Style = S("Field"), Margin = new Thickness(0, 0, 0, 10) };
    static TextBox Area(string v) => new() { Text = v, Style = S("Field"), Height = 64, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 10), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5 };

    static Button Btn(string text, bool primary = false) => new()
    {
        Content = text,
        Style = S(primary ? "PrimaryBtn" : "ChipBtn"),
        Padding = new Thickness(11, 5, 11, 5),
        Margin = new Thickness(0, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    static Dictionary<string, string> ParsePairs(string text, char sep)
    {
        var d = new Dictionary<string, string>();
        foreach (var line in (text ?? "").Split('\n'))
        {
            int i = line.IndexOf(sep);
            if (i <= 0) continue;
            var k = line[..i].Trim();
            if (k.Length > 0) d[k] = line[(i + 1)..].Trim();
        }
        return d;
    }

    public static List<string> SplitArgs(string s)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool q = false, any = false;
        foreach (var c in (s ?? "").Trim())
        {
            if (c == '"') { q = !q; any = true; continue; }
            if (char.IsWhiteSpace(c) && !q) { if (any) { list.Add(cur.ToString()); cur.Clear(); any = false; } continue; }
            cur.Append(c); any = true;
        }
        if (any) list.Add(cur.ToString());
        return list;
    }

    static string JoinArgs(IEnumerable<string> args) =>
        string.Join(" ", args.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? "\"" + a + "\"" : a));
}

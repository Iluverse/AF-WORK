using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AFWork.Api;
using AFWork.Core;

namespace AFWork.UI;

/// <summary>
/// Paramètres : panneau superposé à la fenêtre principale, menu de sections à gauche,
/// réglages en cartes, enregistrement automatique à chaque modification.
/// </summary>
public sealed class SettingsWindow : Window
{
    static Brush R(string key) => (Brush)Application.Current.Resources[key];
    static Style S(string key) => (Style)Application.Current.Resources[key];
    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    readonly AppConfig _cfg;
    readonly PermMode _startPerm;
    readonly FsApi _api;
    readonly string _user, _chatId;
    readonly IReadOnlyList<(long Id, string Name, string Provider)> _agents;
    readonly Action _clearHistory, _openExtensions;
    readonly Dictionary<string, Func<UIElement>> _pages = new();
    readonly StackPanel _nav = new();
    readonly ContentControl _page = new();
    readonly TextBlock _title = new(), _subtitle = new();
    string _current;
    bool _loading;

    public PermMode SelectedPerm { get; private set; }
    public bool LogoutRequested { get; private set; }

    static readonly (string Key, string Icon, string Title, string Sub)[] Sections =
    {
 ("general", "\uE713", "Général", "Modèle, comportement de l'agent et instructions."),
 ("perm", "\uE72E", "Autorisations", "Ce que l'IA peut faire sans te demander."),
 ("security", "\uE8D7", "Sécurité", "Garde-fous, dossiers protégés et restauration."),
 ("notif", "\uEA8F", "Notifications", "Choisis les alertes à recevoir sur cet appareil."),
 ("usage", "\uE9D9", "Usage", "Suivi des quotas, des tokens et du contexte."),
 ("account", "\uE77B", "Compte", "Ton compte France Student."),
 ("ext", "\uEA86", "MCP et plugins", "Serveurs MCP, connecteurs du compte et plugins."),
 ("data", "\uE8B7", "Données", "Journal, dossiers et historique."),
 ("updates", "\uE895", "Mises à jour", "Nouvelles versions d'AF-WORK."),
 ("about", "\uE946", "À propos", "Version et raccourcis clavier."),
    };

    public SettingsWindow(Window owner, AppConfig cfg, PermMode currentPerm,
 IReadOnlyList<(long Id, string Name, string Provider)> agents, string user, Action clearHistory,
        FsApi api = null, string chatId = null, Action openExtensions = null, string startPage = "general")
    {
 _cfg = cfg; _startPerm = currentPerm; SelectedPerm = currentPerm;
 _agents = agents; _user = user; _clearHistory = clearHistory; _api = api; _chatId = chatId; _openExtensions = openExtensions;

 // fenêtre transparente superposée à la fenêtre principale
 WindowStyle = WindowStyle.None;
 AllowsTransparency = true;
 Background = Brushes.Transparent;
 ResizeMode = ResizeMode.NoResize;
 ShowInTaskbar = false;
 Title = "Paramètres — AF-WORK";
 FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
 FontSize = 14;
 Foreground = R("Text");
 UseLayoutRounding = true;
 if (owner != null && owner.IsVisible)
 {
     Owner = owner;
     WindowStartupLocation = WindowStartupLocation.Manual;
     var src = PresentationSource.FromVisual(owner);
     var tl = owner.PointToScreen(new Point(0, 0));
     if (src?.CompositionTarget != null) tl = src.CompositionTarget.TransformFromDevice.Transform(tl);
     Left = tl.X; Top = tl.Y; Width = owner.ActualWidth; Height = owner.ActualHeight;
 }
 else { Width = 1120; Height = 760; WindowStartupLocation = WindowStartupLocation.CenterScreen; }

 BuildPages();
 Content = BuildShell();
 PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSettings(); } };
 Loaded += (s, e) => Show(startPage);
    }

    // ================================================================ structure
    UIElement BuildShell()
    {
 var backdrop = new Border { Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x05, 0x03, 0x0B)) };
 backdrop.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == backdrop) CloseSettings(); };

 // --- menu de gauche
 var navBox = new DockPanel { Margin = new Thickness(14, 18, 14, 14) };
 var navTitle = new TextBlock { Text = "Paramètres", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(8, 0, 0, 14) };
 DockPanel.SetDock(navTitle, Dock.Top);
 navBox.Children.Add(navTitle);
 var close = new Button { Style = S("ChipBtn"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 9, 8, 9) };
 var cdp = new DockPanel();
 var kbd = new Border { Background = R("Subtle"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), Child = new TextBlock { Text = "Échap", FontSize = 11, Foreground = R("Muted") } };
 DockPanel.SetDock(kbd, Dock.Right);
 cdp.Children.Add(kbd);
 cdp.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "\uE711", FontFamily = IconFont, FontSize = 11, Margin = new Thickness(0, 1, 10, 0), Foreground = R("Text") }, new TextBlock { Text = "Fermer", Foreground = R("Text") } } });
 close.Content = cdp;
 close.Click += (s, e) => CloseSettings();
 DockPanel.SetDock(close, Dock.Bottom);
 navBox.Children.Add(close);
 var sep = new Border { Height = 1, Background = R("Line"), Margin = new Thickness(0, 8, 0, 10) };
 DockPanel.SetDock(sep, Dock.Bottom);
 navBox.Children.Add(sep);
 foreach (var sct in Sections)
 {
     var b = new Button { Style = S("SideBtn"), Tag = sct.Key, Padding = new Thickness(12, 9, 10, 9), Margin = new Thickness(0, 1, 0, 1) };
     b.Content = new StackPanel
     {
  Orientation = Orientation.Horizontal,
  Children =
  {
      new TextBlock { Text = sct.Icon, FontFamily = IconFont, FontSize = 14, Width = 24, VerticalAlignment = VerticalAlignment.Center },
      new TextBlock { Text = sct.Title, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center },
  },
     };
     var key = sct.Key;
     b.Click += (s, e) => Show(key);
     _nav.Children.Add(b);
 }
 navBox.Children.Add(new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
 var navBorder = new Border { Background = R("Side"), BorderBrush = R("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Child = navBox, CornerRadius = new CornerRadius(15, 0, 0, 15) };

 // --- page de droite
 var header = new DockPanel { Margin = new Thickness(30, 22, 18, 16) };
 var x = new Button { Style = S("IconBtn"), ToolTip = "Fermer (Échap)", VerticalAlignment = VerticalAlignment.Top, Content = new TextBlock { Text = "\uE711", FontFamily = IconFont, FontSize = 12 } };
 x.Click += (s, e) => CloseSettings();
 DockPanel.SetDock(x, Dock.Right);
 header.Children.Add(x);
 _title.FontSize = 20; _title.FontWeight = FontWeights.SemiBold;
 _subtitle.Foreground = R("Muted"); _subtitle.FontSize = 13; _subtitle.Margin = new Thickness(0, 4, 0, 0);
 header.Children.Add(new StackPanel { Children = { _title, _subtitle } });
 var right = new DockPanel();
 DockPanel.SetDock(header, Dock.Top);
 right.Children.Add(header);
 var hsep = new Border { Height = 1, Background = R("Line") };
 DockPanel.SetDock(hsep, Dock.Top);
 right.Children.Add(hsep);
 right.Children.Add(new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(30, 22, 30, 30) });

 var grid = new Grid();
 grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
 grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
 grid.Children.Add(navBorder);
 Grid.SetColumn(right, 1);
 grid.Children.Add(right);

 var panel = new Border
 {
     Background = R("Bg"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16),
     Width = Math.Min(1000, Math.Max(760, Width - 80)), Height = Math.Min(700, Math.Max(500, Height - 70)),
     HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
     Child = grid, ClipToBounds = true,
     Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Direction = 270, Opacity = 0.5 },
 };
 return new Grid { Children = { backdrop, panel } };
    }

    void Show(string key)
    {
 if (!_pages.ContainsKey(key)) key = "general";
 _current = key;
 var sct = Sections.First(x => x.Key == key);
 _title.Text = sct.Title;
 _subtitle.Text = sct.Sub;
 foreach (Button b in _nav.Children)
 {
     bool on = (string)b.Tag == key;
     b.Background = on ? R("Selected") : Brushes.Transparent;
     b.Foreground = on ? R("Text") : R("Muted");
 }
 _loading = true;
 _page.Content = _pages[key]();
 _loading = false;
    }

    void CloseSettings()
    {
 _cfg.Save();
 try { DialogResult = true; } catch (InvalidOperationException) { Close(); }
    }

    void Persist()
    {
 if (_loading) return;
 _cfg.Save();
    }

    // ================================================================ pages
    void BuildPages()
    {
 _pages["general"] = PageGeneral;
 _pages["perm"] = PagePerm;
 _pages["security"] = PageSecurity;
 _pages["notif"] = PageNotif;
 _pages["usage"] = PageUsage;
 _pages["account"] = PageAccount;
 _pages["ext"] = PageExt;
 _pages["data"] = PageData;
 _pages["updates"] = PageUpdates;
 _pages["about"] = PageAbout;
    }

    UIElement PageGeneral()
    {
 var sp = new StackPanel();
 var agent = new ComboBox { Width = 300, Padding = new Thickness(8, 5, 8, 5), MaxDropDownHeight = 420 };
 foreach (var a in _agents) agent.Items.Add(new ComboBoxItem { Content = a.Name + (IsGemini(a) ? "  (sans outils)" : ""), Tag = a.Id });
 agent.SelectedIndex = Math.Max(0, _agents.ToList().FindIndex(a => a.Id == _cfg.AgentId));
 if (_agents.Count == 0) { agent.Items.Add(new ComboBoxItem { Content = "(liste indisponible)" }); agent.IsEnabled = false; agent.SelectedIndex = 0; }
 agent.SelectionChanged += (s, e) => { if ((agent.SelectedItem as ComboBoxItem)?.Tag is long id) { _cfg.AgentId = id; Persist(); } };

 var card = Card(sp);
 RowControl(card, "Modèle par défaut", "Utilisé pour les nouvelles sessions. Les modèles Gemini ne prennent pas en charge les outils.", agent);
 Divider(card);
 RowControl(card, "Étapes max par tâche", "Allers-retours d'outils avant une pause (5 à 200). Chaque étape compte dans ton quota.",
     NumBox(_cfg.MaxSteps, 5, 200, v => _cfg.MaxSteps = v));
 Divider(card);
 RowControl(card, "Délai par défaut des commandes", "En secondes (1 à 600), quand l'IA n'en précise pas.",
     NumBox(_cfg.CommandTimeout, 1, 600, v => _cfg.CommandTimeout = v));
 Divider(card);
 Toggle(card, "Recherche web", "L'IA peut chercher sur Internet pendant une tâche (sinon, active-la message par message avec 🌐).", _cfg.WebSearch, v => _cfg.WebSearch = v);

 SectionLabel(sp, "Instructions personnalisées");
 var instr = Area(_cfg.CustomInstructions, 140);
 instr.TextChanged += (s, e) =>
 {
     if (instr.Text.Length > 4000) { instr.BorderBrush = R("Err"); return; }
     _cfg.CustomInstructions = string.IsNullOrWhiteSpace(instr.Text) ? null : instr.Text.Trim();
     Persist();
 };
 var ic = Card(sp);
 ic.Children.Add(Hint("Ajoutées au début de chaque nouvelle session : style, langue, conventions de code… (4 000 caractères max)."));
 ic.Children.Add(instr);
 return sp;
    }

    UIElement PagePerm()
    {
 var sp = new StackPanel();
 var card = Card(sp);
 foreach (var m in Enum.GetValues<PermMode>())
 {
     var mode = m;
     var rb = new RadioButton { GroupName = "perm", IsChecked = m == SelectedPerm, Cursor = Cursors.Hand, Margin = new Thickness(0, 6, 0, 6), Foreground = R("Text") };
     rb.Content = new StackPanel
     {
  Margin = new Thickness(6, 0, 0, 0),
  Children =
  {
      new TextBlock { Text = Policy.Label(m), FontWeight = FontWeights.SemiBold, Foreground = m == PermMode.Bypass ? R("Err") : R("Text") },
      new TextBlock { Text = Policy.Description(m), FontSize = 12.5, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap },
  },
     };
     rb.Checked += (s, e) =>
     {
  if (_loading || mode == SelectedPerm) return;
  if (mode == PermMode.Bypass && !ConfirmBypass(this, _cfg.BypassOutside)) { Show("perm"); return; }
  SelectedPerm = mode;
  _cfg.Perm = mode.ToString();
  Persist();
     };
     card.Children.Add(rb);
 }

 SectionLabel(sp, "Bypass");
 var bc = Card(sp);
 Toggle(bc, "Mémoriser le mode Bypass au redémarrage", "Sinon, AF-WORK redémarre en mode Demander quand Bypass était actif.", _cfg.RememberBypass, v => _cfg.RememberBypass = v);
 Divider(bc);
 Toggle(bc, "Accès aux fichiers hors du dossier de travail", "Autorise les chemins absolus et « .. » en Bypass (sauf dossiers protégés).", _cfg.BypassOutside, v => _cfg.BypassOutside = v);

 SectionLabel(sp, "Commandes toujours autorisées");
 var ac = Card(sp);
 ac.Children.Add(Hint("Une par ligne, en modes Auto et Projet. Une commande qui commence par l'une d'elles passe sans confirmation, si elle n'enchaîne pas d'autres commandes. Exemples : npm install, pip install, git commit."));
 var allowed = Area(string.Join(Environment.NewLine, _cfg.AllowedCommands ?? new()), 110, mono: true);
 allowed.TextChanged += (s, e) => { _cfg.AllowedCommands = Lines(allowed.Text); Persist(); };
 ac.Children.Add(allowed);
 return sp;
    }

    UIElement PageSecurity()
    {
 var sp = new StackPanel();
 var card = Card(sp);
 Toggle(card, "Toujours confirmer les suppressions", "Remove-Item, del, rm, git clean, git reset --hard… demandent ton accord, même en Auto, Projet ou Bypass.", _cfg.ConfirmDeletes, v => _cfg.ConfirmDeletes = v);
 Divider(card);
 Toggle(card, "Signaler les tentatives d'injection de prompt", "Avertit quand un fichier lu ou une sortie de commande contient des instructions destinées à l'IA.", _cfg.InjectionWarnings, v => _cfg.InjectionWarnings = v);
 Divider(card);
 Toggle(card, "Exécution isolée des commandes (expérimental)", "Intégrité Windows basse : les commandes ne peuvent écrire que dans le dossier de travail. npm, pip ou git peuvent alors échouer.", _cfg.IsolatedCommands, v => _cfg.IsolatedCommands = v);

 SectionLabel(sp, "Dossiers protégés");
 var pc = Card(sp);
 pc.Children.Add(Hint("Un par ligne. L'IA ne peut pas y écrire ni y lancer de commande, même en Bypass. Le dossier de travail reste toujours accessible. Variables acceptées : %USERPROFILE%, %APPDATA%…"));
 var prot = Area(string.Join(Environment.NewLine, _cfg.ProtectedDirs ?? new()), 130, mono: true);
 prot.TextChanged += (s, e) => { _cfg.ProtectedDirs = Lines(prot.Text); Persist(); };
 pc.Children.Add(prot);
 var reset = Chip("Rétablir la liste par défaut");
 reset.Margin = new Thickness(0, 10, 0, 0);
 reset.Click += (s, e) => prot.Text = string.Join(Environment.NewLine, Safety.DefaultProtected());
 pc.Children.Add(reset);

 SectionLabel(sp, "Points de restauration");
 var rc = Card(sp);
 RowControl(rc, "Durée de conservation", "En jours (1 à 365). Ils permettent d'annuler les modifications de fichiers d'une tâche.", NumBox(_cfg.CheckpointDays, 1, 365, v => _cfg.CheckpointDays = v));
 return sp;
    }

    UIElement PageNotif()
    {
 var sp = new StackPanel();
 var top = Card(sp);
 var head = new DockPanel();
 var test = Chip("Tester");
 test.Click += (s, e) =>
 {
     System.Media.SystemSounds.Asterisk.Play();
     (Owner as MainWindow)?.TestNotification();
 };
 DockPanel.SetDock(test, Dock.Right);
 head.Children.Add(test);
 var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), FontSize = 13 };
 void Status()
 {
     status.Inlines.Clear();
     status.Inlines.Add(new System.Windows.Documents.Run("● ") { Foreground = _cfg.WindowsNotifications ? R("Ok") : R("Muted") });
     status.Inlines.Add(new System.Windows.Documents.Run(_cfg.WindowsNotifications ? "Notifications actives" : "Notifications désactivées") { Foreground = _cfg.WindowsNotifications ? R("Ok") : R("Muted") });
 }
 Status();
 DockPanel.SetDock(status, Dock.Right);
 head.Children.Add(status);
 head.Children.Add(IconTitle("\uEA8F", "Notifications sur cet appareil", "Choisis les alertes à recevoir ci-dessous."));
 top.Children.Add(head);

 var card = Card(sp);
 Toggle(card, "Notifications Windows", "Bulles de notification de la zone de notification.", _cfg.WindowsNotifications, v => { _cfg.WindowsNotifications = v; Status(); });
 Divider(card);
 Toggle(card, "Réponse terminée en arrière-plan", "Signaler la fin d'une tâche quand la fenêtre n'est pas au premier plan.", _cfg.NotifyOnDone, v => _cfg.NotifyOnDone = v);
 Divider(card);
 Toggle(card, "Autorisation demandée par un outil", "Son quand une action (Code ou MCP) attend ton accord.", _cfg.SoundOnApproval, v => _cfg.SoundOnApproval = v);
 Divider(card);
 Toggle(card, "Continuer en arrière-plan", "Une tâche en cours se poursuit si tu fermes la fenêtre (AF-WORK reste dans la zone de notification).", _cfg.MinimizeToTray, v => _cfg.MinimizeToTray = v);
 Divider(card);
 Toggle(card, "Reprise automatique après quota", "Une tâche arrêtée par le quota reprend seule à sa réinitialisation (l'application doit rester ouverte).", _cfg.AutoResume, v => _cfg.AutoResume = v);
 return sp;
    }

    // ---------------- Usage
    UIElement PageUsage()
    {
 var sp = new StackPanel();
 if (_api == null) { sp.Children.Add(Hint("Connecte-toi pour voir ton usage.")); return sp; }

 var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
 var refreshed = new TextBlock { Foreground = R("Muted"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
 var refresh = new Button { Style = S("ChipBtn"), Width = 36, Height = 34, Padding = new Thickness(0), ToolTip = "Actualiser", Content = new TextBlock { Text = "\uE72C", FontFamily = IconFont, FontSize = 13 } };
 var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { refreshed, refresh } };
 DockPanel.SetDock(right, Dock.Right);
 head.Children.Add(right);
 head.Children.Add(new StackPanel
 {
     Children =
     {
  new TextBlock { Text = "Tes limites d'utilisation", FontWeight = FontWeights.SemiBold, FontSize = 15 },
  new TextBlock { Text = "La consommation de ton compte sur chaque quota disponible.", Foreground = R("Muted"), FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0) },
     },
 });
 sp.Children.Add(head);
 var limits = Card(sp);
 limits.Children.Add(Hint("Chargement…"));

 SectionLabel(sp, "ACTIVITÉ TOKENS", upper: true);
 var tokens = Card(sp);
 tokens.Children.Add(Hint("Chargement…"));

 SectionLabel(sp, "CONVERSATION EN COURS", upper: true);
 var ctx = Card(sp);
 ctx.Children.Add(Hint(_chatId == null ? "Ouvre une conversation pour voir l'occupation de son contexte." : "Chargement…"));

 async void Load()
 {
     refreshed.Text = "Actualisation…";
     await LoadLimitsAsync(limits);
     await LoadTokensAsync(tokens);
     if (_chatId != null) await LoadContextAsync(ctx);
     refreshed.Text = "Actualisé à " + DateTime.Now.ToString("HH:mm");
 }
 refresh.Click += (s, e) => Load();
 Load();
 return sp;
    }

    async Task LoadLimitsAsync(StackPanel card)
    {
 try
 {
     var j = await _api.GetJsonAsync("/user/usage");
     card.Children.Clear();
     var b = j?["chatBudget"];
     double chat = D(b?["usedPercent"]);
     var reset = b?["resetAt"]?.ToString();
     UsageRow(card, "Budget du chat", reset != null ? $"Réinitialisé le {FsApi.FormatDate(reset)}." : "Plafond quotidien de messages.", chat);
     if (b?["providerShares"] is JsonArray shares)
  foreach (var p in shares.Where(x => x != null))
      UsageRow(card, "  " + ProviderName(p!["provider"]?.ToString()), "Part de ce fournisseur dans le budget.", D(p["usedPercent"]), small: true);
     if (b?["accountingUncertain"] is JsonValue au && au.TryGetValue(out bool unc) && unc)
  card.Children.Add(Hint("Le décompte est approximatif pour le moment (information de France Student)."));
     foreach (var l in (j?["rateLimits"] as JsonArray ?? new JsonArray()).Where(x => x != null))
     {
  Divider(card);
  long used = L(l!["used"]), limit = L(l["limit"]);
  var name = RateLimitName(l["type"]?.ToString(), l["bucket"]?.ToString());
  var lr = l["resetAt"]?.ToString();
  var sub = limit > 0 ? $"{used} / {limit} utilisé(s)" + (lr != null ? $" · réinitialisation {FsApi.FormatDate(lr)}" : "") : (used == 0 ? "Pas encore utilisé." : $"{used} utilisé(s)");
  UsageRow(card, name, sub, l["usedPercent"] != null ? D(l["usedPercent"]) : limit > 0 ? used * 100.0 / limit : 0);
     }
     if (j?["rateLimitPowerUpActive"] is JsonValue pu && pu.TryGetValue(out bool on) && on)
  card.Children.Add(Hint("⚡ Power-up de limite actif."));
 }
 catch (Exception e) { card.Children.Clear(); card.Children.Add(Hint("Usage indisponible : " + e.Message)); }
    }

    async Task LoadTokensAsync(StackPanel card)
    {
 try
 {
     var j = await _api.GetJsonAsync("/user/tokenusage?tokenUsageDays=343");
     card.Children.Clear();
     var days = new Dictionary<DateTime, long>();
     foreach (var d in (j?["last7DaysTokenUsage"] as JsonArray ?? new JsonArray()).Where(x => x != null))
  if (DateTime.TryParse(d!["date"]?.ToString(), out var dt)) days[dt.Date] = L(d["totalTokens"]) is var t && t > 0 ? t : L(d["inputTokens"]) + L(d["outputTokens"]);
     long total = days.Values.Sum();
     if (total == 0) total = L(j?["totalTokenCount"]);
     card.Children.Add(new TextBlock { Text = $"{total:N0} tokens sur les 343 derniers jours".Replace(",", " "), FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 14) });
     card.Children.Add(Heatmap(days));
     long tin = L(j?["promptTokenCount"]), tout = L(j?["candidatesTokenCount"]), tr = L(j?["reasoningTokenCount"]);
     if (tin + tout + tr > 0)
  card.Children.Add(Hint($"Cumul : entrée {Tok(tin)} · sortie {Tok(tout)} · raisonnement {Tok(tr)}"));
 }
 catch (Exception e) { card.Children.Clear(); card.Children.Add(Hint("Statistiques indisponibles : " + e.Message)); }
    }

    async Task LoadContextAsync(StackPanel card)
    {
 try
 {
     var j = await _api.GetJsonAsync($"/chats/{_chatId}/context");
     card.Children.Clear();
     double pct = D(j?["usagePercent"]);
     long used = L(j?["usedTokens"]), win = L(j?["contextWindow"]);
     UsageRow(card, j?["modelName"]?.ToString() ?? "Contexte", win > 0 ? $"{Tok(used)} sur {Tok(win)} tokens" : $"{Tok(used)} tokens", pct);
     foreach (var c in (j?["categories"] as JsonArray ?? new JsonArray()).Where(x => x != null && L(x["tokens"]) > 0))
  card.Children.Add(new DockPanel
  {
      Margin = new Thickness(0, 6, 0, 0),
      Children = { Docked(new TextBlock { Text = Tok(L(c!["tokens"])), Foreground = R("Muted"), FontSize = 12.5 }, Dock.Right), new TextBlock { Text = CategoryName(c["key"]?.ToString()), FontSize = 12.5 } },
  });
 }
 catch (Exception e) { card.Children.Clear(); card.Children.Add(Hint("Contexte indisponible : " + e.Message)); }
    }

    UIElement Heatmap(Dictionary<DateTime, long> days)
    {
 const int cell = 12, gap = 3, weeks = 49;
 var today = DateTime.Today;
 var start = today.AddDays(-(weeks * 7 - 1) - ((int)today.DayOfWeek + 6) % 7 + 0);
 start = start.AddDays(-((int)start.DayOfWeek + 6) % 7); // lundi
 long max = Math.Max(1, days.Values.DefaultIfEmpty(0).Max());
 var canvas = new Canvas { Height = 18 + 7 * (cell + gap), Width = weeks * (cell + gap) + 4, HorizontalAlignment = HorizontalAlignment.Left };
 var accent = ((SolidColorBrush)R("Accent")).Color;
 int lastMonth = -1;
 for (int w = 0; w < weeks; w++)
     for (int d = 0; d < 7; d++)
     {
  var date = start.AddDays(w * 7 + d);
  if (date > today) continue;
  if (d == 0 && date.Month != lastMonth)
  {
      lastMonth = date.Month;
      var m = new TextBlock { Text = date.ToString("MMM", new System.Globalization.CultureInfo("fr-FR")), FontSize = 11, Foreground = R("Muted") };
      Canvas.SetLeft(m, w * (cell + gap)); Canvas.SetTop(m, 0);
      canvas.Children.Add(m);
  }
  days.TryGetValue(date, out var v);
  double level = v <= 0 ? 0 : 0.3 + 0.7 * Math.Sqrt(v / (double)max);
  var r = new Rectangle
  {
      Width = cell, Height = cell, RadiusX = 3, RadiusY = 3,
      Fill = v <= 0 ? R("Line") : new SolidColorBrush(Color.FromArgb((byte)(255 * level), accent.R, accent.G, accent.B)),
      ToolTip = $"{date:dddd d MMMM} : {Tok(v)} tokens",
  };
  Canvas.SetLeft(r, w * (cell + gap)); Canvas.SetTop(r, 18 + d * (cell + gap));
  canvas.Children.Add(r);
     }
 return new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    void UsageRow(StackPanel card, string title, string sub, double pct, bool small = false)
    {
 pct = Math.Clamp(double.IsNaN(pct) ? 0 : pct, 0, 100);
 var g = new Grid { Margin = new Thickness(0, small ? 4 : 8, 0, small ? 4 : 8) };
 g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
 g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
 g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
 g.Children.Add(new StackPanel
 {
     Children =
     {
  new TextBlock { Text = title, FontWeight = small ? FontWeights.Normal : FontWeights.SemiBold, FontSize = small ? 12.5 : 13.5 },
  new TextBlock { Text = sub, Foreground = R("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = small ? Visibility.Collapsed : Visibility.Visible },
     },
 });
 var bar = new ProgressBar { Style = S("Bar"), Value = pct, Maximum = 100, VerticalAlignment = VerticalAlignment.Center, Foreground = pct >= 90 ? R("Err") : pct >= 70 ? R("Warn") : R("Accent") };
 Grid.SetColumn(bar, 1);
 g.Children.Add(bar);
 var label = new TextBlock { Text = $"{pct:0} % utilisé", FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = R(small ? "Muted" : "Text") };
 Grid.SetColumn(label, 2);
 g.Children.Add(label);
 card.Children.Add(g);
    }

    /// <summary>Nom lisible d'une limite renvoyée par /user/usage.</summary>
    public static string RateLimitName(string type, string bucket)
    {
 var k = ((type ?? "") + " " + (bucket ?? "")).ToLowerInvariant();
 if (k.Contains("transcri") || k.Contains("audio")) return "Transcription audio en texte";
 if (k.Contains("image")) return "Génération d'images";
 if (k.Contains("search") || k.Contains("web")) return "Recherche web";
 if (k.Contains("file") || k.Contains("upload")) return "Envoi de fichiers";
 if (k.Contains("chat") || k.Contains("message")) return "Messages de chat";
 var raw = (bucket ?? type ?? "Limite").Replace('_', ' ').Replace('-', ' ');
 return raw.Length > 0 ? char.ToUpper(raw[0]) + raw[1..] : "Limite";
    }

    static string ProviderName(string p) => (p ?? "").ToLowerInvariant() switch
    {
 "openai" => "OpenAI (GPT)", "anthropic" => "Anthropic (Claude)", "google" or "gemini" => "Google (Gemini)", "mistral" => "Mistral", _ => p ?? "?",
    };

    static string CategoryName(string k) => k switch
    {
 "system_prompt" => "Prompt système", "tools" => "Outils", "rules" => "Instructions", "skills" => "Skills", "mcp" => "MCP", "conversation" => "Conversation", _ => k,
    };

    // ---------------- autres pages
    UIElement PageAccount()
    {
 var sp = new StackPanel();
 var card = Card(sp);
 var head = new DockPanel();
 var logout = Chip("Se déconnecter");
 logout.Foreground = R("Err");
 logout.Click += (s, e) =>
 {
     if (MessageBox.Show(this, "Se déconnecter de France Student ?", "AF-WORK", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
     LogoutRequested = true;
     CloseSettings();
 };
 DockPanel.SetDock(logout, Dock.Right);
 head.Children.Add(logout);
 var initial = string.IsNullOrEmpty(_user) ? "?" : char.ToUpper(_user[0]).ToString();
 var avatar = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(21), Background = R("AccentGradient"), Margin = new Thickness(0, 0, 14, 0), Child = new TextBlock { Text = initial, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
 DockPanel.SetDock(avatar, Dock.Left);
 head.Children.Add(avatar);
 head.Children.Add(new StackPanel
 {
     VerticalAlignment = VerticalAlignment.Center,
     Children =
     {
  new TextBlock { Text = string.IsNullOrEmpty(_user) ? "Connecté" : _user, FontWeight = FontWeights.SemiBold, FontSize = 14 },
  new TextBlock { Text = "Compte France Student", Foreground = R("Muted"), FontSize = 12.5 },
     },
 });
 card.Children.Add(head);
 sp.Children.Add(Hint("Pour ajouter un autre compte ou en changer, utilise le menu du compte en bas à gauche (Ctrl+Maj+A)."));
 return sp;
    }

    UIElement PageExt()
    {
 var sp = new StackPanel();
 var card = Card(sp);
 var head = new DockPanel();
 var open = new Button { Content = "Ouvrir les extensions", Style = S("PrimaryBtn"), Padding = new Thickness(14, 7, 14, 7) };
 open.Click += (s, e) => { var act = _openExtensions; CloseSettings(); act?.Invoke(); };
 DockPanel.SetDock(open, Dock.Right);
 head.Children.Add(open);
 head.Children.Add(IconTitle("\uEA86", "Serveurs MCP, connecteurs et plugins", "Ajout, test et autorisations des outils externes (Ctrl+Maj+E)."));
 card.Children.Add(head);
 return sp;
    }

    UIElement PageData()
    {
 var sp = new StackPanel();
 var card = Card(sp);
 RowControl(card, "Journal des actions de l'IA", "Chaque écriture, commande et restauration (changes.jsonl).", ActionChip("Ouvrir", () =>
 {
     if (!File.Exists(AppPaths.ChangeLog)) { MessageBox.Show(this, "Aucune action enregistrée pour l'instant.", "AF-WORK"); return; }
     Open("notepad.exe", AppPaths.ChangeLog);
 }));
 Divider(card);
 RowControl(card, "Dossier des données", "Réglages, sessions, MCP, plugins et points de restauration.", ActionChip("Ouvrir", () => Open("explorer.exe", AppPaths.Data)));
 Divider(card);
 var clear = ActionChip("Effacer", null);
 clear.Foreground = R("Err");
 clear.Click += (s, e) =>
 {
     if (MessageBox.Show(this, "Supprimer toutes les sessions d'AF-WORK ?\n(Tes fichiers et tes conversations sur le site France Student ne sont pas touchés.)", "AF-WORK", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
     _clearHistory?.Invoke();
     clear.Content = "Effacé ✓";
     clear.IsEnabled = false;
 };
 RowControl(card, "Historique des sessions", "Supprime les sessions locales de ce compte.", clear);
 return sp;
    }

    UIElement PageUpdates()
    {
 var sp = new StackPanel();
 var card = Card(sp);
 Toggle(card, "Vérifier au démarrage", "Propose l'installation quand une nouvelle version est publiée.", _cfg.CheckUpdates, v => _cfg.CheckUpdates = v);
 Divider(card);
 var repo = new TextBox { Text = _cfg.UpdateRepo ?? "", Style = S("Field"), FontFamily = Mono, Width = 260 };
 repo.TextChanged += (s, e) => { _cfg.UpdateRepo = string.IsNullOrWhiteSpace(repo.Text) ? null : repo.Text.Trim(); Persist(); };
 RowControl(card, "Dépôt GitHub", "Format propriétaire/nom. AF-WORK propose l'installeur (…Setup….exe) de la dernière release.", repo);
 Divider(card);
 var check = ActionChip("Vérifier maintenant", null);
 check.Click += async (s, e) =>
 {
     check.IsEnabled = false;
     try
     {
  var r = await Updater.CheckAsync(repo.Text);
  MessageBox.Show(this, r == null ? $"AF-WORK est à jour (version {Updater.Current.ToString(3)}), ou le dépôt n'est pas configuré." : $"Nouvelle version disponible : {r.Tag}. Elle sera proposée au prochain démarrage.", "AF-WORK");
     }
     catch (Exception ex) { MessageBox.Show(this, "Vérification impossible : " + ex.Message, "AF-WORK"); }
     finally { check.IsEnabled = true; }
 };
 RowControl(card, $"Version installée : {Updater.Current.ToString(3)}", null, check);
 return sp;
    }

    UIElement PageAbout()
    {
 var sp = new StackPanel();
 var card = Card(sp);
 var head = new StackPanel { Orientation = Orientation.Horizontal };
 head.Children.Add(new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/af-work-256.png")), Width = 48, Height = 48, Margin = new Thickness(0, 0, 14, 0) });
 head.Children.Add(new StackPanel
 {
     VerticalAlignment = VerticalAlignment.Center,
     Children =
     {
  new TextBlock { Text = "AF-WORK " + Updater.Current.ToString(3), FontWeight = FontWeights.SemiBold, FontSize = 16 },
  new TextBlock { Text = "Client Work & Code non officiel pour France Student.", Foreground = R("Muted"), FontSize = 12.5 },
     },
 });
 card.Children.Add(head);
 SectionLabel(sp, "Raccourcis clavier");
 var keys = Card(sp);
 foreach (var (k, a) in new[]
 {
     ("Entrée / Maj+Entrée", "Envoyer / nouvelle ligne"), ("Ctrl+N", "Nouvelle session"), ("Ctrl+K", "Rechercher"), ("Ctrl+B", "Barre latérale"),
     ("Ctrl+J", "Panneau de droite"), ("Ctrl+,", "Paramètres"), ("Ctrl+Maj+A", "Comptes"), ("Ctrl+Maj+E", "Extensions"), ("Échap", "Arrêter la tâche / fermer"),
     ("@ et /", "Mentionner un fichier / commande de plugin"),
 })
 {
     keys.Children.Add(new DockPanel
     {
  Margin = new Thickness(0, 5, 0, 5),
  Children =
  {
      Docked(new Border { Background = R("Subtle"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 3), Child = new TextBlock { Text = k, FontSize = 12, FontFamily = Mono } }, Dock.Right),
      new TextBlock { Text = a, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center },
  },
     });
 }
 return sp;
    }

    // ================================================================ briques
    static StackPanel Card(Panel parent)
    {
 var inner = new StackPanel();
 parent.Children.Add(new Border
 {
     Background = R("Panel"), BorderBrush = R("Line"), BorderThickness = new Thickness(1),
     CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 14, 20, 14), Margin = new Thickness(0, 0, 0, 14), Child = inner,
 });
 return inner;
    }

    static void Divider(Panel p) => p.Children.Add(new Border { Height = 1, Background = R("Line"), Margin = new Thickness(-20, 10, -20, 10) });

    static void SectionLabel(Panel p, string text, bool upper = false) => p.Children.Add(new TextBlock
    {
 Text = text, FontWeight = FontWeights.SemiBold, FontSize = upper ? 12 : 15, Foreground = upper ? R("Muted") : R("Text"),
 Margin = new Thickness(2, 8, 0, 10),
    });

    static TextBlock Hint(string t) => new() { Text = t, Foreground = R("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };

    static UIElement IconTitle(string icon, string title, string sub)
    {
 var box = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = R("Subtle"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 14, 0), Child = new TextBlock { Text = icon, FontFamily = IconFont, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
 return new StackPanel
 {
     Orientation = Orientation.Horizontal,
     Children =
     {
  box,
  new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 }, new TextBlock { Text = sub, Foreground = R("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap } } },
     },
 };
    }

    void Toggle(Panel p, string title, string desc, bool value, Action<bool> set)
    {
 var sw = new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, -10, 0) };
 sw.Checked += (s, e) => { set(true); Persist(); };
 sw.Unchecked += (s, e) => { set(false); Persist(); };
 var dp = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
 DockPanel.SetDock(sw, Dock.Right);
 dp.Children.Add(sw);
 dp.Children.Add(TitleDesc(title, desc));
 dp.MouseLeftButtonUp += (s, e) => { if (e.OriginalSource is not CheckBox) sw.IsChecked = sw.IsChecked != true; };
 p.Children.Add(dp);
    }

    static void RowControl(Panel p, string title, string desc, FrameworkElement control)
    {
 var dp = new DockPanel();
 control.VerticalAlignment = VerticalAlignment.Center;
 control.Margin = new Thickness(16, 0, 0, 0);
 DockPanel.SetDock(control, Dock.Right);
 dp.Children.Add(control);
 dp.Children.Add(TitleDesc(title, desc));
 p.Children.Add(dp);
    }

    static StackPanel TitleDesc(string title, string desc)
    {
 var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
 sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
 if (!string.IsNullOrEmpty(desc)) sp.Children.Add(new TextBlock { Text = desc, Foreground = R("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
 return sp;
    }

    TextBox NumBox(int value, int min, int max, Action<int> set)
    {
 var tb = new TextBox { Text = value.ToString(), Style = S("Field"), Width = 90, TextAlignment = TextAlignment.Center };
 tb.TextChanged += (s, e) =>
 {
     bool ok = int.TryParse(tb.Text.Trim(), out var v) && v >= min && v <= max;
     tb.ToolTip = ok ? null : $"Entre {min} et {max}";
     tb.Foreground = ok ? R("Text") : R("Err");
     if (ok) { set(v); Persist(); }
 };
 tb.LostFocus += (s, e) => { if (!int.TryParse(tb.Text.Trim(), out var v) || v < min || v > max) tb.Text = value.ToString(); };
 return tb;
    }

    static TextBox Area(string text, double height, bool mono = false) => new()
    {
 Text = text ?? "", Style = S("Field"), Height = height, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
 VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = mono ? Mono : (FontFamily)Application.Current.Resources["UiFont"], FontSize = mono ? 12.5 : 13.5,
    };

    static Button Chip(string text) => new() { Content = text, Style = S("ChipBtn"), Padding = new Thickness(14, 7, 14, 7), HorizontalAlignment = HorizontalAlignment.Left, Foreground = R("Text") };

    static Button ActionChip(string text, Action act)
    {
 var b = Chip(text);
 if (act != null) b.Click += (s, e) => act();
 return b;
    }

    static T Docked<T>(T el, Dock d) where T : UIElement { DockPanel.SetDock(el, d); return el; }

    static List<string> Lines(string t) => (t ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    static double D(JsonNode n) => n is JsonValue v && v.TryGetValue(out double d) ? d : 0;
    static long L(JsonNode n) => n is JsonValue v && v.TryGetValue(out long l) ? l : n is JsonValue v2 && v2.TryGetValue(out double d) ? (long)d : 0;
    static string Tok(long n) => n >= 1_000_000 ? $"{n / 1_000_000.0:0.#} M" : n >= 1000 ? $"{n / 1000.0:0.#} k" : n.ToString();

    static bool IsGemini((long Id, string Name, string Provider) a) =>
 a.Provider.Contains("google") || a.Provider.Contains("gemini") || a.Name.Contains("Gemini", StringComparison.OrdinalIgnoreCase);

    public static bool ConfirmBypass(Window owner, bool outside) =>
 MessageBox.Show(owner,
     "Mode Bypass : l'IA modifie les fichiers et exécute toutes les commandes sans aucune confirmation" +
     (outside ? ", y compris en dehors du dossier de travail" : "") +
     " (sauf dossiers protégés et suppressions, si ces garde-fous sont activés).\n\nActiver le mode Bypass ?",
     "AF-WORK — Bypass", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    static void Open(string exe, string arg)
    {
 try { Process.Start(new ProcessStartInfo(exe, "\"" + arg + "\"") { UseShellExecute = true }); } catch { }
    }
}

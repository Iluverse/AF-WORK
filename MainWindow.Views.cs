using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AFWork.Api;
using AFWork.Core;

namespace AFWork;

/// <summary>Rendu de la fenêtre principale : sessions, accueil, autorisations, budget, état occupé.</summary>
public partial class MainWindow
{
    void RenderPerm()
    {
        bool bypass = _perm == PermMode.Bypass;
        PermText.Text = Policy.Label(_perm);
        PermIcon.Text = _perm switch { PermMode.Bypass => "\uE7BA", PermMode.Plan => "\uE7B3", PermMode.Project => "\uE8F4", PermMode.Auto => "\uE945", _ => "\uE72E" };
        PermBtn.ToolTip = Policy.Description(_perm) + (bypass && _cfg.BypassOutside ? " Accès hors du dossier de travail autorisé." : "");
        PermBtn.BorderBrush = bypass ? R("Err") : _perm == PermMode.Project ? R("Accent") : R("Line");
        PermBtn.Background = bypass ? R("ErrSoft") : Brushes.Transparent;
        PermText.Foreground = PermIcon.Foreground = bypass ? R("Err") : R("Muted");
        PermText.FontWeight = bypass ? FontWeights.SemiBold : FontWeights.Normal;
    }

    void RenderSessions()
    {
        SessionList.Items.Clear();
        var list = _store.All.Where(x => x.Mode == _mode && OwnedByCurrent(x)
         && (_search.Length == 0 || x.Title.Contains(_search, StringComparison.OrdinalIgnoreCase)
             || (x.Workspace ?? "").Contains(_search, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Updated).ToList();
        string lastGroup = null;
        foreach (var s in list)
        {
            var g = DateGroup(s.Updated);
            if (g != lastGroup)
            {
                SessionList.Items.Add(new ListBoxItem { Content = g, Style = (Style)FindResource("SessionHeaderItem") });
                lastGroup = g;
            }
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = s.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13.5 });
            sp.Children.Add(new TextBlock
            {
                Text = (System.IO.Path.GetFileName(s.Workspace ?? "") is { Length: > 0 } n ? n : "sans dossier") + " · " + s.Updated.ToString("HH:mm"),
                Foreground = R("Muted"),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0),
            });
            var item = new ListBoxItem { Content = sp, Tag = s, ToolTip = s.Title };
            var sess = s;
            var cm = new ContextMenu();
            cm.Items.Add(Item("\uE8AC", "Renommer", () => { if (sess != _current) OpenSession(sess); Rename(); }));
            cm.Items.Add(Item("\uE74D", "Supprimer", () => { if (sess != _current) OpenSession(sess); DeleteCurrent(); }));
            item.ContextMenu = cm;
            SessionList.Items.Add(item);
            if (s == _current) item.IsSelected = true;
        }
        if (list.Count == 0)
            SessionList.Items.Add(new ListBoxItem
            {
                Content = new TextBlock { Text = _search.Length > 0 ? "Aucun résultat." : "Aucune session pour l'instant.", Foreground = R("Muted"), FontSize = 13 },
                IsEnabled = false,
            });
    }

    static string DateGroup(DateTime d)
    {
        var days = (DateTime.Today - d.Date).Days;
        return days <= 0 ? "Aujourd'hui" : days == 1 ? "Hier" : days < 7 ? "7 derniers jours" : days < 30 ? "30 derniers jours" : d.ToString("MMMM yyyy");
    }

    void ShowWelcome()
    {
        Transcript.Children.Clear();
        TitleText.Text = "";
        TitleActions.Visibility = Visibility.Collapsed;
        if (_panelOpen) TogglePanel(false);
        RenderChanges();
        var hour = DateTime.Now.Hour;
        var hello = hour < 5 ? "Bonne nuit" : hour < 18 ? "Bonjour" : "Bonsoir";
        var who = _accounts.Current?.Label ?? (_auth?.UserLabel is { } u ? u.Split('@')[0] : null);

        var sp = new StackPanel { Margin = new Thickness(0, 80, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        var h = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var logo = UI.Cards.Logo(44);
        logo.Margin = new Thickness(0, 0, 14, 0);
        logo.VerticalAlignment = VerticalAlignment.Center;
        h.Children.Add(logo);
        h.Children.Add(new TextBlock { Text = hello + (who != null ? ", " + Cap(who) : ""), FontSize = 34, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(h);
        sp.Children.Add(new TextBlock
        {
            Text = _mode == "code" ? "On code quoi aujourd'hui ? Lis, modifie et teste ton projet." : "Qu'est-ce qu'on prépare ? Documents, fiches, rapports, tri de fichiers…",
            Foreground = R("Muted"),
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 30),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        });

        var grid = new UniformGrid { Columns = 2, MaxWidth = 660, HorizontalAlignment = HorizontalAlignment.Center };
        var items = _mode == "code"
     ? new[]
     {
  ("\uE8A1", "Explique la structure de ce projet", "Vue d'ensemble des dossiers et du rôle de chaque fichier"),
  ("\uEBE8", "Trouve et corrige le bug", "Décris le problème : l'IA cherche et propose un correctif"),
  ("\uE70B", "Ajoute un README", "Installation, utilisation et structure du projet"),
  ("\uE9D9", "Lance les tests", "Exécute la suite de tests et analyse les échecs"),
     }
     : new[]
     {
  ("\uE8FD", "Fais l'inventaire de ce dossier", "Liste et résumé des fichiers présents"),
  ("\uE70B", "Rédige une fiche de révision en Markdown", "Titres, définitions et points clés"),
  ("\uE8A5", "Résume les fichiers texte du dossier", "Une synthèse claire de chaque document"),
  ("\uE787", "Crée un planning de révisions", "Un tableau semaine par semaine"),
     };
        foreach (var (icon, title, sub) in items)
        {
            var card = new Button
            {
                Style = (Style)FindResource("ChipBtn"),
                Margin = new Thickness(5),
                Padding = new Thickness(14, 12, 14, 12),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Top,
                Background = R("Panel"),
            };
            var dp = new DockPanel();
            var ic = new TextBlock { Text = icon, Style = (Style)FindResource("Icon"), FontSize = 16, Foreground = R("Accent"), Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(ic, Dock.Left);
            dp.Children.Add(ic);
            var tx = new StackPanel();
            tx.Children.Add(new TextBlock { Text = title, Foreground = R("Text"), FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
            tx.Children.Add(new TextBlock { Text = sub, Foreground = R("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            dp.Children.Add(tx);
            card.Content = dp;
            card.Click += (s, e) => { Input.Text = title; Input.CaretIndex = title.Length; Input.Focus(); };
            grid.Children.Add(card);
        }
        sp.Children.Add(grid);
        Transcript.Children.Add(sp);
        FadeIn(sp);
    }

    static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s[1..];

    async Task RefreshUsageAsync()
    {
        try
 {
     var j = await _api.GetJsonAsync("/user/usage");
     var budget = j?["chatBudget"];
            double? used = budget?["usedPercent"] is JsonValue u && u.TryGetValue(out double d) ? d : null;
     var reset = budget?["resetAt"]?.ToString();
     // Le budget du chat est un pourcentage (plafond quotidien) : on n'affiche pas un « X requêtes sur Y »
     // tiré d'une autre limite (ex. transcription audio), qui n'a rien à voir avec les messages.
            var lines = new List<string>();
     if (reset != null) lines.Add("Réinitialisation " + FsApi.FormatDate(reset));
     var exhausted = (j?["rateLimits"] as JsonArray ?? new JsonArray())
         .Where(l => l?["remaining"] is JsonValue r && r.TryGetValue(out long rem) && rem <= 0 && l["limit"] is JsonValue lv && lv.TryGetValue(out long lim) && lim > 0)
         .Select(l => UI.SettingsWindow.RateLimitName(l!["type"]?.ToString(), l["bucket"]?.ToString()))
  .ToList();
     if (exhausted.Count > 0) lines.Add("Limite atteinte : " + string.Join(", ", exhausted));
     if (used is double pct)
     {
         UsageCard.Visibility = Visibility.Visible;
  UsageBar.Value = Math.Clamp(pct, 0, 100);
         UsageBar.Foreground = pct >= 90 ? R("Err") : pct >= 70 ? R("Warn") : R("Accent");
         UsagePct.Text = $"{pct:0} %";
         UsagePct.Foreground = pct >= 90 ? R("Err") : R("Text");
         UsageText.Text = string.Join("\n", lines);
         UsageText.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
  UsageCard.ToolTip = "Budget quotidien du chat : part utilisée aujourd'hui. Clic : détail dans Paramètres > Usage.";
            }
     else UsageCard.Visibility = Visibility.Collapsed;
        }
 catch { UsageCard.Visibility = Visibility.Collapsed; }
    }

    void SetBusy(bool busy)
    {
        SendIcon.Text = busy ? "\uE71A" : "\uE74A";
        SendIcon.Foreground = busy ? R("Bg") : Brushes.White;
        SendBtn.Background = busy ? R("Text") : R("Accent");
        SendBtn.ToolTip = busy ? "Arrêter (Échap)" : "Envoyer (Entrée)";
        FolderBtn.IsEnabled = AgentBtn.IsEnabled = NewBtn.IsEnabled = ModeWork.IsEnabled = ModeCode.IsEnabled = LogoutBtn.IsEnabled
            = SettingsBtn.IsEnabled = AccountBtn.IsEnabled = ExtBtn.IsEnabled = SessionMenuBtn.IsEnabled = !busy;
    }
}

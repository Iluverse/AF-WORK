using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFWork.Api;
using AFWork.Core;
using AFWork.UI;

namespace AFWork;

/// <summary>Barre de titre intégrée, recherche, panneau des modifications, suggestions « / », bandeau et reprise après quota.</summary>
public partial class MainWindow
{
    bool _sidebarOpen = true;
    bool _panelOpen;
    string _search = "";
    CancellationTokenSource _waitQuota;

    void WireChrome()
    {
        MinBtn.Click += (s, e) => WindowState = WindowState.Minimized;
        MaxBtn.Click += (s, e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        CloseBtn.Click += (s, e) => Close();
        StateChanged += (s, e) =>
            {
     MaxIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
     MaxBtn.ToolTip = WindowState == WindowState.Maximized ? "Restaurer" : "Agrandir";
     // en plein écran, Windows déborde de quelques pixels : on compense
     Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
         };
        TitleBar.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) MaxBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };

        SidebarBtn.Click += (s, e) => ToggleSidebar();
        ChangesBtn.Click += (s, e) => TogglePanel(!_panelOpen);
        ClosePanelBtn.Click += (s, e) => TogglePanel(false);
        OpenFolderBtn.Click += (s, e) =>
        {
            var ws = _current?.Workspace ?? _cfg.LastWorkspace;
            if (Directory.Exists(ws)) try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + ws + "\"") { UseShellExecute = true }); } catch { }
        };
        SessionMenuBtn.Click += (s, e) => SessionMenu();
        ToBottomBtn.Click += (s, e) => Scroller.ScrollToEnd();
        Scroller.ScrollChanged += (s, e) =>
                   ToBottomBtn.Visibility = Scroller.ScrollableHeight - Scroller.VerticalOffset > 400 ? Visibility.Visible : Visibility.Collapsed;

        SearchBox.TextChanged += (s, e) =>
        {
            _search = SearchBox.Text.Trim();
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderSessions();
        };
        SearchBox.KeyDown += (s, e) => { if (e.Key == Key.Escape) { SearchBox.Clear(); Input.Focus(); } };

        Input.TextChanged += (s, e) => { UpdateSlash(); CharCount.Text = Input.Text.Length > 400 ? $"{Input.Text.Length:N0} car." : ""; };
        Input.GotKeyboardFocus += (s, e) => Composer.BorderBrush = R("Muted");
        Input.LostKeyboardFocus += (s, e) => Composer.BorderBrush = R("Line");
    }

    // ================================================================ barre latérale et panneau
    void ToggleSidebar()
    {
        _sidebarOpen = !_sidebarOpen;
        SideCol.Width = new GridLength(_sidebarOpen ? 272 : 0);
        Sidebar.Visibility = _sidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        TitleSideCol.Width = new GridLength(_sidebarOpen ? 272 : 200);
        TitleSide.Visibility = _sidebarOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    void TogglePanel(bool open)
    {
        _panelOpen = open;
        PanelCol.Width = new GridLength(open ? Math.Min(460, Math.Max(340, ActualWidth * 0.32)) : 0);
        ChangesPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) ShowPanelTab(_panelTab);
    }

    /// <summary>Fichiers modifiés pendant la session, avec leur diff (comme le panneau de Claude Desktop).</summary>
    void RenderChanges()
    {
        var edits = (_current?.Entries ?? new List<Entry>())
     .Where(e => e.Kind == "tool" && e.Tool is "edit_file" or "write_file" && e.Status == "done")
     .ToList();
        var byFile = edits.GroupBy(e => FileOf(e.Label)).ToList();
        int add = 0, del = 0;
        foreach (var e in edits) { var c = LineDiff.Count(e.Diff); add += c.Added; del += c.Removed; }
        ChangesText.Text = byFile.Count == 0 ? "Modifications" : $"{byFile.Count} fichier{(byFile.Count > 1 ? "s" : "")}";
        ChangesSub.Text = byFile.Count == 0 ? "Aucun fichier modifié dans cette session." : $"{byFile.Count} fichier(s) · +{add} −{del} lignes";
        if (!_panelOpen || _panelTab != "changes") return;
        ChangesList.Children.Clear();
        foreach (var g in byFile)
        {
            int a = 0, d = 0;
            foreach (var e in g) { var c = LineDiff.Count(e.Diff); a += c.Added; d += c.Removed; }
            var head = new DockPanel { Margin = new Thickness(2, 2, 2, 6) };
            var counts = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            counts.Inlines.Add(new System.Windows.Documents.Run($"+{a} ") { Foreground = R("Ok") });
            counts.Inlines.Add(new System.Windows.Documents.Run($"−{d}") { Foreground = R("Err") });
            DockPanel.SetDock(counts, Dock.Right);
            head.Children.Add(counts);
            head.Children.Add(new TextBlock { Text = "\uE8A5", Style = (Style)FindResource("Icon"), FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(0, 0, 8, 0) });
            head.Children.Add(new TextBlock { Text = g.Key, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = g.Key });
            var body = new StackPanel();
            foreach (var e in g) body.Children.Add(Cards.DiffView(e.Diff, 260));
            var exp = new Expander { Header = head, Content = body, IsExpanded = byFile.Count <= 4, Foreground = R("Text"), Margin = new Thickness(0, 0, 0, 2) };
            ChangesList.Children.Add(new Border
            {
                Background = R("Panel"),
                BorderBrush = R("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Child = exp,
            });
        }
        if (byFile.Count == 0)
            ChangesList.Children.Add(new TextBlock { Text = "Les fichiers créés ou modifiés par l'IA apparaîtront ici, avec leur diff.", Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6), FontSize = 13 });
    }

    static string FileOf(string label)
    {
        var l = label ?? "";
        foreach (var p in new[] { "Modifie ", "Écrit " }) if (l.StartsWith(p)) return l[p.Length..];
        return l;
    }

    void SessionMenu()
    {
        if (_current == null) return;
        var menu = new ContextMenu { PlacementTarget = SessionMenuBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Item("\uE8AC", "Renommer", () => Rename()));
        menu.Items.Add(Item("\uE8C8", "Copier la conversation (Markdown)", CopyTranscript));
        menu.Items.Add(Item("\uEDE1", "Exporter en Markdown…", () => ExportSession("md")));
        menu.Items.Add(Item("\uE749", "Exporter en page web / PDF…", () => ExportSession("html")));
        menu.Items.Add(Item("\uE777", "Annuler des modifications…", () => { TogglePanel(true); TabRestore.IsChecked = true; }));
        if (_current.ChatId != null) menu.Items.Add(Item("\uE8C6", "Compacter le contexte", async () => await CompactAsync()));
        menu.Items.Add(Item("\uE838", "Ouvrir le dossier de travail", () => OpenFolderBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        menu.Items.Add(new Separator());
        var del = Item("\uE74D", "Supprimer la session", () => DeleteCurrent());
        del.Foreground = R("Err");
        menu.Items.Add(del);
        menu.IsOpen = true;
    }

    MenuItem Item(string icon, string text, Action act)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = icon, Style = (Style)FindResource("Icon"), FontSize = 13, Width = 24, Foreground = R("Muted") });
        sp.Children.Add(new TextBlock { Text = text });
        var mi = new MenuItem { Header = sp };
        mi.Click += (s, e) => act();
        return mi;
    }

    void CopyTranscript()
    {
        if (_current == null) return;
        var sb = new System.Text.StringBuilder($"# {_current.Title}\n\n");
        foreach (var e in _current.Entries)
        {
            switch (e.Kind)
            {
                case "user": sb.Append("**Toi :** ").AppendLine(e.Text).AppendLine(); break;
                case "ai": sb.AppendLine(e.Text).AppendLine(); break;
                case "tool": sb.Append("> ").Append(e.Status == "done" ? "✓ " : "✗ ").AppendLine(e.Label).AppendLine(); break;
                case "error": sb.Append("> Erreur : ").AppendLine(e.Text).AppendLine(); break;
            }
        }
        try { Clipboard.SetText(sb.ToString()); Toast("Conversation copiée"); } catch { }
    }

    // ================================================================ toast
    void Toast(string text)
    {
        ToastText.Text = text;
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150))));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2200))));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2500))));
        ToastBox.BeginAnimation(OpacityProperty, a);
    }

    void FadeIn(UIElement el)
    {
        el.Opacity = 0;
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    // ================================================================ commandes « / »
    void UpdateSlash()
    {
        var t = Input.Text;
        SlashList.Children.Clear();
        if (!t.StartsWith('/') || t.Contains(' ') || t.Contains('\n')) { SlashPopup.Visibility = Visibility.Collapsed; return; }
        var q = t[1..];
        var cmds = _plugins.Commands.Where(c => c.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
        if (cmds.Count == 0) { SlashPopup.Visibility = Visibility.Collapsed; return; }
        foreach (var c in cmds)
        {
            var b = new Button { Style = (Style)FindResource("SideBtn"), Padding = new Thickness(10, 6, 10, 6) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = "/" + c.Name, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
            sp.Children.Add(new TextBlock { Text = c.Description, Foreground = R("Muted"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 });
            sp.Children.Add(new TextBlock { Text = "  · " + c.Plugin, Foreground = R("Muted"), FontSize = 11.5 });
            b.Content = sp;
            var name = c.Name;
            b.Click += (s, e) => { Input.Text = "/" + name + " "; Input.CaretIndex = Input.Text.Length; Input.Focus(); };
            SlashList.Children.Add(b);
        }
        SlashPopup.Visibility = Visibility.Visible;
    }

    // ================================================================ bandeau
    void ShowBanner(string text, string tone = "warn", params (string Label, Action Act)[] actions)
    {
        BannerText.Text = text;
        Banner.Background = R(tone == "err" ? "ErrSoft" : tone == "info" ? "Subtle" : "WarnSoft");
        Banner.BorderBrush = R(tone == "err" ? "Err" : tone == "info" ? "Line" : "Warn");
        BannerActions.Children.Clear();
        foreach (var (label, act) in actions)
        {
            var b = new Button { Content = label, Style = (Style)FindResource("ChipBtn"), Margin = new Thickness(6, 0, 0, 0), Background = R("Panel") };
            b.Click += (s, e) => act();
            BannerActions.Children.Add(b);
        }
        if (Banner.Visibility != Visibility.Visible) { Banner.Visibility = Visibility.Visible; FadeIn(Banner); }
    }

    void HideBanner() => Banner.Visibility = Visibility.Collapsed;

    // ================================================================ reprise automatique après quota
    /// <summary>Vrai si le message d'erreur correspond à un quota ou une limite atteinte.</summary>
    public static bool IsQuotaError(string message) =>
        message != null && (message.Contains("Quota ou limite atteinte") || message.Contains("(429)") || message.Contains("(402)")
     || message.Contains("RATE_LIMIT", StringComparison.OrdinalIgnoreCase) || message.Contains("BUDGET", StringComparison.OrdinalIgnoreCase));

    /// <summary>Date de réinitialisation du quota (d'après /user/usage), ou null si inconnue.</summary>
    async Task<DateTimeOffset?> QuotaResetAsync()
    {
        try
        {
            var j = await _api.GetJsonAsync("/user/usage");
            var dates = new List<DateTimeOffset>();
            void Add(JsonNode n)
            {
                if (n?["resetAt"]?.ToString() is { } s && DateTimeOffset.TryParse(s, out var d) && d > DateTimeOffset.Now) dates.Add(d);
            }
            Add(j?["chatBudget"]);
            if (j?["rateLimits"] is JsonArray arr)
                foreach (var l in arr)
                    if (l?["remaining"] is JsonValue v && v.TryGetValue(out double r) && r <= 0) Add(l);
            return dates.Count > 0 ? dates.Max() : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Met la tâche en pause jusqu'à la réinitialisation du quota du compte, puis la relance avec « continue ».
    /// Les quotas de France Student sont par personne : AF-WORK ne bascule pas sur un autre compte pour les contourner.
    /// </summary>
    async Task WaitForQuotaAsync(Session s)
    {
        var reset = await QuotaResetAsync() ?? DateTimeOffset.Now.AddMinutes(15);
        if (reset - DateTimeOffset.Now > TimeSpan.FromHours(30)) reset = DateTimeOffset.Now.AddHours(30);
        _waitQuota?.Cancel();
        var cts = _waitQuota = new CancellationTokenSource();
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var left = reset - DateTimeOffset.Now;
                if (left <= TimeSpan.Zero) break;
                ShowBanner($"Quota atteint. Reprise automatique de « {Short(s.Title, 40)} » à {reset.ToLocalTime():HH:mm} (dans {Human(left)}).", "warn",
                    ("Reprendre maintenant", () => { reset = DateTimeOffset.Now; cts.Cancel(); }
                ),
                    ("Annuler", () => { cts.Cancel(); _waitQuota = null; }
                ));
                try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, Math.Max(1, left.TotalSeconds))), cts.Token); } catch (TaskCanceledException) { }
            }
        }
        finally { HideBanner(); }
        if (_waitQuota != cts) return; // annulé par l'utilisateur
        _waitQuota = null;
        if (Busy || AppRoot.Visibility != Visibility.Visible) return;
        if (_current != s) OpenSession(s);
        Toast("Reprise de la tâche");
        Input.Text = "continue";
        await SendOrStopAsync();
    }

    static string Short(string s, int n) => s == null ? "" : s.Length > n ? s[..n] + "…" : s;

    static string Human(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00}" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{Math.Max(1, (int)t.TotalSeconds)} s";
}

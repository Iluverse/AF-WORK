using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AFWork.Api;
using AFWork.Core;
using AFWork.UI;
using Microsoft.Win32;
using IOPath = System.IO.Path;

namespace AFWork;

/// <summary>
/// Fonctions avancées : pièces jointes, mentions @fichier, bibliothèque de prompts, recherche web,
/// jauge de contexte et compactage, points de restauration, Git, terminal, avertissements, tray.
/// </summary>
public partial class MainWindow
{
    readonly List<string> _attachments = new();
    List<string> _fileIndex;
    string _fileIndexRoot;
    DateTime _fileIndexTime;
    bool _webOnce;

    void WireFeatures()
    {
        AttachBtn.Click += (s, e) => PickAttachments();
        PromptsBtn.Click += (s, e) => PromptMenu();
        WebBtn.Click += (s, e) => { _webOnce = !_webOnce; RenderWeb(); };
        MicBtn.Click += (s, e) => StartDictation();
        ContextBtn.Click += (s, e) => ContextMenuOpen();
        ProjectBtn.Click += (s, e) => ProjectMenu();
        StatsBtn.Click += (s, e) => OpenSettings("usage");
 UsageCard.Cursor = System.Windows.Input.Cursors.Hand;
 UsageCard.MouseLeftButtonUp += (s, e) => OpenSettings("usage");
        SearchBox.TextChanged += async (s, e) => await ServerSearchAsync(SearchBox.Text.Trim());

        Composer.DragOver += (s, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            Composer.BorderBrush = R("Accent");
            e.Handled = true;
        };
        Composer.DragLeave += (s, e) => Composer.BorderBrush = R("Line");
        Composer.Drop += (s, e) =>
        {
            Composer.BorderBrush = R("Line");
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddAttachments(files);
        };
        Input.PreviewKeyDown += (s, e) =>
        {
            // Ctrl+V d'une image : enregistrée en PNG temporaire puis jointe
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Clipboard.ContainsImage())
            {
                e.Handled = true;
                PasteImage();
            }
            else if (e.Key == Key.Tab && MentionPopup.Visibility == Visibility.Visible && MentionList.Children.Count > 0)
            {
                e.Handled = true;
                (MentionList.Children[0] as Button)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else if (e.Key == Key.Escape && (MentionPopup.Visibility == Visibility.Visible || SlashPopup.Visibility == Visibility.Visible))
            {
                e.Handled = true;
                MentionPopup.Visibility = SlashPopup.Visibility = Visibility.Collapsed;
            }
        };
        Input.TextChanged += (s, e) => UpdateMentions();

        TabChanges.Checked += (s, e) => ShowPanelTab("changes");
        TabGit.Checked += (s, e) => ShowPanelTab("git");
        TabTerm.Checked += (s, e) => ShowPanelTab("term");
        TabRestore.Checked += (s, e) => ShowPanelTab("restore");
        TermInput.KeyDown += async (s, e) => { if (e.Key == Key.Enter) await RunTerminalAsync(); };

        RenderWeb();
        SetupTray();
        try { Checkpoints.Prune(_cfg.CheckpointDays); } catch { }
    }

    Agent.Options FullOptions() => new(
        _cfg.MaxSteps, _cfg.CommandTimeout, _cfg.WebSearch || _webOnce, _cfg.CustomInstructions, _cfg.BypassOutside,
            _cfg.AllowedCommands, _mcp, _plugins, _cfg.ProtectedDirs, _cfg.ConfirmDeletes, _cfg.InjectionWarnings,
                null, _cfg.ProjectId, _cfg.IsolatedCommands);

    // ================================================================ recherche web
    void RenderWeb()
    {
        bool on = _cfg.WebSearch || _webOnce;
        WebIcon.Foreground = on ? R("Accent") : R("Muted");
        WebBtn.Background = on ? R("AccentSoft") : Brushes.Transparent;
        WebBtn.ToolTip = _cfg.WebSearch ? "Recherche web : toujours active (Paramètres)" : on ? "Recherche web activée pour le prochain message" : "Activer la recherche web pour le prochain message";
    }

    // ================================================================ pièces jointes
    void PickAttachments()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Joindre des fichiers",
            Multiselect = true,
            Filter = "Fichiers pris en charge|*.pdf;*.png;*.jpg;*.jpeg;*.gif;*.webp;*.txt;*.md;*.csv;*.json;*.docx;*.xlsx;*.pptx;*.py;*.cs;*.js;*.ts;*.html;*.xml;*.log|Tous les fichiers|*.*",
        };
        if (dlg.ShowDialog(this) == true) AddAttachments(dlg.FileNames);
    }

    void AddAttachments(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            if (Directory.Exists(f)) { Toast("Les dossiers ne peuvent pas être joints"); continue; }
            if (!File.Exists(f) || _attachments.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
            if (new FileInfo(f).Length > 25 * 1024 * 1024) { Toast($"{IOPath.GetFileName(f)} dépasse 25 Mo"); continue; }
            if (_attachments.Count >= 10) { Toast("10 pièces jointes au maximum"); break; }
            _attachments.Add(f);
        }
        RenderAttachments();
        Input.Focus();
    }

    void PasteImage()
    {
        try
        {
            var img = Clipboard.GetImage();
            if (img == null) return;
            var path = IOPath.Combine(IOPath.GetTempPath(), $"af-work-capture-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            using (var fs = File.Create(path))
            {
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                enc.Save(fs);
            }
            AddAttachments(new[] { path });
        }
        catch (Exception e) { Toast("Image du presse-papiers illisible : " + e.Message); }
    }

    void RenderAttachments()
    {
        AttachList.Children.Clear();
        AttachList.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var f in _attachments.ToList())
        {
            var ext = IOPath.GetExtension(f).ToLowerInvariant();
            bool isImg = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp";
            var chip = new Border { Background = R("Subtle"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 5, 4, 5), Margin = new Thickness(0, 0, 6, 6) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (isImg)
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit(); bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bmp.DecodePixelHeight = 56; bmp.UriSource = new Uri(f); bmp.EndInit();
                    sp.Children.Add(new Border { CornerRadius = new CornerRadius(5), ClipToBounds = true, Margin = new Thickness(0, 0, 8, 0), Child = new Image { Source = bmp, Height = 28, MaxWidth = 48, Stretch = Stretch.UniformToFill } });
                }
                catch { }
            }
            else sp.Children.Add(new TextBlock { Text = ext == ".pdf" ? "\uEA90" : "\uE8A5", Style = (Style)FindResource("Icon"), Foreground = R("Accent"), Margin = new Thickness(0, 0, 8, 0) });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = IOPath.GetFileName(f), FontSize = 12.5, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = Size(new FileInfo(f).Length), FontSize = 11, Foreground = R("Muted") });
            sp.Children.Add(info);
            var x = new Button { Style = (Style)FindResource("IconBtn"), Width = 24, Height = 24, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Retirer" };
            x.Content = new TextBlock { Text = "\uE711", Style = (Style)FindResource("Icon"), FontSize = 10 };
            var file = f;
            x.Click += (s, e) => { _attachments.Remove(file); RenderAttachments(); };
            sp.Children.Add(x);
            chip.Child = sp;
            chip.ToolTip = f;
            AttachList.Children.Add(chip);
        }
    }

    static string Size(long n) => n < 1024 ? $"{n} o" : n < 1024 * 1024 ? $"{n / 1024.0:0.#} Ko" : $"{n / 1048576.0:0.#} Mo";

    /// <summary>Envoie les pièces jointes en attente. Renvoie leurs identifiants (et les vide).</summary>
    async Task<(List<string> Ids, List<string> Names)> UploadAttachmentsAsync()
    {
        var ids = new List<string>();
        var names = new List<string>();
        foreach (var f in _attachments.ToList())
        {
            Toast($"Envoi de {IOPath.GetFileName(f)}…");
            ids.Add(await _api.UploadAsync(f));
            names.Add(IOPath.GetFileName(f));
        }
        _attachments.Clear();
        RenderAttachments();
        return (ids, names);
    }

    // ================================================================ mentions @fichier
    List<string> FileIndex(string root)
    {
        if (_fileIndex != null && _fileIndexRoot == root && DateTime.Now - _fileIndexTime < TimeSpan.FromSeconds(30)) return _fileIndex;
        var list = new List<string>();
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "node_modules", ".git", ".vs", "bin", "obj", ".venv", "venv", "__pycache__", ".next", "target", ".idea", "dist", "build" };
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0 && list.Count < 5000)
        {
            var d = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(d)) { list.Add(f[(root.Length + 1)..].Replace('\\', '/')); if (list.Count >= 5000) break; }
                foreach (var sd in Directory.EnumerateDirectories(d)) if (!skip.Contains(IOPath.GetFileName(sd))) stack.Push(sd);
            }
            catch { }
        }
        _fileIndex = list.OrderBy(x => x.Count(c => c == '/')).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        _fileIndexRoot = root;
        _fileIndexTime = DateTime.Now;
        return _fileIndex;
    }

    void UpdateMentions()
    {
        MentionList.Children.Clear();
        var ws = _current?.Workspace ?? _cfg.LastWorkspace;
        int caret = Input.CaretIndex;
        var before = Input.Text[..Math.Min(caret, Input.Text.Length)];
        var m = System.Text.RegularExpressions.Regex.Match(before, @"(?:^|\s)@([^\s@]*)$");
        if (!m.Success || string.IsNullOrEmpty(ws) || !Directory.Exists(ws)) { MentionPopup.Visibility = Visibility.Collapsed; return; }
        var q = m.Groups[1].Value.Replace('\\', '/');
        var hits = FileIndex(ws)
            .Select(f => (f, score: q.Length == 0 ? 1 : IOPath.GetFileName(f).StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 3 : f.Contains(q, StringComparison.OrdinalIgnoreCase) ? 2 : 0))
            .Where(x => x.score > 0).OrderByDescending(x => x.score).Take(8).Select(x => x.f).ToList();
        if (hits.Count == 0) { MentionPopup.Visibility = Visibility.Collapsed; return; }
        foreach (var h in hits)
        {
            var b = new Button { Style = (Style)FindResource("SideBtn"), Padding = new Thickness(10, 5, 10, 5) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = "\uE8A5", Style = (Style)FindResource("Icon"), FontSize = 12, Foreground = R("Accent"), Margin = new Thickness(0, 0, 8, 0) });
            sp.Children.Add(new TextBlock { Text = IOPath.GetFileName(h), FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 8, 0) });
            sp.Children.Add(new TextBlock { Text = h, Foreground = R("Muted"), FontSize = 12, FontFamily = (FontFamily)FindResource("MonoFont"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 });
            b.Content = sp;
            var path = h;
            int start = m.Groups[1].Index;
            b.Click += (s, e) =>
            {
                var rest = Input.Text[Math.Min(caret, Input.Text.Length)..];
                Input.Text = Input.Text[..start] + path + " " + rest;
                Input.CaretIndex = start + path.Length + 1;
                MentionPopup.Visibility = Visibility.Collapsed;
                Input.Focus();
            };
            MentionList.Children.Add(b);
        }
        MentionPopup.Visibility = Visibility.Visible;
    }

    /// <summary>Ajoute au message la liste des fichiers mentionnés avec @ (l'IA les lit elle-même avec read_file).</summary>
    string ExpandMentions(string text, string ws)
    {
        if (string.IsNullOrEmpty(ws)) return text;
        var found = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"(?:^|\s)@([^\s@]+)"))
        {
            var rel = m.Groups[1].Value.TrimEnd('.', ',', ';', ':', ')');
            try
            {
                var full = IOPath.GetFullPath(IOPath.Combine(ws, rel.Replace('/', '\\')));
                if (full.StartsWith(ws, StringComparison.OrdinalIgnoreCase) && (File.Exists(full) || Directory.Exists(full)) && !found.Contains(rel)) found.Add(rel);
            }
            catch { }
        }
        if (found.Count == 0) return text;
        return text + "\n\n[Fichiers mentionnés par l'utilisateur — lis-les avant de répondre : " + string.Join(", ", found) + "]";
    }

    // ================================================================ bibliothèque de prompts
    void PromptMenu()
    {
        var menu = new ContextMenu { PlacementTarget = PromptsBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, MaxHeight = 520 };
        menu.Items.Add(new MenuItem { Header = "BIBLIOTHÈQUE DE PROMPTS", Style = (Style)FindResource("MenuHeaderItem") });
        var list = _cfg.Prompts.Where(p => p.Mode == null || p.Mode == _mode).ToList();
        foreach (var p in list)
        {
            var header = new StackPanel { MaxWidth = 360 };
            header.Children.Add(new TextBlock { Text = p.Title, FontWeight = FontWeights.SemiBold });
            header.Children.Add(new TextBlock { Text = p.Text.Replace("\n", " "), Foreground = R("Muted"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            var mi = new MenuItem { Header = header };
            var prompt = p;
            mi.Click += (s, e) => { Input.Text = prompt.Text; Input.CaretIndex = Input.Text.Length; Input.Focus(); };
            var cm = new ContextMenu();
            var del = new MenuItem { Header = "Supprimer ce prompt", Foreground = R("Err") };
            del.Click += (s, e) => { _cfg.Prompts.Remove(prompt); _cfg.Save(); Toast("Prompt supprimé"); };
            cm.Items.Add(del);
            mi.ContextMenu = cm;
            menu.Items.Add(mi);
        }
        if (list.Count == 0) menu.Items.Add(new MenuItem { Header = new TextBlock { Text = "Aucun prompt pour ce mode.", Foreground = R("Muted") }, IsEnabled = false });
        menu.Items.Add(new Separator());
        var save = Item("\uE74E", "Enregistrer le texte actuel comme prompt…", SavePrompt);
        save.IsEnabled = Input.Text.Trim().Length > 0;
        menu.Items.Add(save);
        menu.IsOpen = true;
    }

    void SavePrompt()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        var box = new TextBox { Text = text.Length > 40 ? text[..40] : text, Style = S("Field"), Margin = new Thickness(0, 0, 0, 10) };
        var both = new CheckBox { Content = new TextBlock { Text = "Disponible en Work et en Code" }, Margin = new Thickness(0, 0, 0, 12) };
        var ok = new Button { Content = "Enregistrer", Style = S("PrimaryBtn"), IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = "Titre du prompt", Margin = new Thickness(0, 0, 0, 6) });
        sp.Children.Add(box); sp.Children.Add(both); sp.Children.Add(ok);
        var w = Dialog("Enregistrer le prompt", sp, 420);
        ok.Click += (s, e) => w.DialogResult = true;
        w.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() != true || box.Text.Trim().Length == 0) return;
        _cfg.Prompts.Add(new Prompt { Title = box.Text.Trim(), Text = text, Mode = both.IsChecked == true ? null : _mode });
        _cfg.Save();
        Toast("Prompt enregistré");
    }

    Window Dialog(string title, UIElement content, double width)
    {
        var w = new Window
        {
            Title = title,
            Content = content,
            Owner = this,
            Width = width,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = R("Panel"),
            Foreground = R("Text"),
            FontFamily = FontFamily,
        };
        w.SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(w);
        return w;
    }

    // ================================================================ dictée
    void StartDictation()
    {
        // Windows 10/11 : la dictée système (Win+H) écrit directement dans le champ qui a le focus
        Input.Focus();
        try
        {
            Keys.Send(0x5B, 0x48); // Win + H
            Toast("Dictée Windows : parle, puis Échap pour arrêter");
        }
        catch { Toast("Dictée indisponible : utilise Windows + H"); }
    }

    static class Keys
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        public static void Send(byte mod, byte key)
        {
            keybd_event(mod, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, 2, UIntPtr.Zero);
            keybd_event(mod, 0, 2, UIntPtr.Zero);
        }
    }

    // ================================================================ contexte
    async Task RefreshContextAsync()
    {
        if (_current?.ChatId == null) { ContextBtn.Visibility = Visibility.Collapsed; return; }
        try
        {
            var j = await _api.GetJsonAsync($"/chats/{_current.ChatId}/context");
            double pct = j?["usagePercent"] is JsonValue v && v.TryGetValue(out double d) ? d : -1;
            long used = j?["usedTokens"] is JsonValue u && u.TryGetValue(out long ul) ? ul : 0;
            long win = j?["contextWindow"] is JsonValue w && w.TryGetValue(out long wl) ? wl : 0;
            ContextBtn.Visibility = Visibility.Visible;
            DrawArc(pct < 0 ? 0 : pct);
            ContextArc.Stroke = pct >= 85 ? R("Err") : pct >= 60 ? R("Warn") : R("Accent");
            var cats = (j?["categories"] as JsonArray)?.Where(c => c?["tokens"] is JsonValue t && t.TryGetValue(out long n) && n > 0)
         .Select(c => $"{CatName(c["key"]?.ToString())} : {Tokens((long)c["tokens"])}") ?? Enumerable.Empty<string>();
            ContextBtn.ToolTip = (pct >= 0 ? $"Contexte utilisé : {pct:0.#} % ({Tokens(used)} / {Tokens(win)})" : $"Contexte : {Tokens(used)} tokens")
         + (cats.Any() ? "\n" + string.Join("\n", cats) : "") + "\nClic : options (compacter…)";
            ContextBtn.Tag = pct;
        }
        catch { ContextBtn.Visibility = Visibility.Collapsed; }
    }

    static string CatName(string k) => k switch
    {
        "system_prompt" => "Prompt système",
        "tools" => "Outils",
        "rules" => "Instructions",
        "skills" => "Skills",
        "mcp" => "MCP",
        "conversation" => "Conversation",
        _ => k,
    };

    static string Tokens(long n) => n >= 1_000_000 ? $"{n / 1_000_000.0:0.#} M" : n >= 1000 ? $"{n / 1000.0:0.#} k" : n.ToString();

    void DrawArc(double pct)
    {
        pct = Math.Clamp(pct, 0, 99.9);
        double r = 9.5, cx = 11, cy = 11, a = pct / 100 * 2 * Math.PI;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a));
        var fig = new PathFigure { StartPoint = start };
        fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, pct > 50, SweepDirection.Clockwise, true));
        ContextArc.Data = pct <= 0.5 ? null : new PathGeometry(new[] { fig });
    }

    void ContextMenuOpen()
    {
        if (_current?.ChatId == null) return;
        var menu = new ContextMenu { PlacementTarget = ContextBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = ContextBtn.ToolTip?.ToString()?.Split('\n')[0] ?? "Contexte", Style = (Style)FindResource("MenuHeaderItem") });
        menu.Items.Add(Item("\uE8C6", "Compacter la conversation (résumé de l'historique)", async () => await CompactAsync()));
        menu.Items.Add(Item("\uE72C", "Actualiser", async () => await RefreshContextAsync()));
        menu.IsOpen = true;
    }

    async Task CompactAsync()
    {
        if (Busy || _current?.ChatId == null) return;
        try
        {
            Toast("Compactage en cours…");
            await _api.PostJsonAsync($"/chats/{_current.ChatId}/context");
            Notice("Conversation compactée : l'historique a été résumé, les prochains messages repartent de ce résumé.");
            _store.Save(_current);
            await RefreshContextAsync();
        }
        catch (ApiException e) when (e.Status == 422) { Toast("Ce modèle ne permet pas le compactage"); }
        catch (ApiException e) when (e.Status == 409) { Toast("Impossible pendant une génération"); }
        catch (Exception e) { Toast("Compactage impossible : " + e.Message); }
    }

    // ================================================================ panneau de droite
    string _panelTab = "changes";

    void ShowPanelTab(string tab)
    {
        _panelTab = tab;
        ChangesScroll.Visibility = tab == "changes" ? Visibility.Visible : Visibility.Collapsed;
        GitScroll.Visibility = tab == "git" ? Visibility.Visible : Visibility.Collapsed;
        TermPanel.Visibility = tab == "term" ? Visibility.Visible : Visibility.Collapsed;
        RestoreScroll.Visibility = tab == "restore" ? Visibility.Visible : Visibility.Collapsed;
        switch (tab)
        {
            case "changes": RenderChanges(); break;
            case "git": _ = RenderGitAsync(); break;
            case "term": ChangesSub.Text = "Terminal PowerShell dans le dossier de travail. Les commandes tapées ici ne passent pas par l'IA."; TermInput.Focus(); break;
            case "restore": RenderRestore(); break;
        }
    }

    // ---------------- points de restauration
    void RenderRestore()
    {
        RestoreList.Children.Clear();
        if (_current == null) { ChangesSub.Text = ""; return; }
        var cps = Checkpoints.ForSession(_current.Id);
        ChangesSub.Text = cps.Count == 0
            ? "Aucun point de restauration : il en est créé un à chaque tâche qui modifie des fichiers."
            : "Annule les modifications de fichiers faites par une tâche (les commandes exécutées ne sont pas annulées).";
        foreach (var cp in cps)
        {
            var card = new Border { Background = R("Panel"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 10, 10), Margin = new Thickness(0, 0, 0, 8), Opacity = cp.Restored ? 0.6 : 1 };
            var sp = new StackPanel();
            var head = new DockPanel();
            var btn = new Button { Content = cp.Restored ? "Annulé" : "Annuler", Style = S(cp.Restored ? "ChipBtn" : "PrimaryBtn"), IsEnabled = !cp.Restored && !Busy, Padding = new Thickness(10, 4, 10, 4) };
            DockPanel.SetDock(btn, Dock.Right);
            head.Children.Add(btn);
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = cp.Label, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            t.Children.Add(new TextBlock { Text = $"{cp.Created:dd/MM HH:mm} · {cp.Files.Count} fichier(s)", Foreground = R("Muted"), FontSize = 11.5 });
            head.Children.Add(t);
            sp.Children.Add(head);
            foreach (var f in cp.Files.Take(8))
                sp.Children.Add(new TextBlock { Text = (f.Existed ? "↺ " : "✕ ") + Rel(f.Path), FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11.5, Foreground = R("Muted"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.Existed ? "Sera restauré" : "Créé par la tâche : sera supprimé" });
            if (cp.Files.Count > 8) sp.Children.Add(new TextBlock { Text = $"… et {cp.Files.Count - 8} autre(s)", Foreground = R("Muted"), FontSize = 11.5 });
            var c = cp;
            btn.Click += (s, e) => RestoreCheckpoint(c);
            card.Child = sp;
            RestoreList.Children.Add(card);
        }
    }

    string Rel(string full)
    {
        var ws = _current?.Workspace;
        return ws != null && full.StartsWith(ws + "\\", StringComparison.OrdinalIgnoreCase) ? full[(ws.Length + 1)..].Replace('\\', '/') : full;
    }

    void RestoreCheckpoint(Checkpoint cp)
    {
        if (Busy) return;
        var later = Checkpoints.ForSession(cp.SessionId).Where(x => x.Created > cp.Created && !x.Restored).ToList();
        var msg = $"Remettre {cp.Files.Count} fichier(s) dans leur état d'avant la tâche « {cp.Label} » ?";
        if (later.Count > 0) msg += $"\n\n{later.Count} tâche(s) plus récente(s) seront aussi annulées, pour rester cohérent.";
        msg += "\n\nLes fichiers créés par ces tâches seront supprimés.";
        if (MessageBox.Show(this, msg, "AF-WORK — Annuler", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int restored = 0, deleted = 0;
        var errors = new List<string>();
        // du plus récent au plus ancien
        foreach (var c in later.OrderByDescending(x => x.Created).Append(cp))
        {
            var r = Checkpoints.Restore(c);
            restored += r.Restored; deleted += r.Deleted; errors.AddRange(r.Errors);
        }
        var note = $"Modifications annulées : {restored} fichier(s) restauré(s)" + (deleted > 0 ? $", {deleted} supprimé(s)" : "") + ".";
        Notice(note + (errors.Count > 0 ? " Erreurs : " + string.Join(" ; ", errors.Take(3)) : ""));
        if (_current?.ChatId != null) _pendingNote = "[Note AF-WORK : l'utilisateur a annulé les modifications de fichiers de la tâche « " + cp.Label + " » et des suivantes ; relis les fichiers avant de les modifier à nouveau.]\n\n";
        if (_current != null) _store.Save(_current);
        ChangeLog.Write(_current, "restore", cp.Label, errors.Count == 0 ? "ok" : "partiel");
        RenderRestore();
        RenderChanges();
        Toast(note);
    }

    string _pendingNote;

    // ---------------- Git
    async Task RenderGitAsync()
    {
        GitPanel.Children.Clear();
        var ws = _current?.Workspace ?? _cfg.LastWorkspace;
        if (string.IsNullOrEmpty(ws) || !Directory.Exists(ws)) { ChangesSub.Text = "Choisis un dossier de travail."; return; }
        var (code, branch) = await Git(ws, "rev-parse --abbrev-ref HEAD");
        if (code != 0)
        {
            ChangesSub.Text = code == -1 ? "Git n'est pas installé (winget install Git.Git)." : "Ce dossier n'est pas un dépôt Git.";
            if (code != -1)
            {
                var init = new Button { Content = "Initialiser un dépôt Git ici", Style = S("PrimaryBtn"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4) };
                init.Click += async (s, e) => { await Git(ws, "init"); await RenderGitAsync(); };
                GitPanel.Children.Add(init);
            }
            return;
        }
        var (_, status) = await Git(ws, "status --porcelain=v1");
        var lines = status.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        ChangesSub.Text = $"Branche {branch.Trim()} · {lines.Length} fichier(s) modifié(s)";

        var actions = new WrapPanel { Margin = new Thickness(2, 0, 0, 8) };
        var commit = new Button { Content = "Commit…", Style = S("PrimaryBtn"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6), IsEnabled = lines.Length > 0 && !Busy };
        commit.Click += async (s, e) => await CommitAsync(ws);
        var branchBtn = new Button { Content = "Nouvelle branche…", Style = S("ChipBtn"), Margin = new Thickness(0, 0, 6, 6) };
        branchBtn.Click += async (s, e) => await NewBranchAsync(ws);
        var refresh = new Button { Content = "Actualiser", Style = S("ChipBtn"), Margin = new Thickness(0, 0, 6, 6) };
        refresh.Click += async (s, e) => await RenderGitAsync();
        actions.Children.Add(commit); actions.Children.Add(branchBtn); actions.Children.Add(refresh);
        GitPanel.Children.Add(actions);

        foreach (var l in lines.Take(200))
        {
            if (l.Length < 4) continue;
            var st = l[..2].Trim();
            var file = l[3..].Trim().Trim('"');
            if (file.Contains(" -> ")) file = file[(file.IndexOf(" -> ") + 4)..];
            var head = new DockPanel();
            var badge = new TextBlock
            {
                Text = st == "??" ? "nouveau" : st.Contains('D') ? "supprimé" : st.Contains('A') ? "ajouté" : "modifié",
                Foreground = R(st == "??" || st.Contains('A') ? "Ok" : st.Contains('D') ? "Err" : "Warn"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(badge, Dock.Right);
            head.Children.Add(badge);
            head.Children.Add(new TextBlock { Text = file, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = file });
            var body = new StackPanel();
            var exp = new Expander { Header = head, Content = body, Foreground = R("Text") };
            var f = file;
            bool untracked = st == "??";
            exp.Expanded += async (s, e) =>
            {
                if (body.Children.Count > 0) return;
                var (_, diff) = untracked ? await Git(ws, $"diff --no-index -- NUL \"{f}\"") : await Git(ws, $"diff HEAD -- \"{f}\"");
                body.Children.Add(Cards.DiffView(ParseGitDiff(diff), 300));
            };
            GitPanel.Children.Add(new Border { Background = R("Panel"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 6), Child = exp });
        }
        var (_, log) = await Git(ws, "log -5 --pretty=format:%h  %s  (%cr)");
        if (!string.IsNullOrWhiteSpace(log))
        {
            GitPanel.Children.Add(new TextBlock { Text = "Derniers commits", FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 12, 0, 4) });
            GitPanel.Children.Add(new TextBlock { Text = log.Trim(), FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11.5, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 0) });
        }
    }

    static List<string> ParseGitDiff(string diff)
    {
        var list = new List<string>();
        foreach (var raw in diff.Replace("\r", "").Split('\n'))
        {
            if (raw.StartsWith("diff ") || raw.StartsWith("index ") || raw.StartsWith("--- ") || raw.StartsWith("+++ ") || raw.StartsWith("new file") || raw.StartsWith("deleted file")) continue;
            if (raw.StartsWith("@@")) { list.Add("@" + raw); continue; }
            if (raw.Length == 0) continue;
            list.Add(raw[0] is '+' or '-' or ' ' ? raw : " " + raw);
            if (list.Count > 600) { list.Add("@… diff tronqué"); break; }
        }
        if (list.Count == 0) list.Add("@(aucune différence textuelle)");
        return list;
    }

    async Task CommitAsync(string ws)
    {
        var (_, stat) = await Git(ws, "status --short");
        var box = new TextBox { Style = S("Field"), Height = 90, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        var gen = new Button { Content = "Proposer un message", Style = S("ChipBtn"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        var ok = new Button { Content = "Commit de tous les fichiers", Style = S("PrimaryBtn"), IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = "Message du commit", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        sp.Children.Add(box);
        sp.Children.Add(gen);
        sp.Children.Add(new TextBlock { Text = stat.Trim(), FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11.5, Foreground = R("Muted"), MaxHeight = 140, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        sp.Children.Add(ok);
        var w = Dialog("Commit", sp, 520);
        gen.Click += (s, e) => box.Text = SuggestCommitMessage();
        ok.Click += (s, e) => { if (box.Text.Trim().Length > 0) w.DialogResult = true; };
        w.Loaded += (s, e) => { box.Text = SuggestCommitMessage(); box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() != true) return;
        var msgFile = IOPath.Combine(IOPath.GetTempPath(), "af-work-commit.txt");
        File.WriteAllText(msgFile, box.Text.Trim(), new UTF8Encoding(false));
        await Git(ws, "add -A");
        var (code, outp) = await Git(ws, $"commit -F \"{msgFile}\"");
        try { File.Delete(msgFile); } catch { }
        Toast(code == 0 ? "Commit créé" : "Commit impossible");
        if (code != 0) MessageBox.Show(this, outp, "AF-WORK — Git");
        await RenderGitAsync();
    }

    /// <summary>Message de commit déduit de la dernière demande et des fichiers modifiés par l'IA (sans appel au modèle).</summary>
    string SuggestCommitMessage()
    {
        var lastUser = _current?.Entries.LastOrDefault(e => e.Kind == "user")?.Text?.Split('\n')[0]?.Trim() ?? "Mise à jour";
        if (lastUser.Length > 70) lastUser = lastUser[..68] + "…";
        var files = _current?.Entries.Where(e => e.Kind == "tool" && e.Tool is "edit_file" or "write_file" && e.Status == "done").Select(e => FileOf(e.Label)).Distinct().Take(12).ToList() ?? new();
        return char.ToUpper(lastUser[0]) + lastUser[1..] + (files.Count > 0 ? "\n\n" + string.Join("\n", files.Select(f => "- " + f)) : "");
    }

    async Task NewBranchAsync(string ws)
    {
        var suggested = "af-work/" + System.Text.RegularExpressions.Regex.Replace((_current?.Title ?? "session").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (suggested.Length > 50) suggested = suggested[..50].TrimEnd('-');
        var box = new TextBox { Text = suggested, Style = S("Field"), Margin = new Thickness(0, 0, 0, 12), FontFamily = (FontFamily)FindResource("MonoFont") };
        var ok = new Button { Content = "Créer et basculer", Style = S("PrimaryBtn"), IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = "Nom de la branche", Margin = new Thickness(0, 0, 0, 6) });
        sp.Children.Add(box); sp.Children.Add(ok);
        var w = Dialog("Nouvelle branche", sp, 440);
        ok.Click += (s, e) => w.DialogResult = true;
        if (w.ShowDialog() != true || string.IsNullOrWhiteSpace(box.Text)) return;
        var name = System.Text.RegularExpressions.Regex.Replace(box.Text.Trim(), @"[\s~^:?*\[\\]+", "-");
        var (code, outp) = await Git(ws, $"switch -c \"{name}\"");
        if (code != 0) MessageBox.Show(this, outp, "AF-WORK — Git");
        await RenderGitAsync();
    }

    static async Task<(int Code, string Output)> Git(string ws, string args)
    {
        try
        {
            var psi = new ProcessStartInfo("git", args)
            {
                WorkingDirectory = ws,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(30000)) { try { p.Kill(true); } catch { } return (1, "délai dépassé"); }
            await Task.WhenAll(o, e);
            return (p.ExitCode, (o.Result + (p.ExitCode != 0 ? e.Result : "")).TrimEnd());
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, "git introuvable"); }
    }

    // ---------------- terminal
    readonly List<string> _termHistory = new();
    int _termIdx;

    async Task RunTerminalAsync()
    {
        var cmd = TermInput.Text.Trim();
        if (cmd.Length == 0) return;
        var ws = _current?.Workspace ?? _cfg.LastWorkspace;
        if (string.IsNullOrEmpty(ws) || !Directory.Exists(ws)) { TermOutput.AppendText("Choisis d'abord un dossier de travail.\n"); return; }
        _termHistory.Add(cmd);
        _termIdx = _termHistory.Count;
        TermInput.Clear();
        TermInput.IsEnabled = false;
        TermOutput.AppendText($"PS {IOPath.GetFileName(ws)}> {cmd}\n");
        try
        {
            var runner = new ToolRunner(ws, allowOutside: true, defaultTimeout: 300);
            var p = runner.Prepare("run_command", new JsonObject { ["command"] = cmd });
            var (o, _) = await runner.ExecuteAsync(p, CancellationToken.None);
            TermOutput.AppendText(o + "\n\n");
        }
        catch (Exception e) { TermOutput.AppendText("Erreur : " + e.Message + "\n\n"); }
        finally
        {
            TermInput.IsEnabled = true;
            TermInput.Focus();
            TermOutput.ScrollToEnd();
            if (TermOutput.Text.Length > 200_000) TermOutput.Text = TermOutput.Text[^150_000..];
        }
    }

    // ================================================================ avertissements de sécurité
    public void Warn(string message)
    {
        Add(Cards.Warning(message));
        _current?.Entries.Add(new Entry { Kind = "warn", Text = message });
        if (!IsActive) Notify("Avertissement de sécurité", message);
    }

    // ================================================================ zone de notification (tray)
    System.Windows.Forms.NotifyIcon _tray;
    bool _quitting;

    void SetupTray()
    {
        if (_demo) return;
        try
        {
            var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/af-work.ico"))?.Stream;
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = iconStream != null ? new System.Drawing.Icon(iconStream) : System.Drawing.SystemIcons.Application,
                Text = "AF-WORK",
                Visible = true,
            };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Ouvrir AF-WORK", null, (s, e) => ShowFromTray());
            menu.Items.Add("Nouvelle session", null, (s, e) => { ShowFromTray(); if (!Busy) { _current = null; RenderSessions(); ShowWelcome(); } });
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Quitter", null, (s, e) => { _quitting = true; Close(); });
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => ShowFromTray();
            _tray.BalloonTipClicked += (s, e) => ShowFromTray();
            Closing += (s, e) =>
            {
                // une tâche en cours continue en arrière-plan si la fenêtre est fermée
                if (!_quitting && _cfg.MinimizeToTray && Busy)
                {
                    e.Cancel = true;
                    Hide();
                    Notify("AF-WORK continue en arrière-plan", "La tâche en cours se poursuit. Double-clique sur l'icône pour revenir.");
                }
            };
            Closed += (s, e) => { _tray.Visible = false; _tray.Dispose(); };
        }
        catch { }
    }

    void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void Notify(string title, string text)
    {
        if (!_cfg.WindowsNotifications || _tray == null) return;
        try { _tray.ShowBalloonTip(5000, title, text.Length > 240 ? text[..238] + "…" : text, System.Windows.Forms.ToolTipIcon.None); } catch { }
    }

    // ================================================================ mises à jour
    bool _updateChecked;

    async Task CheckUpdatesAsync()
    {
        if (_updateChecked || !_cfg.CheckUpdates || string.IsNullOrWhiteSpace(_cfg.UpdateRepo)) return;
        _updateChecked = true;
        try
        {
            var r = await Updater.CheckAsync(_cfg.UpdateRepo);
            if (r == null) return;
            ShowBanner($"AF-WORK {r.Tag} est disponible (tu as la {Updater.Current.ToString(3)}).", "info",
         ("Installer", async () =>
         {
             if (Busy) { Toast("Attends la fin de la tâche en cours"); return; }
             try
             {
                 var path = await Updater.DownloadAsync(r, new Progress<double>(p => BannerText.Text = $"Téléchargement de {r.Tag}… {p:P0}"));
                 Updater.RunInstaller(path);
                 _quitting = true;
                 Close();
             }
             catch (Exception ex) { Toast("Mise à jour impossible : " + ex.Message); HideBanner(); }
         }
            ),
         ("Notes", () => { if (r.PageUrl != null) try { Process.Start(new ProcessStartInfo(r.PageUrl) { UseShellExecute = true }); } catch { } }
            ),
         ("Plus tard", HideBanner));
        }
        catch { }
    }

    // ================================================================ export
    void ExportSession(string format)
    {
        if (_current == null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Exporter la conversation",
            FileName = System.Text.RegularExpressions.Regex.Replace(_current.Title, @"[\\/:*?""<>|]+", "_") + (format == "html" ? ".html" : ".md"),
            Filter = format == "html" ? "Page web (imprimable en PDF)|*.html" : "Markdown|*.md",
        };
        if (dlg.ShowDialog(this) != true) return;
        var md = TranscriptMarkdown();
        if (format == "html")
        {
            File.WriteAllText(dlg.FileName, HtmlExport.Build(_current.Title, _current.Entries), new UTF8Encoding(false));
            Toast("Exporté — ouvre le fichier et imprime-le en PDF si besoin");
            try { Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true }); } catch { }
        }
        else
        {
            File.WriteAllText(dlg.FileName, md, new UTF8Encoding(false));
            Toast("Conversation exportée");
        }
    }

    string TranscriptMarkdown()
    {
        var sb = new StringBuilder($"# {_current.Title}\n\n");
        sb.AppendLine($"*{_current.Updated:dd/MM/yyyy HH:mm} — dossier {_current.Workspace}*\n");
        foreach (var e in _current.Entries)
        {
            switch (e.Kind)
            {
                case "user":
                    sb.Append("**Toi :** ").AppendLine(e.Text);
                    if (e.Attachments is { Count: > 0 }) sb.AppendLine("Pièces jointes : " + string.Join(", ", e.Attachments));
                    sb.AppendLine();
                    break;
                case "ai": sb.AppendLine(e.Text).AppendLine(); break;
                case "tool":
                    sb.Append("> ").Append(e.Status == "done" ? "✓ " : "✗ ").AppendLine(e.Label);
                    if (e.Diff is { Count: > 0 }) sb.AppendLine().AppendLine("```diff").AppendLine(string.Join("\n", e.Diff.Where(d => !d.StartsWith('@')))).AppendLine("```");
                    sb.AppendLine();
                    break;
                case "error": sb.Append("> **Erreur :** ").AppendLine(e.Text).AppendLine(); break;
                case "warn": sb.Append("> **Avertissement :** ").AppendLine(e.Text).AppendLine(); break;
            }
        }
        return sb.ToString();
    }
}

/// <summary>Export HTML autonome (imprimable en PDF depuis le navigateur).</summary>
static class HtmlExport
{
    static string E(string s) => System.Net.WebUtility.HtmlEncode(s ?? "");

    public static string Build(string title, List<Entry> entries)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"fr\"><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title><style>");
        sb.Append("body{font:15px/1.6 'Segoe UI',sans-serif;max-width:820px;margin:40px auto;padding:0 20px;color:#1d1830}");
        sb.Append("h1{color:#5b21b6}.u{background:#ede9fe;border-radius:14px;padding:10px 16px;margin:20px 0 10px 80px;white-space:pre-wrap}");
        sb.Append(".a{white-space:pre-wrap;margin:10px 0}.t{border:1px solid #ddd6fe;border-radius:10px;padding:6px 12px;margin:6px 0;font-size:13px;color:#4c1d95}");
        sb.Append(".e{border:1px solid #f87171;background:#fef2f2;border-radius:10px;padding:8px 12px}.w{border:1px solid #f59e0b;background:#fffbeb;border-radius:10px;padding:8px 12px}");
        sb.Append("pre{background:#f5f3ff;border-radius:8px;padding:10px;overflow:auto;font:12.5px Consolas,monospace}.p{color:#15803d}.m{color:#b91c1c}");
        sb.Append("@media print{body{margin:0}}</style><h1>").Append(E(title)).Append("</h1>");
        foreach (var e in entries)
        {
            switch (e.Kind)
            {
                case "user": sb.Append("<div class=u>").Append(E(e.Text)).Append("</div>"); break;
                case "ai": sb.Append("<div class=a>").Append(E(e.Text)).Append("</div>"); break;
                case "tool":
                    sb.Append("<div class=t>").Append(e.Status == "done" ? "✓ " : "✗ ").Append(E(e.Label));
                    if (e.Diff is { Count: > 0 })
                    {
                        sb.Append("<pre>");
                        foreach (var d in e.Diff.Where(d => !d.StartsWith('@')))
                            sb.Append(d.StartsWith('+') ? "<span class=p>" : d.StartsWith('-') ? "<span class=m>" : "<span>").Append(E(d)).Append("</span>\n");
                        sb.Append("</pre>");
                    }
                    sb.Append("</div>");
                    break;
                case "error": sb.Append("<div class=e>").Append(E(e.Text)).Append("</div>"); break;
                case "warn": sb.Append("<div class=w>").Append(E(e.Text)).Append("</div>"); break;
            }
        }
        return sb.Append("</html>").ToString();
    }
}

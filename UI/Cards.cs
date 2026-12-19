using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using AFWork.Core;

namespace AFWork.UI;

/// <summary>Éléments visuels de la conversation.</summary>
public static class Cards
{
    static Brush R(string key) => (Brush)Application.Current.Resources[key];
    static Style S(string key) => (Style)Application.Current.Resources[key];
    static readonly FontFamily Mono = new("Cascadia Mono, Cascadia Code, Consolas");

    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>Logo AF-WORK (icône de l'application) à la taille demandée.</summary>
    public static Image Logo(double size) => new()
    {
        Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/af-work-256.png")),
        Width = size,
        Height = size,
        SnapsToDevicePixels = true,
    };

    /// <summary>Message de l'utilisateur : bulle à droite.</summary>
    public static UIElement User(string text, IList<string> attachments = null)
    {
        var tb = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = R("Text"),
            FontSize = 14.5,
            Padding = new Thickness(0),
        };
        UIElement content = tb;
        if (attachments is { Count: > 0 })
        {
            var sp = new StackPanel();
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var a in attachments)
            {
                var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 2) };
                chip.Children.Add(new TextBlock { Text = "\uE723", FontFamily = IconFont, FontSize = 12, Foreground = R("CodeFg"), Margin = new Thickness(0, 1, 5, 0) });
                chip.Children.Add(new TextBlock { Text = a, FontSize = 12.5, Foreground = R("CodeFg") });
                wrap.Children.Add(chip);
            }
            sp.Children.Add(wrap);
            sp.Children.Add(tb);
            content = sp;
        }
        return new Border
        {
            Background = R("Bubble"),
            CornerRadius = new CornerRadius(18, 18, 6, 18),
            Padding = new Thickness(16, 10, 16, 10),
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 620,
            Margin = new Thickness(80, 26, 0, 12),
            Child = content,
        };
    }

    public static UIElement Warning(string text)
    {
        var dp = new DockPanel();
        var ic = new TextBlock { Text = "\uE7BA", FontFamily = IconFont, FontSize = 15, Foreground = R("Warn"), Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);
        dp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = R("Text") });
        return new Border { Background = R("WarnSoft"), BorderBrush = R("Warn"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 6, 0, 6), Child = dp };
    }

    /// <summary>Réponse de l'IA : texte pleine largeur, avec la petite étoile en marge.</summary>
    public static UIElement Ai(string markdown)
    {
        var r = Markdown.Render(markdown);
        r.Margin = new Thickness(-5, 0, -5, 0);
        return Gutter(r);
    }

    static UIElement Gutter(UIElement content)
    {
        var g = new Grid { Margin = new Thickness(-34, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var star = Logo(20);
        star.Margin = new Thickness(2, 1, 0, 0);
        star.VerticalAlignment = VerticalAlignment.Top;
        star.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(star);
        Grid.SetColumn((FrameworkElement)content, 1);
        g.Children.Add(content);
        return g;
    }
    public static TextBlock Streaming() => new()
    {
        TextWrapping = TextWrapping.Wrap,
        FontSize = 14.5,
        LineHeight = 23,
        Foreground = R("Text"),
        Margin = new Thickness(0, 8, 0, 8),
    };
    public static UIElement Error(string text)
    {
        var dp = new DockPanel();
        var ic = new TextBlock { Text = "\uE783", FontFamily = IconFont, FontSize = 15, Foreground = R("Err"), Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);
        dp.Children.Add(new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = R("Text"),
            FontSize = 13.5,
        });
        return new Border
        {
            Background = R("ErrSoft"),
            BorderBrush = R("Err"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 8, 0, 8),
            Child = dp,
        };
    }

    public static UIElement Notice(string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 6) };
        sp.Children.Add(new TextBlock { Text = "\uE946", FontFamily = IconFont, FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(0, 1, 8, 0) });
        sp.Children.Add(new TextBlock { Text = text, Foreground = R("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        return sp;
    }

    /// <summary>Indicateur « réflexion » : étoile qui tourne et trois points qui pulsent.</summary>
    public static UIElement Thinking()
    {
        var star = Logo(20);
        star.RenderTransformOrigin = new Point(0.5, 0.5);
        var rot = new RotateTransform();
        star.RenderTransform = rot;
        rot.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-30, 12, 0, 12) };
        sp.Children.Add(star);
        sp.Children.Add(new TextBlock { Text = "Réflexion", Foreground = R("Muted"), Margin = new Thickness(13, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 13.5 });
        for (int i = 0; i < 3; i++)
        {
            var dot = new TextBlock { Text = ".", Foreground = R("Muted"), FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.2 };
            var a = new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(450))
            {
                AutoReverse = true,
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(i * 180),
            };
            dot.BeginAnimation(UIElement.OpacityProperty, a);
            sp.Children.Add(dot);
        }
        return sp;
    }
    public static UIElement DiffView(List<string> diff, int maxHeight = 360)
    {
        var tb = new TextBlock { FontFamily = Mono, FontSize = 12.5, Padding = new Thickness(0, 6, 0, 6) };
        bool firstLine = true;
        foreach (var l in diff ?? new List<string>())
        {
            if (!firstLine) tb.Inlines.Add(new LineBreak());
            firstLine = false;
            char op = l.Length > 0 ? l[0] : ' ';
            var text = l.Length > 0 ? l[1..] : "";
            var run = new Run((op == '@' ? "  " : op + " ") + text);
            if (op == '+') { run.Background = R("OkSoft"); run.Foreground = R("Ok"); }
            else if (op == '-') { run.Background = R("ErrSoft"); run.Foreground = R("Err"); }
            else if (op == '@') { run.Foreground = R("Muted"); }
            tb.Inlines.Add(run);
        }
        return new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(10, 0, 10, 0), Child = tb },
            MaxHeight = maxHeight,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = R("CodeBg"),
        };
    }

    public static UIElement Output(string text, int maxHeight = 300) => new ScrollViewer
    {
        MaxHeight = maxHeight,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Background = R("CodeBg"),
        Content = new TextBox
        {
            Text = text ?? "",
            IsReadOnly = true,
            FontFamily = Mono,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = R("Text"),
            Padding = new Thickness(10, 8, 10, 8),
        },
    };
}

/// <summary>Carte d'un appel d'outil : en-tête repliable, aperçu (diff / commande), barre d'autorisation, résultat.</summary>
public sealed class ToolCard
{
    static Brush R(string key) => (Brush)Application.Current.Resources[key];
    static Style S(string key) => (Style)Application.Current.Resources[key];

    public readonly Border Root;
    readonly Ellipse _dot;
    readonly TextBlock _tag;
    readonly StackPanel _body;
    readonly UIElement _preview;
    UIElement _output;
    bool _open;
    public Entry Entry { get; }

    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    TextBlock _chevron;

    public ToolCard(Entry entry, PreparedCall call)
    {
        Entry = entry;
        _dot = new Ellipse { Width = 7, Height = 7, Fill = R("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        _tag = new TextBlock { Foreground = R("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        _chevron = new TextBlock { Text = "\uE76C", FontFamily = IconFont, FontSize = 10, Foreground = R("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };

        bool isMcp = entry.Tool == "run_command" && (entry.Label ?? "").StartsWith("MCP");
        bool isSkill = entry.Tool == "run_command" && (entry.Label ?? "").StartsWith("Skill");
        var iconBox = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Background = R("Subtle"),
            Child = new TextBlock
            {
                Text = isMcp ? "\uEA86" : isSkill ? "\uE82D" : Icon(entry.Tool),
                FontFamily = IconFont,
                FontSize = 13,
                Foreground = R(entry.Tool is "edit_file" or "write_file" ? "Accent" : "Text"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var verb = new TextBlock { Text = Verb(entry.Tool, isMcp, isSkill), FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
        var label = new TextBlock
        {
            Text = Detail(entry.Tool, entry.Label, isMcp, isSkill),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = R("Muted"),
            FontSize = 12.5,
        };
        if ((entry.Tool == "run_command" && !isMcp && !isSkill) || entry.Tool is "read_file" or "edit_file" or "write_file" or "list_directory")
            label.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        var (add, del) = LineDiff.Count(entry.Diff);
        var counts = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(8, 0, 0, 0), FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        if (add > 0) counts.Inlines.Add(new Run($"+{add} ") { Foreground = R("Ok") });
        if (del > 0) counts.Inlines.Add(new Run($"−{del}") { Foreground = R("Err") });

        var head = new DockPanel { Margin = new Thickness(8, 7, 12, 7), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
        DockPanel.SetDock(iconBox, Dock.Left);
        DockPanel.SetDock(verb, Dock.Left);
        DockPanel.SetDock(_chevron, Dock.Right);
        DockPanel.SetDock(_dot, Dock.Right);
        DockPanel.SetDock(_tag, Dock.Right);
        DockPanel.SetDock(counts, Dock.Right);
        head.Children.Add(iconBox);
        head.Children.Add(verb);
        head.Children.Add(_chevron);
        head.Children.Add(_dot);
        head.Children.Add(_tag);
        head.Children.Add(counts);
        head.Children.Add(label);
        head.MouseLeftButtonUp += (s, e) => Toggle(!_open);

        _body = new StackPanel { Visibility = Visibility.Collapsed };
        if (entry.Diff is { Count: > 0 }) _preview = Cards.DiffView(entry.Diff);
        else if (entry.Tool == "run_command" && call != null && !isMcp && !isSkill) _preview = Cards.Output("PS> " + call.Command, 160);
        if (_preview != null) { _body.Children.Add(new Border { Height = 1, Background = R("Line") }); _body.Children.Add(_preview); }
        if (!string.IsNullOrEmpty(entry.Output)) SetOutput(entry.Output);

        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(_body);
        Root = new Border
        {
            Background = R("Panel"),
            BorderBrush = R("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 3, 0, 3),
            Child = stack,
            ClipToBounds = true,
        };
        SetStatus(entry.Status ?? "running");
    }

    static string Icon(string tool) => tool switch
    {
        "list_directory" => "\uE8B7",
        "read_file" => "\uE8A5",
        "search_files" => "\uE721",
        "edit_file" => "\uE70F",
        "write_file" => "\uE8E5",
        "run_command" => "\uE756",
        _ => "\uE946",
    };

    static string Verb(string tool, bool mcp, bool skill) => mcp ? "MCP" : skill ? "Skill" : tool switch
    {
        "list_directory" => "Liste",
        "read_file" => "Lit",
        "search_files" => "Cherche",
        "edit_file" => "Modifie",
        "write_file" => "Écrit",
        "run_command" => "Exécute",
        _ => tool,
    };

    static string Detail(string tool, string label, bool mcp, bool skill)
    {
        var l = label ?? "";
        if (mcp) return l.StartsWith("MCP : ") ? l[6..] : l.StartsWith("MCP ") ? l[4..] : l;
        if (skill) return l.StartsWith("Skill : ") ? l[8..] : l;
        foreach (var p in new[] { "Liste ", "Lit ", "Cherche ", "Modifie ", "Écrit " }) if (l.StartsWith(p)) return l[p.Length..];
        return l;
    }
    public void Toggle(bool open)
    {
        _open = open;
        _body.Visibility = open && _body.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetStatus(string status)
    {
        Entry.Status = status;
        (_dot.Fill, _tag.Text) = status switch
        {
            "pending" => (R("Accent"), "en attente"),
            "running" => (R("Accent"), "en cours…"),
            "done" => (R("Ok"), ""),
            "denied" => (R("Err"), "refusé"),
            _ => (R("Err"), "erreur"),
        };
        Root.BorderBrush = status == "pending" ? R("Accent") : R("Line");
        _dot.Visibility = status == "done" ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetOutput(string output)
    {
        Entry.Output = output;
        if (_output != null) _body.Children.Remove(_output);
        if (string.IsNullOrEmpty(output)) return;
        var sep = new Border { Height = 1, Background = R("Line") };
        var view = Cards.Output(output);
        var sp = new StackPanel();
        sp.Children.Add(sep);
        sp.Children.Add(view);
        _output = sp;
        _body.Children.Add(_output);
        if (_open) _body.Visibility = Visibility.Visible;
    }

    /// <summary>Affiche la barre d'autorisation et attend la décision de l'utilisateur.</summary>
    public Task<bool> AskAsync(string reason, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>();
        SetStatus("pending");
        Toggle(true);
        var bar = new DockPanel { Background = R("AccentSoft"), Margin = new Thickness(0) };
        var no = new Button { Content = "Refuser", Style = S("GhostBtn"), Margin = new Thickness(0, 0, 6, 0) };
        var yes = new Button { Content = "Autoriser", Style = S("PrimaryBtn") };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 10, 8) };
        btns.Children.Add(no);
        btns.Children.Add(yes);
        DockPanel.SetDock(btns, Dock.Right);
        bar.Children.Add(btns);
        var msg = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 8, 8, 8) };
        if (!string.IsNullOrEmpty(reason)) msg.Inlines.Add(new Run(reason + " ") { Foreground = R("Err"), FontWeight = FontWeights.SemiBold });
        msg.Inlines.Add(new Run(Entry.Tool == "run_command" ? "Exécuter cette commande ?" : "Appliquer cette modification ?"));
        bar.Children.Add(msg);
        _body.Children.Add(bar);

        void Done(bool v)
        {
            _body.Children.Remove(bar);
            tcs.TrySetResult(v);
        }
        yes.Click += (s, e) => Done(true);
        no.Click += (s, e) => Done(false);
        var reg = ct.Register(() => Application.Current.Dispatcher.Invoke(() => Done(false)));
        tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        yes.Loaded += (s, e) => yes.Focus();
        return tcs.Task;
    }
}

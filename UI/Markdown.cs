using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AFWork.UI;

/// <summary>Rendu Markdown léger vers un FlowDocument WPF (titres, listes, code, citations, liens, gras, italique).</summary>
public static class Markdown
{
    static Brush R(string key) => (Brush)Application.Current.Resources[key];
    static readonly FontFamily Mono = new("Cascadia Mono, Cascadia Code, Consolas");
    static readonly FontFamily Serif = new("Segoe UI Variable Display, Segoe UI");

    public static RichTextBox Render(string md)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14.5,
            Foreground = R("Text"),
            LineHeight = 22,
        };
        foreach (var b in Blocks(md ?? "")) doc.Blocks.Add(b);
        var rtb = new RichTextBox
        {
            Document = doc,
            IsReadOnly = true,
            IsDocumentEnabled = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(-5, 0, -5, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            FocusVisualStyle = null,
        };
        // laisser la molette au ScrollViewer parent
        rtb.PreviewMouseWheel += (s, e) =>
        {
            e.Handled = true;
            var parent = VisualTreeHelper.GetParent(rtb) as UIElement;
            parent?.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = rtb });
        };
        return rtb;
    }

    static IEnumerable<Block> Blocks(string src)
    {
        var lines = src.Replace("\r", "").Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            var l = lines[i];
            var fence = Regex.Match(l, @"^\s*(```|~~~)\s*([\w#+.-]*)");
            if (fence.Success)
            {
                var buf = new List<string>();
                i++;
                while (i < lines.Length && !Regex.IsMatch(lines[i], @"^\s*(```|~~~)\s*$")) buf.Add(lines[i++]);
                i++;
                yield return CodeBlock(string.Join("\n", buf), fence.Groups[2].Value);
                continue;
            }
            var h = Regex.Match(l, @"^(#{1,6})\s+(.*?)\s*#*\s*$");
            if (h.Success)
            {
                int lvl = h.Groups[1].Length;
                var p = new Paragraph { Margin = new Thickness(0, 14, 0, 6), FontFamily = Serif, FontWeight = FontWeights.SemiBold, Foreground = R("CodeFg"), FontSize = lvl switch { 1 => 22, 2 => 19, 3 => 17, _ => 15.5 } };
                AddInlines(p.Inlines, h.Groups[2].Value);
                yield return p;
                i++; continue;
            }
            if (Regex.IsMatch(l, @"^\s*([-*_])(\s*\1){2,}\s*$"))
            {
                yield return new BlockUIContainer(new Border { Height = 1, Background = R("Line"), Margin = new Thickness(0, 10, 0, 10) });
                i++; continue;
            }
            if (Regex.IsMatch(l, @"^\s*>"))
            {
                var buf = new List<string>();
                while (i < lines.Length && Regex.IsMatch(lines[i], @"^\s*>")) buf.Add(Regex.Replace(lines[i++], @"^\s*>\s?", ""));
                var sec = new Section { BorderBrush = R("Line"), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0), Foreground = R("Muted"), Margin = new Thickness(0, 0, 0, 10) };
                foreach (var b in Blocks(string.Join("\n", buf))) sec.Blocks.Add(b);
                yield return sec;
                continue;
            }
            if (IsTableRow(l) && i + 1 < lines.Length && Regex.IsMatch(lines[i + 1], @"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$"))
            {
                var rows = new List<string[]> { Cells(l) };
                i += 2;
                while (i < lines.Length && IsTableRow(lines[i])) rows.Add(Cells(lines[i++]));
                yield return Table(rows);
                continue;
            }
            var li = Regex.Match(l, @"^(\s*)([-*+]|\d+[.)])\s+(.*)");
            if (li.Success)
            {
                bool ordered = char.IsDigit(li.Groups[2].Value[0]);
                var list = new List
                {
                    MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    Margin = new Thickness(0, 0, 0, 10),
                    Padding = new Thickness(22, 0, 0, 0),
                };
                if (ordered && int.TryParse(Regex.Match(li.Groups[2].Value, @"\d+").Value, out var startAt) && startAt > 1) list.StartIndex = startAt;
                int baseIndent = li.Groups[1].Value.Length;
                while (i < lines.Length)
                {
                    var m = Regex.Match(lines[i], @"^(\s*)([-*+]|\d+[.)])\s+(.*)");
                    if (!m.Success) break;
                    int ind = m.Groups[1].Value.Length;
                    var text = m.Groups[3].Value;
                    var cb = Regex.Match(text, @"^\[([ xX])\]\s+(.*)");
                    if (cb.Success) text = (cb.Groups[1].Value == " " ? "☐ " : "☑ ") + cb.Groups[2].Value;
                    var para = new Paragraph { Margin = new Thickness(ind > baseIndent ? 18 : 0, 2, 0, 2) };
                    AddInlines(para.Inlines, text);
                    list.ListItems.Add(new ListItem(para));
                    i++;
                    while (i < lines.Length && lines[i].Trim().Length > 0 && Regex.IsMatch(lines[i], @"^\s{2,}\S") && !Regex.IsMatch(lines[i], @"^\s*([-*+]|\d+[.)])\s+"))
                    {
                        para.Inlines.Add(new LineBreak());
                        AddInlines(para.Inlines, lines[i++].Trim());
                    }
                }
                yield return list;
                continue;
            }
            if (l.Trim().Length == 0) { i++; continue; }

            var pb = new List<string>();
            while (i < lines.Length && lines[i].Trim().Length > 0 &&
            !Regex.IsMatch(lines[i], @"^\s*(```|~~~|#{1,6}\s|>|([-*+]|\d+[.)])\s+)") &&
            !(IsTableRow(lines[i]) && pb.Count == 0))
                pb.Add(lines[i++]);
            if (pb.Count == 0) pb.Add(lines[i++]);
            var para2 = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
            for (int k = 0; k < pb.Count; k++)
            {
                if (k > 0) para2.Inlines.Add(new LineBreak());
                AddInlines(para2.Inlines, pb[k]);
            }
            yield return para2;
        }
    }

    static bool IsTableRow(string l) => Regex.IsMatch(l, @"^\s*\|.*\|\s*$");
    static string[] Cells(string l) => l.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();

    static Block Table(List<string[]> rows)
    {
        int cols = rows.Max(r => r.Length);
        var t = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 12), BorderBrush = R("Line"), BorderThickness = new Thickness(1, 1, 0, 0) };
        for (int c = 0; c < cols; c++) t.Columns.Add(new TableColumn());
        var g = new TableRowGroup();
        for (int r = 0; r < rows.Count; r++)
        {
            var row = new TableRow();
            if (r == 0) row.Background = R("Side");
            for (int c = 0; c < cols; c++)
            {
                var p = new Paragraph { Margin = new Thickness(0), FontSize = 13.5 };
                if (r == 0) p.FontWeight = FontWeights.SemiBold;
                AddInlines(p.Inlines, c < rows[r].Length ? rows[r][c] : "");
                row.Cells.Add(new TableCell(p) { Padding = new Thickness(8, 4, 8, 4), BorderBrush = R("Line"), BorderThickness = new Thickness(0, 0, 1, 1) });
            }
            g.Rows.Add(row);
        }
        t.RowGroups.Add(g);
        return t;
    }

    static Block CodeBlock(string code, string lang)
    {
        var box = new TextBox
        {
            Text = code,
            IsReadOnly = true,
            FontFamily = Mono,
            FontSize = 13,
            Background = Brushes.Transparent,
            Foreground = R("Text"),
            BorderThickness = new Thickness(0),
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10, 8, 10, 10),
        };
        var copy = new Button { Content = "Copier", Style = (Style)Application.Current.Resources["GhostBtn"], Padding = new Thickness(8, 2, 8, 2), FontSize = 11.5 };
        copy.Click += (s, e) => { try { Clipboard.SetText(code); copy.Content = "Copié ✓"; } catch { } };
        var head = new DockPanel { Margin = new Thickness(10, 3, 4, 3) };
        DockPanel.SetDock(copy, Dock.Right);
        head.Children.Add(copy);
        head.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(lang) ? "code" : lang, Foreground = R("Muted"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(new Border { Height = 1, Background = R("Line") });
        stack.Children.Add(box);
        return new BlockUIContainer(new Border
        {
            Background = R("CodeBg"),
            BorderBrush = R("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = stack,
            Margin = new Thickness(0, 2, 0, 12),
        });
    }

    static readonly Regex InlineRx = new(
        @"(`+)(.+?)\1" +
            @"|\[([^\]]+)\]\((https?://[^)\s]+)\)" +
                @"|(\*\*|__)(.+?)\5" +
        @"|(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])" +
        @"|(?<![\w_])_(?!\s)(.+?)(?<!\s)_(?![\w_])" +
        @"|~~(.+?)~~" +
        @"|(https?://[^\s<>)\]]+)",
            RegexOptions.Compiled);

    public static void AddInlines(InlineCollection target, string text)
    {
        int pos = 0;
        foreach (Match m in InlineRx.Matches(text))
        {
            if (m.Index > pos) target.Add(new Run(text[pos..m.Index]));
            if (m.Groups[2].Success)
                target.Add(new Run(m.Groups[2].Value) { FontFamily = Mono, FontSize = 13, Background = R("CodeBg"), Foreground = R("CodeFg") });
            else if (m.Groups[3].Success) target.Add(Link(m.Groups[3].Value, m.Groups[4].Value));
            else if (m.Groups[6].Success) { var b = new Bold(); AddInlines(b.Inlines, m.Groups[6].Value); target.Add(b); }
            else if (m.Groups[7].Success) { var it = new Italic(); AddInlines(it.Inlines, m.Groups[7].Value); target.Add(it); }
            else if (m.Groups[8].Success) { var it = new Italic(); AddInlines(it.Inlines, m.Groups[8].Value); target.Add(it); }
            else if (m.Groups[9].Success) target.Add(new Run(m.Groups[9].Value) { TextDecorations = TextDecorations.Strikethrough });
            else if (m.Groups[10].Success) target.Add(Link(m.Groups[10].Value, m.Groups[10].Value));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) target.Add(new Run(text[pos..]));
    }

    static Inline Link(string label, string url)
    {
        var h = new Hyperlink(new Run(label)) { Foreground = R("Accent"), Cursor = System.Windows.Input.Cursors.Hand };
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
        {
            h.ToolTip = url;
            h.Click += (s, e) => { try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { } };
        }
        return h;
    }
}

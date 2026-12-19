using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AFWork.UI;

/// <summary>Thème unique d'AF-WORK : sombre, teintes violettes.</summary>
public static class ThemeManager
{
    static readonly Dictionary<string, string> Palette = new()
    {
        ["Bg"] = "#14111F",          // fond de la conversation
        ["Side"] = "#0F0C18",        // barre latérale, barre de titre, panneaux
        ["Panel"] = "#1D1830",       // cartes, zone de saisie
        ["Text"] = "#ECE8F7",
        ["Muted"] = "#9A93B5",
        ["Line"] = "#2E2746",
        ["Accent"] = "#8B5CF6",      // violet principal
        ["AccentSoft"] = "#2C2150",
        ["Ok"] = "#5FD3A2",
        ["OkSoft"] = "#163327",
        ["Err"] = "#F47C8E",
        ["ErrSoft"] = "#3A1A26",
        ["Warn"] = "#E8B65C",
        ["WarnSoft"] = "#33281A",
        ["CodeBg"] = "#100D1A",
        ["CodeFg"] = "#C4B5FD",
        ["Bubble"] = "#2A2245",
        ["Subtle"] = "#1A1529",
        ["Hover"] = "#1AA78BFA",
        ["Selected"] = "#2DA78BFA",
        ["ScrollThumb"] = "#40A78BFA",
        ["ScrollThumbHover"] = "#80A78BFA",
    };

    public static bool IsDark => true;

    public static void Apply(string _ = null)
    {
        var res = Application.Current.Resources;
        foreach (var (key, hex) in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            res[key] = brush; // les références DynamicResource suivent immédiatement
        }
        // dégradé violet du bouton d'envoi, de l'avatar et du logo
        var grad = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#A78BFA"), (Color)ColorConverter.ConvertFromString("#7C3AED"), 45);
        grad.Freeze();
        res["AccentGradient"] = grad;
        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Barre de titre Windows sombre (fenêtres secondaires), teintée violet sur Windows 11.</summary>
    public static void ApplyTitleBar(Window w)
    {
        try
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int on = 1;
            if (DwmSetWindowAttribute(h, 20, ref on, sizeof(int)) != 0) DwmSetWindowAttribute(h, 19, ref on, sizeof(int));
            int caption = 0x00180C0F; // COLORREF (BGR) de #0F0C18
            DwmSetWindowAttribute(h, 35, ref caption, sizeof(int));
            int border = 0x00462E2E; // #2E2746
            DwmSetWindowAttribute(h, 34, ref border, sizeof(int));
        }
        catch { }
    }
}

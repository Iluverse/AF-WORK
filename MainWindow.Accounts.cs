using System.Windows;
using System.Windows.Controls;
using AFWork.Core;
using AFWork.UI;

namespace AFWork;

/// <summary>Comptes multiples (changement à la volée) et fenêtre des extensions (MCP, connecteurs, plugins).</summary>
public partial class MainWindow
{
    // ================================================================ comptes
    bool OwnedByCurrent(Session s) =>
        s.AccountId == _accounts.CurrentId || (s.AccountId == null && _accounts.CurrentId == "default");

    void RenderAccount()
    {
        var a = _accounts.Current;
        var name = _accounts.Display(a);
        AccountName.Text = name;
        AccountSub.Text = _accounts.All.Count > 1 ? $"{_accounts.All.Count} comptes · changer" : "France Student";
        AccountInitial.Text = name.Length > 0 && char.IsLetterOrDigit(name[0]) ? char.ToUpperInvariant(name[0]).ToString() : "?";
    }

    void AccountMenu(FrameworkElement target = null)
    {
        if (Busy) return;
        var menu = new ContextMenu
        {
            PlacementTarget = target ?? AccountBtn,
            Placement = target == null ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        foreach (var a in _accounts.All.OrderByDescending(x => x.LastUsed))
        {
            var acc = a;
            var header = new StackPanel();
            header.Children.Add(new TextBlock { Text = _accounts.Display(a), FontWeight = FontWeights.SemiBold });
            header.Children.Add(new TextBlock
            {
                Text = a.Id == _accounts.CurrentId ? "compte actif" : "dernière utilisation " + a.LastUsed.ToString("dd/MM HH:mm"),
                Foreground = R("Muted"),
                FontSize = 11.5,
            });
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = a.Id == _accounts.CurrentId };
            mi.Click += async (s, e) => await SwitchAccountAsync(acc);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var add = new MenuItem { Header = "+ Ajouter un compte" };
        add.Click += async (s, e) => await AddAccountAsync();
        menu.Items.Add(add);

        if (AppRoot.Visibility == Visibility.Visible)
        {
            var rename = new MenuItem { Header = "Renommer ce compte…" };
            rename.Click += (s, e) => RenameAccount();
            menu.Items.Add(rename);
            var logout = new MenuItem { Header = "Se déconnecter de ce compte" };
            logout.Click += async (s, e) =>
     {
         if (MessageBox.Show(this, $"Se déconnecter de {_accounts.Display(_accounts.Current)} ?", "AF-WORK", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
             await LogoutAsync();
     };
            menu.Items.Add(logout);
        }
        if (_accounts.All.Count > 1)
        {
            var remove = new MenuItem { Header = "Retirer ce compte de AF-WORK", Foreground = R("Err") };
            remove.Click += async (s, e) =>
            {
                var cur = _accounts.Current;
                if (MessageBox.Show(this, $"Retirer {_accounts.Display(cur)} de AF-WORK ?\nSa session sera fermée ; ses sessions locales restent sur le disque.",
             "AF-WORK", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try { await _auth.LogoutAsync(); } catch { }
                _accounts.Remove(cur);
                await SwitchAccountAsync(_accounts.All.OrderByDescending(x => x.LastUsed).First());
            };
            menu.Items.Add(remove);
        }
        menu.IsOpen = true;
    }

    void RenameAccount()
    {
        var a = _accounts.Current;
        if (a == null) return;
        var box = new TextBox { Text = a.Label ?? a.Email ?? "", Style = S("Field"), Margin = new Thickness(0, 0, 0, 12) };
        var ok = new Button { Content = "Renommer", Style = S("PrimaryBtn"), IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = "Nom affiché (ex. « Perso », « Fac »)", Margin = new Thickness(0, 0, 0, 6) });
        sp.Children.Add(box);
        sp.Children.Add(ok);
        var w = new Window
        {
            Title = "Renommer le compte",
            Content = sp,
            Owner = this,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = R("Panel"),
            Foreground = R("Text"),
        };
        w.SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(w);
        ok.Click += (s, e) => w.DialogResult = true;
        w.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() != true) return;
        a.Label = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
        _accounts.Save();
        RenderAccount();
    }

    // ================================================================ extensions
    void RenderExt()
    {
        int servers = _mcp.Enabled.Count(), plugins = _plugins.Enabled.Count();
        ExtText.Text = servers + plugins == 0
            ? "Extensions"
            : $"Extensions  ·  {servers} MCP" + (plugins > 0 ? $", {plugins} plugin" + (plugins > 1 ? "s" : "") : "");
    }

    void OpenExtensions()
    {
        if (AppRoot.Visibility != Visibility.Visible) return;
        new ExtensionsWindow(this, _mcp, _plugins, _api, _cfg, _current?.Workspace ?? _cfg.LastWorkspace).ShowDialog();
        RenderExt();
    }
}

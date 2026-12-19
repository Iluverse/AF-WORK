using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AFWork.Api;
using AFWork.Core;
using AFWork.UI;

namespace AFWork;

/// <summary>
/// Fonctions liées au compte France Student : statistiques de tokens, projets, recherche dans le contenu
/// des conversations, ouverture d'une conversation du site.
/// </summary>
public partial class MainWindow
{
    List<(string Id, string Name)> _projects = new();

    // ================================================================ projets
    async Task LoadProjectsAsync()
    {
        try
        {
            var j = await _api.GetJsonAsync("/projects");
            _projects = (j as JsonArray ?? new JsonArray())
         .Select(p => (Id: p?["id"]?.ToString(), Name: p?["name"]?.ToString() ?? "Projet"))
         .Where(p => p.Id != null).ToList();
            if (_cfg.ProjectId != null && !_projects.Any(p => p.Id == _cfg.ProjectId)) { _cfg.ProjectId = null; _cfg.Save(); }
        }
        catch { _projects = new(); }
        RenderProject();
    }

    void RenderProject()
    {
        var name = _projects.FirstOrDefault(p => p.Id == _cfg.ProjectId).Name;
        ProjectText.Text = name ?? "Aucun projet";
        ProjectBtn.Visibility = _projects.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProjectBtn.ToolTip = name == null
            ? "Projet France Student : ses instructions s'appliquent aux nouvelles sessions"
            : $"Projet « {name} » : ses instructions personnalisées s'appliquent aux nouvelles sessions";
    }

    void ProjectMenu()
    {
        var menu = new ContextMenu { PlacementTarget = ProjectBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = "PROJET DES NOUVELLES SESSIONS", Style = (Style)FindResource("MenuHeaderItem") });
        var none = new MenuItem { Header = "Aucun projet", IsCheckable = true, IsChecked = _cfg.ProjectId == null };
        none.Click += (s, e) => { _cfg.ProjectId = null; _cfg.Save(); RenderProject(); };
        menu.Items.Add(none);
        foreach (var p in _projects)
        {
            var mi = new MenuItem { Header = p.Name, IsCheckable = true, IsChecked = p.Id == _cfg.ProjectId };
            var id = p.Id;
            mi.Click += (s, e) => { _cfg.ProjectId = id; _cfg.Save(); RenderProject(); };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("\uE72C", "Actualiser la liste", async () => await LoadProjectsAsync()));
        menu.IsOpen = true;
    }

    // ================================================================ recherche dans le contenu (serveur)
    CancellationTokenSource _searchCts;

    /// <summary>Recherche aussi dans le contenu des conversations du compte (titres et messages), côté serveur.</summary>
    async Task ServerSearchAsync(string q)
    {
        _searchCts?.Cancel();
        if (q.Length < 3) return;
        var cts = _searchCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(450, cts.Token);
            var j = await _api.GetJsonAsync("/chats/search?limit=20&query=" + Uri.EscapeDataString(q), cts.Token);
            if (cts.IsCancellationRequested || _search != q) return;
            var chats = (j?["chats"] as JsonArray ?? new JsonArray()).Where(c => c?["id"] != null).ToList();
            var known = new HashSet<string>(_store.All.Where(x => x.ChatId != null).Select(x => x.ChatId));
            var extra = chats.Where(c => !known.Contains(c!["id"]!.ToString())).ToList();
            var localHits = _store.All.Where(x => x.ChatId != null && chats.Any(c => c?["id"]?.ToString() == x.ChatId) && x.Mode == _mode && OwnedByCurrent(x)).ToList();
            // sessions locales trouvées par leur contenu
            foreach (var sess in localHits.Where(x => !x.Title.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                if (SessionList.Items.OfType<ListBoxItem>().Any(i => i.Tag == sess)) continue;
                var item = new ListBoxItem { Content = new TextBlock { Text = sess.Title + "  (contenu)", TextTrimming = TextTrimming.CharacterEllipsis }, Tag = sess, Style = (Style)FindResource("SessionItem") };
                SessionList.Items.Insert(0, item);
            }
            if (extra.Count == 0) return;
            SessionList.Items.Add(new ListBoxItem { Content = "Sur le site France Student", Style = (Style)FindResource("SessionHeaderItem") });
            foreach (var c in extra.Take(10))
            {
                var id = c!["id"]!.ToString();
                var title = c["title"]?.ToString() ?? "Conversation";
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13.5 });
                sp.Children.Add(new TextBlock { Text = "Ouvrir dans AF-WORK", Foreground = R("Muted"), FontSize = 11.5 });
                var item = new ListBoxItem { Content = sp, Tag = "remote:" + id, ToolTip = title, Style = (Style)FindResource("SessionItem") };
                SessionList.Items.Add(item);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    /// <summary>Importe une conversation du site dans une session locale (lecture seule de l'historique, suite possible).</summary>
    async Task OpenRemoteChatAsync(string chatId)
    {
        if (Busy) return;
        try
        {
            Toast("Chargement de la conversation…");
            var j = await _api.GetJsonAsync($"/chats/{chatId}");
            var ws = _cfg.LastWorkspace;
            if (string.IsNullOrEmpty(ws) || !System.IO.Directory.Exists(ws)) { PickFolder(); ws = _cfg.LastWorkspace; if (string.IsNullOrEmpty(ws)) return; }
            var s = new Session
            {
                ChatId = chatId,
                Mode = _mode,
                Workspace = ws,
                AccountId = _accounts.CurrentId,
                Title = j?["title"]?.ToString() ?? "Conversation importée",
                TitleLocked = true,
                AgentId = j?["agent"]?["id"] is JsonValue a && a.TryGetValue(out long aid) ? aid : _cfg.AgentId,
                ProjectId = j?["projectId"]?.ToString(),
                LastPerm = "", // le contexte client sera envoyé au prochain message
            };
            foreach (var m in j?["chatMessages"] as JsonArray ?? new JsonArray())
            {
                var role = m?["role"]?.ToString();
                var content = m?["content"]?.ToString();
                if (string.IsNullOrWhiteSpace(content)) continue;
                if (role == "user") s.Entries.Add(new Entry { Kind = "user", Text = content });
                else if (role == "assistant") s.Entries.Add(new Entry { Kind = "ai", Text = content });
            }
            s.Entries.Add(new Entry { Kind = "notice", Text = "Conversation importée du site France Student. Les prochains messages la poursuivent avec les outils d'AF-WORK." });
            _store.Save(s);
            SearchBox.Clear();
            RenderSessions();
            OpenSession(s);
        }
        catch (Exception e) { Toast("Ouverture impossible : " + e.Message); }
    }
}

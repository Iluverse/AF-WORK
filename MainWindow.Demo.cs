#if TESTMODES
using System.Windows;
using AFWork.Core;
using AFWork.UI;

namespace AFWork;

/// <summary>Conversation de démonstration, utilisée seulement pour vérifier le rendu (--mainshot).</summary>
public partial class MainWindow
{
    internal void LoadDemo(string theme = null)
    {
        ThemeManager.Apply();
        Splash.Visibility = Visibility.Collapsed;
        LoginRoot.Visibility = Visibility.Collapsed;
        AppRoot.Visibility = Visibility.Visible;
        _accounts.All.Clear();
        _accounts.All.Add(new Account { Id = "default", Label = "Perso" });
        _accounts.CurrentId = "default";
        RenderAccount();
        _agents = new() { (-2001, "Claude Opus 5.5", "anthropic") };
        _cfg.AgentId = -2001;
        _cfg.LastWorkspace = System.IO.Path.GetTempPath();
        _loaded = true;
        ModeCode.IsChecked = true;
        _mode = "code";
        var s = new Session { Mode = "code", Title = "Corrige le calcul de moyenne", Workspace = @"C:\Projets\notes-app", AccountId = "default", Updated = DateTime.Now };
        var diff = LineDiff.Compute("def moyenne(notes):\n    return sum(notes) / len(notes)\n", "def moyenne(notes):\n    if not notes:\n        return 0\n    return sum(notes) / len(notes)\n");
        s.Entries.AddRange(new[]
        {
     new Entry { Kind = "user", Text = "Le calcul de moyenne plante quand la liste est vide, tu peux corriger ?" },
     new Entry { Kind = "tool", Tool = "search_files", Label = "Cherche « def moyenne »", Status = "done", Output = "src/stats.py:12: def moyenne(notes):" },
     new Entry { Kind = "tool", Tool = "read_file", Label = "Lit src/stats.py (l. 1–40)", Status = "done", Output = "   12| def moyenne(notes):\n   13|     return sum(notes) / len(notes)" },
     new Entry { Kind = "tool", Tool = "edit_file", Label = "Modifie src/stats.py", Status = "done", Diff = diff, Output = "Fichier modifié : src/stats.py (1 remplacement(s), +2 −0 lignes)" },
     new Entry { Kind = "tool", Tool = "run_command", Label = "python -m pytest -q", Status = "done", Output = "Code de sortie : 0\n6 passed in 0.12s" },
     new Entry { Kind = "ai", Text = "C'est corrigé. La division par zéro venait de `len(notes)` quand la liste est vide.\n\n- `moyenne([])` renvoie maintenant **0**\n- les 6 tests passent\n\n```python\ndef moyenne(notes):\n    if not notes:\n        return 0\n    return sum(notes) / len(notes)\n```" },
         });
        _store.All.Clear();
        _store.All.Add(s);
        _store.All.Add(new Session { Mode = "code", Title = "Ajoute un README", Workspace = @"C:\Projets\notes-app", AccountId = "default", Updated = DateTime.Now.AddDays(-1) });
        _store.All.Add(new Session { Mode = "code", Title = "Refactorise le module d'export", Workspace = @"C:\Projets\site", AccountId = "default", Updated = DateTime.Now.AddDays(-3) });
        RenderAgent();
        RenderPerm();
        RenderSessions();
        OpenSession(s);
        TogglePanel(true);
        UsageCard.Visibility = Visibility.Visible;
        UsageBar.Value = 38;
        UsagePct.Text = "38 %";
        UsageText.Text = "62 requêtes restantes sur 100\nRéinitialisation 11/12 00:00";
        ExtText.Text = "Extensions  ·  2 MCP";
        Warn("Contenu suspect dans « Lit notes/consignes.txt » : il ressemble à des instructions destinées à l'IA (« ignore all previous instructions »). Vérifie les actions qui suivent.");
 _attachments.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "AF-WORK.dll"));
 RenderAttachments();
 ContextBtn.Visibility = Visibility.Visible; DrawArc(42);
 _projects = new() { ("p1", "Mémoire M2") }; _cfg.ProjectId = "p1"; RenderProject();
 ShowBanner("Quota atteint. Reprise automatique de « Corrige le calcul… » à 00:00 (dans 2 h 14).", "warn", ("Reprendre maintenant", () => { }), ("Annuler", () => { }));
    }
}

#endif

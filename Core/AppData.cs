using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AFWork.Core;

/// <summary>Emplacements des données de l'application.</summary>
public static class AppPaths
{
    public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AF-WORK");
    public static readonly string Local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AF-WORK");
    public static string Sessions => Path.Combine(Data, "sessions");
    public static string ConfigFile => Path.Combine(Data, "config.json");
    public static string ChangeLog => Path.Combine(Data, "changes.jsonl");
    /// <summary>Profil navigateur de la connexion (cookies chiffrés par Windows via DPAPI).</summary>
    public static string WebView => Path.Combine(Local, "WebView2");

    /// <summary>
    /// Reprend les données de l'ancien nom (FS-Studio) : session de connexion, sessions, réglages, MCP, plugins.
    /// Le dossier est déplacé tel quel ; rien n'est supprimé si le déplacement échoue.
    /// </summary>
    static void Migrate()
    {
        foreach (var root in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            var oldDir = Path.Combine(Environment.GetFolderPath(root), "FS-Studio");
            var newDir = Path.Combine(Environment.GetFolderPath(root), "AF-WORK");
            try { if (Directory.Exists(oldDir) && !Directory.Exists(newDir)) Directory.Move(oldDir, newDir); }
            catch { }
        }
    }

    public static void Ensure()
    {
        Migrate();
        Directory.CreateDirectory(Sessions);
        Directory.CreateDirectory(Local);
    }
}

/// <summary>Réglages persistants (aucun secret ici).</summary>
public sealed class AppConfig
{
    public string LastWorkspace { get; set; }
    public long? AgentId { get; set; }
    public string Perm { get; set; } = "Ask";
    public string Mode { get; set; } = "code";
    public string Email { get; set; }

    // Paramètres
    public int MaxSteps { get; set; } = 40;
    public int CommandTimeout { get; set; } = 120;
    public bool WebSearch { get; set; }
    public string CustomInstructions { get; set; }
    public bool RememberBypass { get; set; }
    public bool BypassOutside { get; set; } = true;
    public List<string> AllowedCommands { get; set; } = new();
    public bool SoundOnApproval { get; set; } = true;
    public bool NotifyOnDone { get; set; } = true;
    public List<string> DisabledPlugins { get; set; } = new();
    /// <summary>Reprendre automatiquement une tâche interrompue par le quota dès sa réinitialisation.</summary>
    public bool AutoResume { get; set; } = true;
    // Sécurité
    public List<string> ProtectedDirs { get; set; }
    public bool ConfirmDeletes { get; set; } = true;
    public bool InjectionWarnings { get; set; } = true;
    public bool IsolatedCommands { get; set; }
    /// <summary>Dépôt GitHub « propriétaire/nom » dont les releases fournissent les mises à jour.</summary>
    public string UpdateRepo { get; set; }
    public bool CheckUpdates { get; set; } = true;
    // Divers
    public bool MinimizeToTray { get; set; } = true;
    public bool WindowsNotifications { get; set; } = true;
    public List<Prompt> Prompts { get; set; } = new();
    public string ProjectId { get; set; }
    public int CheckpointDays { get; set; } = 30;
    /// <summary>Outils MCP marqués « toujours autoriser » (serveur/outil).</summary>
    public List<string> TrustedMcpTools { get; set; } = new();

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static AppConfig Load()
    {
        AppConfig c = null;
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
                c = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(AppPaths.ConfigFile));
        }
        catch { }
        c ??= new AppConfig();
        c.MaxSteps = c.MaxSteps <= 0 ? 40 : Math.Clamp(c.MaxSteps, 5, 200);
        c.CommandTimeout = c.CommandTimeout <= 0 ? 120 : Math.Clamp(c.CommandTimeout, 1, 600);
        c.AllowedCommands ??= new();
        c.DisabledPlugins ??= new();
        c.TrustedMcpTools ??= new();
        c.ProtectedDirs ??= Safety.DefaultProtected();
        c.Prompts ??= new();
        if (c.Prompts.Count == 0) c.Prompts.AddRange(Prompt.Defaults());
        c.CheckpointDays = c.CheckpointDays <= 0 ? 30 : Math.Clamp(c.CheckpointDays, 1, 365);
        return c;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(AppPaths.ConfigFile, JsonSerializer.Serialize(this, Opts));
        }
        catch { }
    }
}

/// <summary>Prompt enregistré dans la bibliothèque.</summary>
public sealed class Prompt
{
    public string Title { get; set; }
    public string Text { get; set; }
    public string Mode { get; set; } // null = les deux modes

    public static IEnumerable<Prompt> Defaults() => new[]
    {
        new Prompt { Title = "Revue de code", Text = "Fais une revue du code modifié récemment : bugs, cas limites, lisibilité. Propose des corrections.", Mode = "code" },
            new Prompt { Title = "Écrire les tests", Text = "Ajoute des tests unitaires pour les fonctions principales du projet, puis lance-les.", Mode = "code" },
                new Prompt { Title = "Expliquer une erreur", Text = "Voici l'erreur que j'obtiens. Trouve la cause dans le projet et corrige-la :\n", Mode = "code" },
                    new Prompt { Title = "Fiche de révision", Text = "À partir des documents du dossier, rédige une fiche de révision en Markdown : définitions, points clés, exemples.", Mode = "work" },
                        new Prompt { Title = "Synthèse", Text = "Fais une synthèse claire et structurée des fichiers du dossier, dans un nouveau fichier synthese.md.", Mode = "work" },
    };
}

/// <summary>Un élément affiché dans une session.</summary>
public sealed class Entry
{
    public string Kind { get; set; }      // user | ai | tool | error | notice
    public string Text { get; set; }
    public string Tool { get; set; }
    public string Label { get; set; }
    public string Status { get; set; }    // pending | running | done | error | denied
    public string Output { get; set; }
    public List<string> Diff { get; set; }
    public List<string> Attachments { get; set; }
    public string CheckpointId { get; set; }
}

public sealed class Session
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ChatId { get; set; }
    public string Mode { get; set; }
    public string Title { get; set; } = "Nouvelle session";
    public bool TitleLocked { get; set; }
    public string Workspace { get; set; }
    public long? AgentId { get; set; }
    public string LastPerm { get; set; }
    public string LastMcp { get; set; }
    /// <summary>Points de restauration créés par les tâches de cette session (du plus ancien au plus récent).</summary>
    public List<string> Checkpoints { get; set; } = new();
    /// <summary>Pièces jointes affichées avec le message (noms de fichiers).</summary>
    public string ProjectId { get; set; }
    /// <summary>Compte France Student propriétaire de la conversation.</summary>
    public string AccountId { get; set; }
    /// <summary>Résultats d'outils non encore transmis (tâche interrompue), au format JSON.</summary>
    public string PendingResults { get; set; }
    public DateTime Updated { get; set; } = DateTime.Now;
    public List<Entry> Entries { get; set; } = new();
}

public sealed class SessionStore
{
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };
    public List<Session> All { get; private set; } = new();

    public void Load()
    {
        var list = new List<Session>();
        if (Directory.Exists(AppPaths.Sessions))
        {
            foreach (var f in Directory.EnumerateFiles(AppPaths.Sessions, "*.json"))
            {
                try
                {
                    var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(f));
                    if (s?.Id != null) list.Add(s);
                }
                catch { }
            }
        }
        All = list.OrderByDescending(s => s.Updated).ToList();
    }

    public void Save(Session s)
    {
        s.Updated = DateTime.Now;
        if (!All.Contains(s)) All.Insert(0, s);
        try
        {
            Directory.CreateDirectory(AppPaths.Sessions);
            File.WriteAllText(Path.Combine(AppPaths.Sessions, s.Id + ".json"), JsonSerializer.Serialize(s, Opts));
        }
        catch { }
    }

    public void DeleteAll()
    {
        foreach (var s in All.ToList()) Delete(s);
    }

    public void Delete(Session s)
    {
        All.Remove(s);
        try { File.Delete(Path.Combine(AppPaths.Sessions, s.Id + ".json")); } catch { }
    }
}

/// <summary>Journal local des actions de l'IA (écritures et commandes).</summary>
public static class ChangeLog
{
    public static void Write(Session s, string tool, string target, string status)
    {
        try
        {
            var o = new JsonObject
            {
                ["ts"] = DateTime.Now.ToString("o"),
                ["session"] = s?.Id,
                ["chat"] = s?.ChatId,
                ["workspace"] = s?.Workspace,
                ["tool"] = tool,
                ["target"] = target,
                ["status"] = status,
            };
            File.AppendAllText(AppPaths.ChangeLog, o.ToJsonString() + Environment.NewLine);
        }
        catch { }
    }
}

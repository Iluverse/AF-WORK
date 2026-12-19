using System.IO;
using System.Text.Json;

namespace AFWork.Core;

/// <summary>État d'un fichier avant sa première modification dans une tâche.</summary>
public sealed class FileSnapshot
{
    public string Path { get; set; }
    public bool Existed { get; set; }
    /// <summary>Copie du contenu d'origine (null si le fichier n'existait pas).</summary>
    public string Blob { get; set; }
}

/// <summary>Un point de restauration = une tâche (un message envoyé) et les fichiers qu'elle a touchés.</summary>
public sealed class Checkpoint
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string SessionId { get; set; }
    public string Label { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
    public bool Restored { get; set; }
    public List<FileSnapshot> Files { get; set; } = new();
}

/// <summary>
/// Points de restauration : avant chaque écriture de l'IA (edit_file, write_file), le contenu d'origine
/// du fichier est copié une fois par tâche. « Annuler » remet les fichiers dans leur état d'avant la tâche
/// (les fichiers créés par la tâche sont supprimés). Les commandes (run_command) ne sont pas couvertes.
/// </summary>
public static class Checkpoints
{
    public static string Dir => System.IO.Path.Combine(AppPaths.Data, "checkpoints");
    const long MaxFile = 20 * 1024 * 1024;
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    static string MetaPath(string id) => System.IO.Path.Combine(Dir, id + ".json");
    static string BlobDir(string id) => System.IO.Path.Combine(Dir, id);

    public static Checkpoint Begin(Session s, string label)
    {
        var cp = new Checkpoint { SessionId = s.Id, Label = label };
        Save(cp);
        return cp;
    }

    /// <summary>Copie le fichier une seule fois par point de restauration, avant sa modification.</summary>
    public static void Snapshot(Checkpoint cp, string fullPath)
    {
        if (cp == null || string.IsNullOrEmpty(fullPath)) return;
        if (cp.Files.Any(f => f.Path.Equals(fullPath, StringComparison.OrdinalIgnoreCase))) return;
        var snap = new FileSnapshot { Path = fullPath, Existed = File.Exists(fullPath) };
        if (snap.Existed)
        {
            if (new FileInfo(fullPath).Length > MaxFile) return; // trop gros : non couvert
            Directory.CreateDirectory(BlobDir(cp.Id));
            snap.Blob = cp.Files.Count.ToString("D4");
            File.Copy(fullPath, System.IO.Path.Combine(BlobDir(cp.Id), snap.Blob), true);
        }
        cp.Files.Add(snap);
        Save(cp);
    }

    /// <summary>Remet les fichiers dans leur état d'avant la tâche. Renvoie le compte rendu.</summary>
    public static (int Restored, int Deleted, List<string> Errors) Restore(Checkpoint cp)
    {
        int restored = 0, deleted = 0;
        var errors = new List<string>();
        foreach (var f in cp.Files)
        {
            try
            {
                if (f.Existed)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f.Path)!);
                    File.Copy(System.IO.Path.Combine(BlobDir(cp.Id), f.Blob), f.Path, true);
                    restored++;
                }
                else if (File.Exists(f.Path))
                {
                    File.Delete(f.Path);
                    deleted++;
                }
            }
            catch (Exception e) { errors.Add($"{f.Path} : {e.Message}"); }
        }
        cp.Restored = true;
        Save(cp);
        return (restored, deleted, errors);
    }

    public static void Save(Checkpoint cp)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(MetaPath(cp.Id), JsonSerializer.Serialize(cp, Opts));
        }
        catch { }
    }

    public static Checkpoint Load(string id)
    {
        try { return JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(MetaPath(id))); }
        catch { return null; }
    }

    public static List<Checkpoint> ForSession(string sessionId)
    {
        var list = new List<Checkpoint>();
        if (!Directory.Exists(Dir)) return list;
        foreach (var f in Directory.EnumerateFiles(Dir, "*.json"))
        {
            try
            {
                var cp = JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(f));
                if (cp?.SessionId == sessionId && cp.Files.Count > 0) list.Add(cp);
            }
            catch { }
        }
        return list.OrderByDescending(c => c.Created).ToList();
    }

    public static void DeleteForSession(string sessionId)
    {
        foreach (var cp in ForSession(sessionId).Concat(EmptyFor(sessionId))) Delete(cp.Id);
    }

    static IEnumerable<Checkpoint> EmptyFor(string sessionId)
    {
        if (!Directory.Exists(Dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(Dir, "*.json"))
        {
            Checkpoint cp = null;
            try { cp = JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(f)); } catch { }
            if (cp?.SessionId == sessionId && cp.Files.Count == 0) yield return cp;
        }
    }

    public static void Delete(string id)
    {
        try { File.Delete(MetaPath(id)); } catch { }
        try { if (Directory.Exists(BlobDir(id))) Directory.Delete(BlobDir(id), true); } catch { }
    }

    /// <summary>Supprime les points de restauration de plus de <paramref name="days"/> jours.</summary>
    public static void Prune(int days = 30)
    {
        if (!Directory.Exists(Dir)) return;
        foreach (var f in Directory.EnumerateFiles(Dir, "*.json"))
        {
            try { if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-days)) Delete(System.IO.Path.GetFileNameWithoutExtension(f)); }
            catch { }
        }
    }
}

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AFWork.Core;

public sealed class ToolError(string message) : Exception(message);

/// <summary>Un appel d'outil validé, prêt à être autorisé puis exécuté.</summary>
public sealed class PreparedCall
{
    public string Name;
    public JsonObject Args;
    public string Label;
    public string Error;
    public List<string> Diff;
    public string FullPath;
    public string OldText;
    public string NewContent;
    public Encoding Enc;
    public bool Bom;
    public bool Existed;
    public int Count;
    public string Command;
    public string Cwd;
    public int Timeout;
}

/// <summary>
/// Exécute les six outils client du catalogue France Student
/// (list_directory, read_file, search_files, edit_file, write_file, run_command),
/// confinés au dossier de travail.
/// </summary>
public sealed class ToolRunner
{
    public const int MaxOutput = 40_000;
    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".git", ".vs", "bin", "obj", ".venv", "venv", "__pycache__", ".next", "target", ".idea", ".gradle" };

    public string Root { get; }
    /// <summary>Mode Bypass avec accès étendu : les chemins hors du dossier de travail sont acceptés.</summary>
    public bool AllowOutside { get; }
    /// <summary>Délai des commandes quand le modèle n'en précise pas.</summary>
    public int DefaultTimeout { get; }
    /// <summary>Commandes exécutées en intégrité basse (écriture limitée au dossier de travail).</summary>
    public bool Isolated { get; set; }
    static readonly HashSet<string> _labeledDirs = new(StringComparer.OrdinalIgnoreCase);

    public ToolRunner(string workspace, bool allowOutside = false, int defaultTimeout = 120)
    {
        Root = NormalizeRoot(workspace);
        AllowOutside = allowOutside;
        DefaultTimeout = Math.Clamp(defaultTimeout, 1, 600);
    }

    public static string NormalizeRoot(string ws)
    {
        if (string.IsNullOrWhiteSpace(ws)) throw new ToolError("Aucun dossier de travail sélectionné.");
        var full = Path.GetFullPath(ws).TrimEnd('\\', '/');
        if (full.Length <= 2) throw new ToolError("Choisis un sous-dossier, pas la racine d'un disque.");
        if (!Directory.Exists(full)) throw new ToolError($"Dossier de travail introuvable : {ws}");
        return full;
    }

    // ------------------------------------------------------------ chemins
    public bool IsInside(string full) =>
        full.Equals(Root, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);

    public string Resolve(string rel)
    {
        if (string.IsNullOrWhiteSpace(rel) || rel.Trim() is "." or "./" or ".\\") return Root;
        rel = rel.Trim().Replace('/', '\\');
        string full;
        try { full = Path.GetFullPath(Path.IsPathRooted(rel) ? rel : Path.Combine(Root, rel)); }
        catch (Exception e) { throw new ToolError($"Chemin invalide : {rel} ({e.Message})"); }
        full = full.TrimEnd('\\');
        if (full.Length <= 2) full += "\\"; // « C: » -> « C:\ »
        if (AllowOutside) return full;
        if (!IsInside(full)) throw new ToolError($"Accès refusé : « {rel} » est en dehors du dossier de travail.");
        CheckLinks(full);
        return full;
    }

    void CheckLinks(string full)
    {
        var p = full;
        while (p != null && p.Length > Root.Length)
        {
            FileSystemInfo fi = Directory.Exists(p) ? new DirectoryInfo(p) : File.Exists(p) ? new FileInfo(p) : null;
            if (fi != null && fi.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                FileSystemInfo target = null;
                try { target = fi.ResolveLinkTarget(true); } catch { }
                if (target != null && !IsInside(Path.GetFullPath(target.FullName).TrimEnd('\\')))
                    throw new ToolError("Accès refusé : lien symbolique vers l'extérieur du dossier de travail.");
            }
            p = Path.GetDirectoryName(p);
        }
    }

    public string Rel(string full)
    {
        if (full.Equals(Root, StringComparison.OrdinalIgnoreCase)) return ".";
        if (!IsInside(full)) return full; // Bypass : chemin absolu hors du dossier
        return full[(Root.Length + 1)..].Replace('\\', '/');
    }

    // ------------------------------------------------------------ arguments
    public static string Str(JsonObject a, string k)
    {
        var n = a?[k];
        if (n is null) return null;
        if (n is JsonValue v && v.TryGetValue(out string s)) return s;
        return n.ToJsonString();
    }

    public static int? Int(JsonObject a, string k)
    {
        if (a?[k] is not JsonValue v) return null;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out long l)) return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
        if (v.TryGetValue(out double d)) return (int)d;
        if (v.TryGetValue(out string s) && int.TryParse(s, out var x)) return x;
        return null;
    }

    public static bool Bool(JsonObject a, string k)
    {
        if (a?[k] is not JsonValue v) return false;
        if (v.TryGetValue(out bool b)) return b;
        return v.TryGetValue(out string s) && s.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    static string Need(JsonObject a, string k)
    {
        var s = Str(a, k);
        if (string.IsNullOrEmpty(s)) throw new ToolError($"Paramètre « {k} » manquant.");
        return s;
    }

    public static string LabelFor(string name, JsonObject a) => name switch
    {
        "list_directory" => $"Liste {Str(a, "path") ?? "."}",
        "read_file" => $"Lit {Str(a, "path")}" + (Int(a, "start_line") is int s ? $" (l. {s}–{(Int(a, "end_line")?.ToString() ?? "fin")})" : ""),
        "search_files" => $"Cherche « {Str(a, "query")} »" + (Str(a, "glob") is { Length: > 0 } g ? $" dans {g}" : ""),
        "edit_file" => $"Modifie {Str(a, "path")}",
        "write_file" => $"Écrit {Str(a, "path")}",
        "run_command" when AFWork.Mcp.McpManager.IsMcpCommand(Str(a, "command")) => McpLabel(Str(a, "command")),
        "run_command" when AFWork.Mcp.PluginManager.IsSkillCommand(Str(a, "command")) => "Skill : " + System.Text.RegularExpressions.Regex.Replace(Str(a, "command"), @"^\s*skill\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
        "run_command" => Str(a, "command") ?? "",
        _ => name,
    };

    static string McpLabel(string cmd)
    {
        var c = AFWork.Mcp.McpManager.ParseCommand(cmd);
        return c.Verb switch
        {
            "list" => "MCP : liste des serveurs",
            "tools" => $"MCP : outils de {c.Server}",
            "call" => $"MCP {c.Server} › {c.Tool}" + (c.Args is { Count: > 0 } ? "  " + Short(c.Args.ToJsonString(), 80) : ""),
            _ => "MCP",
        };
    }

    static string Short(string s, int n) => s.Length > n ? s[..n] + "…" : s;

    // ------------------------------------------------------------ préparation
    public PreparedCall Prepare(string name, JsonObject a)
    {
        var p = new PreparedCall { Name = name, Args = a ?? new JsonObject(), Label = LabelFor(name, a) };
        try
        {
            switch (name)
            {
                case "list_directory":
                case "read_file":
                case "search_files":
                    break;

                case "edit_file":
                    {
                        var path = Need(a, "path");
                        p.FullPath = Resolve(path);
                        if (!File.Exists(p.FullPath)) throw new ToolError($"Fichier introuvable : {path}");
                        var (text, enc, bom) = ReadText(p.FullPath);
                        var oldT = Str(a, "old_text") ?? "";
                        var newT = Str(a, "new_text") ?? "";
                        if (oldT.Length == 0) throw new ToolError("old_text est vide.");
                        int n = CountOf(text, oldT);
                        if (n == 0 && text.Contains("\r\n"))
                        {
                            // le modèle envoie souvent des \n alors que le fichier est en CRLF
                            var o2 = ToCrlf(oldT);
                            int n2 = CountOf(text, o2);
                            if (n2 > 0) { oldT = o2; newT = ToCrlf(newT); n = n2; }
                        }
                        if (n == 0) throw new ToolError($"old_text introuvable dans {path}. Relis le fichier : le texte doit correspondre exactement (sans les numéros de ligne).");
                        bool all = Bool(a, "replace_all");
                        if (n > 1 && !all) throw new ToolError($"old_text apparaît {n} fois dans {path}. Ajoute du contexte pour le rendre unique, ou utilise replace_all.");
                        p.NewContent = all ? text.Replace(oldT, newT, StringComparison.Ordinal) : ReplaceFirst(text, oldT, newT);
                        p.OldText = text; p.Enc = enc; p.Bom = bom; p.Existed = true; p.Count = all ? n : 1;
                        p.Diff = LineDiff.Compute(text, p.NewContent);
                        break;
                    }

                case "write_file":
                    {
                        var path = Need(a, "path");
                        p.FullPath = Resolve(path);
                        if (p.FullPath == Root || Directory.Exists(p.FullPath)) throw new ToolError($"« {path} » est un dossier.");
                        var content = Str(a, "content") ?? "";
                        if (File.Exists(p.FullPath))
                        {
                            p.Existed = true;
                            try
                            {
                                var (old, enc, bom) = ReadText(p.FullPath);
                                if (old.Contains("\r\n") && !content.Contains("\r\n")) content = ToCrlf(content);
                                p.OldText = old; p.Enc = enc; p.Bom = bom;
                                p.Diff = LineDiff.Compute(old, content);
                            }
                            catch (ToolError)
                            {
                                p.Enc = new UTF8Encoding(false); p.Bom = IsPowerShell(p.FullPath);
                                p.Diff = new List<string> { "@(fichier binaire remplacé)" };
                            }
                        }
                        else
                        {
                            p.Enc = new UTF8Encoding(false);
                            p.Bom = IsPowerShell(p.FullPath);
                            p.Diff = LineDiff.Compute("", content);
                        }
                        p.NewContent = content;
                        break;
                    }

                case "run_command":
                    {
                        p.Command = Need(a, "command");
                        p.Cwd = Resolve(Str(a, "cwd"));
                        if (!Directory.Exists(p.Cwd)) throw new ToolError($"Dossier introuvable : {Str(a, "cwd")}");
                        p.Timeout = Math.Clamp(Int(a, "timeout_seconds") ?? DefaultTimeout, 1, 600);
                        break;
                    }

                default:
                    throw new ToolError($"Outil inconnu : {name}");
            }
        }
        catch (ToolError e) { p.Error = e.Message; }
        return p;
    }

    // ------------------------------------------------------------ exécution
    public async Task<(string Output, bool IsError)> ExecuteAsync(PreparedCall p, CancellationToken ct)
    {
        if (p.Error != null) return ("Erreur : " + p.Error, true);
        try
        {
            string o = p.Name switch
            {
                "list_directory" => ListDirectory(p.Args),
                "read_file" => ReadFile(p.Args),
                "search_files" => await Task.Run(() => Search(p.Args, ct), ct),
                "edit_file" => ApplyWrite(p),
                "write_file" => ApplyWrite(p),
                "run_command" => await RunAsync(p, ct),
                _ => throw new ToolError($"Outil inconnu : {p.Name}"),
            };
            return (Cut(o), false);
        }
        catch (OperationCanceledException) { throw; }
        catch (ToolError e) { return ("Erreur : " + e.Message, true); }
        catch (Exception e) { return ("Erreur : " + e.Message, true); }
    }

    string ApplyWrite(PreparedCall p)
    {
        if (p.Existed && p.OldText != null && File.Exists(p.FullPath))
        {
            string now;
            try { now = ReadText(p.FullPath).Text; } catch { now = null; }
            if (now != p.OldText) throw new ToolError("Le fichier a changé depuis la proposition. Relis-le avant de le modifier.");
        }
        WriteText(p.FullPath, p.NewContent, p.Enc ?? new UTF8Encoding(false), p.Bom);
        var (add, del) = LineDiff.Count(p.Diff);
        if (p.Name == "edit_file") return $"Fichier modifié : {Rel(p.FullPath)} ({p.Count} remplacement(s), +{add} −{del} lignes)";
        int lines = p.NewContent.Length == 0 ? 0 : p.NewContent.Split('\n').Length;
        return p.Existed ? $"Fichier remplacé : {Rel(p.FullPath)} ({lines} lignes, +{add} −{del})" : $"Fichier créé : {Rel(p.FullPath)} ({lines} lignes)";
    }

    string ListDirectory(JsonObject a)
    {
        var basePath = Resolve(Str(a, "path"));
        if (!Directory.Exists(basePath)) throw new ToolError($"Dossier introuvable : {Str(a, "path")}");
        int depth = Math.Clamp(Int(a, "depth") ?? 1, 1, 3);
        var sb = new StringBuilder();
        int n = 0;

        void Walk(string dir, int level)
        {
            List<FileSystemInfo> items;
            try
            {
                items = new DirectoryInfo(dir).EnumerateFileSystemInfos()
             .OrderBy(x => x is FileInfo).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e)
            {
                sb.AppendLine(new string(' ', (level - 1) * 2) + $"(illisible : {e.Message})");
                return;
            }
            foreach (var it in items)
            {
                if (n >= 500) return;
                n++;
                var pad = new string(' ', (level - 1) * 2);
                if (it is DirectoryInfo d)
                {
                    bool skip = SkipDirs.Contains(d.Name);
                    sb.AppendLine($"{pad}{d.Name}/" + (skip && level < depth ? "  (contenu non listé)" : ""));
                    if (level < depth && !skip && !d.Attributes.HasFlag(FileAttributes.ReparsePoint)) Walk(d.FullName, level + 1);
                }
                else if (it is FileInfo f)
                {
                    sb.AppendLine($"{pad}{f.Name}  ({FormatSize(f.Length)})");
                }
            }
        }

        Walk(basePath, 1);
        if (n >= 500) sb.AppendLine("… (liste limitée à 500 entrées)");
        return sb.Length == 0 ? "(dossier vide)" : sb.ToString().TrimEnd();
    }

    string ReadFile(JsonObject a)
    {
        var path = Need(a, "path");
        var full = Resolve(path);
        if (!File.Exists(full))
            throw new ToolError(Directory.Exists(full) ? $"« {path} » est un dossier : utilise list_directory." : $"Fichier introuvable : {path}");
        if (new FileInfo(full).Length > 10 * 1024 * 1024) throw new ToolError("Fichier trop volumineux (plus de 10 Mo).");
        var text = ReadText(full).Text;
        if (text.Length == 0) return "(fichier vide)";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        int total = lines.Length;
        if (total > 1 && lines[^1].Length == 0) total--;
        int s = Math.Max(1, Int(a, "start_line") ?? 1);
        int e = Math.Min(total, Int(a, "end_line") ?? total);
        if (s > total) return $"(le fichier n'a que {total} lignes)";
        bool more = false;
        if (e - s + 1 > 2000) { e = s + 1999; more = true; }
        var sb = new StringBuilder();
        for (int i = s; i <= e; i++)
        {
            var l = lines[i - 1];
            if (l.Length > 2000) l = l[..2000] + " … (ligne tronquée)";
            sb.Append(i.ToString().PadLeft(5)).Append("| ").AppendLine(l);
        }
        if (more) sb.AppendLine($"… lignes {e + 1} à {total} non affichées (utilise start_line / end_line).");
        return sb.ToString().TrimEnd();
    }

    string Search(JsonObject a, CancellationToken ct)
    {
        var q = Need(a, "query");
        var basePath = Resolve(Str(a, "path"));
        int max = Math.Clamp(Int(a, "max_results") ?? 50, 1, 200);
        Regex rx;
        try { rx = new Regex(q, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300)); }
        catch (ArgumentException) { rx = new Regex(Regex.Escape(q), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }
        var glob = Str(a, "glob");
        var globRx = GlobToRegex(glob);
        bool globOnPath = glob != null && glob.Replace('\\', '/').Contains('/');

        IEnumerable<string> files = File.Exists(basePath) ? new[] { basePath } :
     Directory.Exists(basePath) ? EnumerateFiles(basePath) :
     throw new ToolError($"Introuvable : {Str(a, "path")}");

        var results = new List<string>();
        int scanned = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Rel(file);
            if (globRx != null && !globRx.IsMatch(globOnPath ? rel : Path.GetFileName(file))) continue;
            try { if (new FileInfo(file).Length > 2 * 1024 * 1024) continue; } catch { continue; }
            string text;
            try { text = ReadText(file).Text; } catch { continue; }
            scanned++;
            int ln = 0;
            foreach (var raw in text.Split('\n'))
            {
                ln++;
                bool hit;
                try { hit = rx.IsMatch(raw); } catch (RegexMatchTimeoutException) { hit = false; }
                if (!hit) continue;
                var t = raw.TrimEnd('\r').Trim();
                if (t.Length > 300) t = t[..300] + "…";
                results.Add($"{rel}:{ln}: {t}");
                if (results.Count >= max) break;
            }
            if (results.Count >= max) break;
        }
        if (results.Count == 0) return $"Aucun résultat ({scanned} fichiers parcourus).";
        var s = string.Join("\n", results);
        if (results.Count >= max) s += $"\n… (limité à {max} résultats)";
        return s;
    }

    IEnumerable<string> EnumerateFiles(string dir)
    {
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            string[] files = Array.Empty<string>(), subs = Array.Empty<string>();
            try { files = Directory.GetFiles(d); } catch { }
            try { subs = Directory.GetDirectories(d); } catch { }
            foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) yield return f;
            foreach (var s in subs.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(s);
                if (SkipDirs.Contains(name)) continue;
                try { if (new DirectoryInfo(s).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; } catch { continue; }
                stack.Push(s);
            }
        }
    }

    public static Regex GlobToRegex(string glob)
    {
        if (string.IsNullOrWhiteSpace(glob)) return null;
        var g = glob.Trim().Replace('\\', '/');
        if (g.StartsWith("./")) g = g[2..];
        var sb = new StringBuilder("^");
        for (int i = 0; i < g.Length; i++)
        {
            char c = g[i];
            if (c == '*')
            {
                if (i + 1 < g.Length && g[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < g.Length && g[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); }
                    else sb.Append(".*");
                }
                else sb.Append("[^/]*");
            }
            else if (c == '?') sb.Append("[^/]");
            else if (c == '{' && g.IndexOf('}', i) is int j && j > i)
            {
                var alts = g[(i + 1)..j].Split(',');
                sb.Append("(?:" + string.Join("|", alts.Select(Regex.Escape)) + ")");
                i = j;
            }
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    async Task<string> RunAsync(PreparedCall p, CancellationToken ct)
    {
        var script =
                   "$ErrorActionPreference='Continue'; $ProgressPreference='SilentlyContinue'\r\n" +
            "try { [Console]::OutputEncoding=[Text.Encoding]::UTF8 } catch {}; $OutputEncoding=[Text.Encoding]::UTF8\r\n" +
            p.Command + "\r\n" +
                   "$__fsok=$?\r\n" +
            "if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }\r\n" +
            "if (-not $__fsok) { exit 1 }\r\nexit 0\r\n";

        if (Isolated && p.Cwd.StartsWith(Root, StringComparison.OrdinalIgnoreCase))
        {
            // exécution isolée : intégrité basse, écriture limitée au dossier de travail
            lock (_labeledDirs) { if (_labeledDirs.Add(Root)) Isolation.LabelLow(Root); }
            var r = await Isolation.RunLowAsync(script, p.Cwd, p.Timeout, ct);
            var sbI = new StringBuilder();
            sbI.AppendLine(r.TimedOut ? $"[commande arrêtée après {p.Timeout} s]" : $"Code de sortie : {r.Code}  (exécution isolée)");
            if (r.Out.TrimEnd().Length > 0) sbI.AppendLine(r.Out.TrimEnd());
            if (r.Err.TrimEnd().Length > 0) sbI.AppendLine("[stderr]").AppendLine(r.Err.TrimEnd());
            if (r.Out.Trim().Length == 0 && r.Err.Trim().Length == 0) sbI.AppendLine("(aucune sortie)");
            return sbI.ToString().TrimEnd();
        }

        var tmp = Path.Combine(Path.GetTempPath(), $"af-work-{Guid.NewGuid():N}.ps1");
        await File.WriteAllTextAsync(tmp, script, new UTF8Encoding(true), ct);

        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -File \"{tmp}\"")
        {
            WorkingDirectory = p.Cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var so = new StringBuilder();
        var se = new StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (so) { if (so.Length < 500_000) so.AppendLine(e.Data); } };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (se) { if (se.Length < 200_000) se.AppendLine(e.Data); } };

        bool timedOut = false;
        try
        {
            proc.Start();
            proc.StandardInput.Close();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            using var tcts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tcts.CancelAfter(TimeSpan.FromSeconds(p.Timeout));
            try { await proc.WaitForExitAsync(tcts.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                timedOut = true;
                try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }

        string o, e;
        lock (so) o = so.ToString().TrimEnd();
        lock (se) e = se.ToString().TrimEnd().Replace(tmp, "commande");
        var sb = new StringBuilder();
        sb.AppendLine(timedOut ? $"[commande arrêtée après {p.Timeout} s]" : $"Code de sortie : {proc.ExitCode}");
        if (o.Length > 0) sb.AppendLine(o);
        if (e.Length > 0) sb.AppendLine("[stderr]").AppendLine(e);
        if (o.Length == 0 && e.Length == 0) sb.AppendLine("(aucune sortie)");
        return sb.ToString().TrimEnd();
    }

    // ------------------------------------------------------------ texte
    public static (string Text, Encoding Enc, bool Bom) ReadText(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
            return (new UTF8Encoding(false).GetString(b, 3, b.Length - 3), new UTF8Encoding(false), true);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
            return (Encoding.Unicode.GetString(b, 2, b.Length - 2), Encoding.Unicode, true);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2), Encoding.BigEndianUnicode, true);
        if (Array.IndexOf(b, (byte)0, 0, Math.Min(b.Length, 8000)) >= 0)
            throw new ToolError("Fichier binaire : lecture non prise en charge.");
        try { return (new UTF8Encoding(false, true).GetString(b), new UTF8Encoding(false), false); }
        catch (DecoderFallbackException) { return (Encoding.Latin1.GetString(b), Encoding.Latin1, false); }
    }

    public static void WriteText(string path, string text, Encoding enc, bool bom)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        if (bom)
        {
            var pre = enc is UTF8Encoding ? new byte[] { 0xEF, 0xBB, 0xBF } : enc.GetPreamble();
            fs.Write(pre, 0, pre.Length);
        }
        var data = enc.GetBytes(text ?? "");
        fs.Write(data, 0, data.Length);
    }

    static bool IsPowerShell(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".ps1" or ".psm1" or ".psd1";

    static string ToCrlf(string s) => s.Replace("\r\n", "\n").Replace("\n", "\r\n");

    static int CountOf(string text, string sub)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; }
        return n;
    }

    static string ReplaceFirst(string text, string oldT, string newT)
    {
        int i = text.IndexOf(oldT, StringComparison.Ordinal);
        return text[..i] + newT + text[(i + oldT.Length)..];
    }

    static string FormatSize(long n) =>
        n < 1024 ? $"{n} o" : n < 1024 * 1024 ? $"{n / 1024.0:0.#} Ko" : $"{n / 1024.0 / 1024.0:0.#} Mo";

    /// <summary>Limite la sortie envoyée au modèle (le backend coupe à 40 000 caractères).</summary>
    public static string Cut(string s, int max = MaxOutput)
    {
        if (s == null || s.Length <= max) return s ?? "";
        int head = (int)(max * 0.7), tail = max - head - 100;
        return s[..head] + $"\n… [{s.Length - head - tail} caractères omis] …\n" + s[^tail..];
    }
}

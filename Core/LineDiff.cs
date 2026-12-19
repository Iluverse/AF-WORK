namespace AFWork.Core;

/// <summary>
/// Diff ligne à ligne (LCS) avec contexte replié.
/// Chaque ligne renvoyée commence par un marqueur : ' ' contexte, '-' supprimée, '+' ajoutée, '@' saut.
/// </summary>
public static class LineDiff
{
    public static List<string> Compute(string before, string after, int context = 3, int maxLines = 400)
    {
        var a = Split(before);
        var b = Split(after);
        var ops = new List<(char Op, string Text)>();

        int pre = 0;
        while (pre < a.Length && pre < b.Length && a[pre] == b[pre]) pre++;
        int suf = 0;
        while (suf < a.Length - pre && suf < b.Length - pre && a[a.Length - 1 - suf] == b[b.Length - 1 - suf]) suf++;

        for (int i = 0; i < pre; i++) ops.Add((' ', a[i]));
        var ma = a[pre..(a.Length - suf)];
        var mb = b[pre..(b.Length - suf)];

        if ((long)ma.Length * mb.Length > 4_000_000)
        {
            foreach (var l in ma) ops.Add(('-', l));
            foreach (var l in mb) ops.Add(('+', l));
        }
        else
        {
            int n = ma.Length, m = mb.Length;
            var dp = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    dp[i, j] = ma[i] == mb[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            int x = 0, y = 0;
            while (x < n && y < m)
            {
                if (ma[x] == mb[y]) { ops.Add((' ', ma[x])); x++; y++; }
                else if (dp[x + 1, y] >= dp[x, y + 1]) { ops.Add(('-', ma[x])); x++; }
                else { ops.Add(('+', mb[y])); y++; }
            }
            while (x < n) ops.Add(('-', ma[x++]));
            while (y < m) ops.Add(('+', mb[y++]));
        }
        for (int i = a.Length - suf; i < a.Length; i++) ops.Add((' ', a[i]));

        var keep = new bool[ops.Count];
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i].Op == ' ') continue;
            for (int k = Math.Max(0, i - context); k <= Math.Min(ops.Count - 1, i + context); k++) keep[k] = true;
        }

        var result = new List<string>();
        bool gap = false;
        for (int i = 0; i < ops.Count; i++)
        {
            if (!keep[i]) { gap = true; continue; }
            if (gap) result.Add("@⋯");
            gap = false;
            result.Add(ops[i].Op + ops[i].Text);
            if (result.Count >= maxLines) { result.Add("@… diff tronqué"); return result; }
        }
        if (gap && result.Count > 0) result.Add("@⋯");
        return result;
    }

    public static (int Added, int Removed) Count(List<string> diff)
    {
        int add = 0, del = 0;
        if (diff == null) return (0, 0);
        foreach (var l in diff)
        {
            if (l.Length == 0) continue;
            if (l[0] == '+') add++;
            else if (l[0] == '-') del++;
        }
        return (add, del);
    }

    static string[] Split(string s)
    {
        if (string.IsNullOrEmpty(s)) return Array.Empty<string>();
        var t = s.Replace("\r\n", "\n");
        if (t.EndsWith('\n')) t = t[..^1];
        return t.Split('\n');
    }
}

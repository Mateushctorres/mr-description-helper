using System.Text;

namespace MrDescriptionHelper;

/// <summary>
/// Gera um diff unificado (o mesmo formato do git/GitLab) entre duas versões de um arquivo.
/// Usado quando o GitLab "recolhe" o diff de arquivos grandes e o devolve vazio.
/// Algoritmo de Myers: encontra o menor conjunto de linhas adicionadas e removidas.
/// </summary>
public static class LineDiff
{
    private const int ContextLines = 3;

    // Acima disso, o diff vira "substituição completa": continua completo, só fica mais longo
    private const int MaxEditDistance = 4000;

    private enum Op { Equal, Delete, Insert }

    private readonly record struct Edit(Op Op, int OldIndex, int NewIndex);

    public static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        return normalized.Split('\n');
    }

    public static string Unified(string? oldText, string? newText) =>
        Unified(SplitLines(oldText), SplitLines(newText));

    public static string Unified(string[] a, string[] b)
    {
        var edits = Compute(a, b);
        return Format(edits, a, b);
    }

    private static List<Edit> Compute(string[] a, string[] b)
    {
        int n = a.Length, m = b.Length;

        // Prefixo e sufixo iguais: reduz bastante o trabalho em arquivos com poucas mudanças
        var prefix = 0;
        while (prefix < n && prefix < m && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < n - prefix && suffix < m - prefix && a[n - 1 - suffix] == b[m - 1 - suffix]) suffix++;

        var edits = new List<Edit>(n + m);
        for (var i = 0; i < prefix; i++) edits.Add(new Edit(Op.Equal, i, i));

        var middle = Myers(a, b, prefix, n - suffix, prefix, m - suffix)
                     ?? FullReplace(prefix, n - suffix, prefix, m - suffix);
        edits.AddRange(middle);

        for (var i = 0; i < suffix; i++) edits.Add(new Edit(Op.Equal, n - suffix + i, m - suffix + i));
        return edits;
    }

    private static List<Edit> FullReplace(int aStart, int aEnd, int bStart, int bEnd)
    {
        var list = new List<Edit>();
        for (var i = aStart; i < aEnd; i++) list.Add(new Edit(Op.Delete, i, -1));
        for (var j = bStart; j < bEnd; j++) list.Add(new Edit(Op.Insert, -1, j));
        return list;
    }

    /// <summary>Myers O((N+M)·D). Devolve null se a distância passar do limite.</summary>
    private static List<Edit>? Myers(string[] a, string[] b, int aStart, int aEnd, int bStart, int bEnd)
    {
        int n = aEnd - aStart, m = bEnd - bStart;
        if (n == 0 && m == 0) return new List<Edit>();
        if (n == 0 || m == 0) return FullReplace(aStart, aEnd, bStart, bEnd);

        var max = Math.Min(n + m, MaxEditDistance);
        var offset = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>(); // estado de v no início de cada passo d, só para k em [-d, d]

        for (var d = 0; d <= max; d++)
        {
            var snapshot = new int[2 * d + 1];
            Array.Copy(v, offset - d, snapshot, 0, 2 * d + 1);
            trace.Add(snapshot);

            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1])
                    ? v[offset + k + 1]
                    : v[offset + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[aStart + x] == b[bStart + y]) { x++; y++; }
                v[offset + k] = x;

                if (x >= n && y >= m)
                    return Backtrack(trace, d, n, m, aStart, bStart);
            }
        }

        return null; // diferença grande demais: quem chamou usa a substituição completa
    }

    private static List<Edit> Backtrack(List<int[]> trace, int dFinal, int n, int m, int aStart, int bStart)
    {
        var reversed = new List<Edit>();
        int x = n, y = m;

        for (var d = dFinal; d > 0; d--)
        {
            var vPrev = trace[d];
            int Get(int k) => vPrev[k + d];

            var k = x - y;
            var prevK = k == -d || (k != d && Get(k - 1) < Get(k + 1)) ? k + 1 : k - 1;
            var prevX = Get(prevK);
            var prevY = prevX - prevK;

            while (x > prevX && y > prevY)
            {
                x--; y--;
                reversed.Add(new Edit(Op.Equal, aStart + x, bStart + y));
            }

            if (x == prevX) { y--; reversed.Add(new Edit(Op.Insert, -1, bStart + y)); }
            else { x--; reversed.Add(new Edit(Op.Delete, aStart + x, -1)); }
        }

        while (x > 0 && y > 0)
        {
            x--; y--;
            reversed.Add(new Edit(Op.Equal, aStart + x, bStart + y));
        }

        reversed.Reverse();
        return reversed;
    }

    private static string Format(List<Edit> edits, string[] a, string[] b)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < edits.Count)
        {
            // Próxima mudança
            while (i < edits.Count && edits[i].Op == Op.Equal) i++;
            if (i >= edits.Count) break;

            var start = Math.Max(0, i - ContextLines);
            var end = i;

            // Junta mudanças separadas por até 2×contexto linhas iguais no mesmo bloco
            while (end < edits.Count)
            {
                if (edits[end].Op != Op.Equal) { end++; continue; }
                var run = end;
                while (run < edits.Count && edits[run].Op == Op.Equal) run++;
                if (run >= edits.Count || run - end > 2 * ContextLines)
                {
                    end = Math.Min(edits.Count, end + ContextLines);
                    break;
                }
                end = run;
            }

            AppendHunk(sb, edits, start, end, a, b);
            i = end;
        }

        return sb.ToString().TrimEnd('\n');
    }

    private static void AppendHunk(StringBuilder sb, List<Edit> edits, int start, int end, string[] a, string[] b)
    {
        int oldCount = 0, newCount = 0, oldStart = -1, newStart = -1;

        // Posição de início: a primeira linha do bloco em cada lado
        for (var i = start; i < end; i++)
        {
            var e = edits[i];
            if (e.Op != Op.Insert) { if (oldStart < 0) oldStart = e.OldIndex; oldCount++; }
            if (e.Op != Op.Delete) { if (newStart < 0) newStart = e.NewIndex; newCount++; }
        }

        // Lado vazio: o git usa a linha anterior ao bloco
        if (oldStart < 0) oldStart = PreviousIndex(edits, start, isOld: true);
        else oldStart += 1;
        if (newStart < 0) newStart = PreviousIndex(edits, start, isOld: false);
        else newStart += 1;

        sb.Append("@@ -").Append(oldStart).Append(',').Append(oldCount)
          .Append(" +").Append(newStart).Append(',').Append(newCount).Append(" @@\n");

        for (var i = start; i < end; i++)
        {
            var e = edits[i];
            switch (e.Op)
            {
                case Op.Equal: sb.Append(' ').Append(a[e.OldIndex]).Append('\n'); break;
                case Op.Delete: sb.Append('-').Append(a[e.OldIndex]).Append('\n'); break;
                case Op.Insert: sb.Append('+').Append(b[e.NewIndex]).Append('\n'); break;
            }
        }
    }

    private static int PreviousIndex(List<Edit> edits, int start, bool isOld)
    {
        for (var i = start - 1; i >= 0; i--)
        {
            var idx = isOld ? edits[i].OldIndex : edits[i].NewIndex;
            if (idx >= 0) return idx + 1;
        }
        return 0;
    }
}

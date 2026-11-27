using System.Text;
using System.Text.RegularExpressions;

namespace MrDescriptionHelper;

public sealed record BuiltDiff(
    string Text,
    IReadOnlyList<string> Blocks,
    IReadOnlyList<string> IncludedFiles,
    IReadOnlyList<string> SkippedFiles);

/// <summary>
/// Turns the GitLab compare response into the text sent to the AI:
/// skips binary and generated files and redacts secrets. It never cuts content.
/// </summary>
public static class DiffBuilder
{
    private static readonly string[] SkippedExtensions =
    {
        ".dll", ".pdb", ".exe", ".nupkg", ".snupkg", ".zip", ".7z", ".p7s", ".cer", ".pfx",
        ".png", ".jpg", ".jpeg", ".gif", ".ico", ".bmp", ".svg", ".pdf",
        ".lock", ".min.js", ".min.css", ".map", ".resources", ".cache"
    };

    private static readonly string[] SkippedFileNames =
    {
        "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "Gemfile.lock", "packages.lock.json"
    };

    private static readonly string[] SkippedSegments =
    {
        "/bin/", "/obj/", "/node_modules/", "/packages/", "/.vs/", "/dist/", "/TestResults/"
    };

    private static readonly Regex[] SecretPatterns =
    {
        // Keys and tokens with a known format
        new(@"sk-ant-[A-Za-z0-9_\-]{10,}", RegexOptions.Compiled),
        new(@"glpat-[A-Za-z0-9_\-]{10,}", RegexOptions.Compiled),
        new(@"gh[pousr]_[A-Za-z0-9]{20,}", RegexOptions.Compiled),
        new(@"AKIA[0-9A-Z]{16}", RegexOptions.Compiled),
        new(@"eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}", RegexOptions.Compiled),
        new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.Compiled),
    };

    private const string SecretKey =
        @"(?<![A-Za-z])(?:password|passwd|pwd|senha|secret|api[_\-]?key|apikey|access[_\-]?token|auth[_\-]?token|client[_\-]?secret|token)";

    // "apiKey": "abc", password = "abc", Senha: 'abc' -> quoted value
    private static readonly Regex QuotedSecret = new(
        $@"(?<key>{SecretKey}[""']?\s*[:=]\s*)(?<quote>[""'])(?<value>[^""'\r\n]{{3,}})\k<quote>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Password=abc; (connection strings and .env): no spaces around "="
    private static readonly Regex InlineSecret = new(
        $@"(?<key>{SecretKey}=)(?<value>[^;""'\s,<>()\[\]{{}}]{{3,}})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // YAML: "  password: abc"
    private static readonly Regex YamlSecret = new(
        $@"(?<key>^[+\- ]?\s*{SecretKey}\s*:\s+)(?<value>[^\s#""'{{\[]\S*)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    public static bool ShouldSkip(GitLabDiff diff, out string reason)
    {
        var path = "/" + (string.IsNullOrEmpty(diff.NewPath) ? diff.OldPath : diff.NewPath).Replace('\\', '/');
        var fileName = Path.GetFileName(path);

        if (diff.GeneratedFile == true) { reason = "generated"; return true; }
        if (SkippedFileNames.Any(n => fileName.Equals(n, StringComparison.OrdinalIgnoreCase))) { reason = "lockfile"; return true; }
        if (SkippedExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase))) { reason = "binary"; return true; }
        if (SkippedSegments.Any(s => path.Contains(s, StringComparison.OrdinalIgnoreCase))) { reason = "build folder"; return true; }

        reason = "";
        return false;
    }

    public static string RedactSecrets(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var result = text;
        foreach (var pattern in SecretPatterns)
            result = pattern.Replace(result, "[REDACTED]");

        result = QuotedSecret.Replace(result, m => IsPlaceholder(m.Groups["value"].Value)
            ? m.Value
            : m.Groups["key"].Value + m.Groups["quote"].Value + "[REDACTED]" + m.Groups["quote"].Value);
        result = InlineSecret.Replace(result, m => IsPlaceholder(m.Groups["value"].Value)
            ? m.Value
            : m.Groups["key"].Value + "[REDACTED]");
        result = YamlSecret.Replace(result, m => IsPlaceholder(m.Groups["value"].Value)
            ? m.Value
            : m.Groups["key"].Value + "[REDACTED]");

        return result;
    }

    // Variable references and empty values are not secrets
    private static bool IsPlaceholder(string value) =>
        value.StartsWith('$') || value.StartsWith('{') || value.StartsWith('%') ||
        value.StartsWith("[REDACTED]", StringComparison.Ordinal) ||
        value.Equals("null", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds the full diff, file by file. Nothing is cut: if the MR is large,
    /// the caller splits the blocks into parts (see <see cref="SplitIntoParts"/>).
    /// </summary>
    public static BuiltDiff Build(GitLabCompareResult compare)
    {
        if (compare.CompareTimeout)
            throw new ApiException(504, L.T("GitLab could not fully compare the branches (timeout). Try again in a moment.", "O GitLab não conseguiu comparar as branches por completo (tempo esgotado). Tente de novo em alguns instantes."));

        var blocks = new List<string>();
        var included = new List<string>();
        var skipped = new List<string>();

        var ordered = compare.Diffs
            .OrderBy(d => Priority(d.NewPath))
            .ThenBy(d => d.NewPath, StringComparer.OrdinalIgnoreCase);

        foreach (var diff in ordered)
        {
            var path = string.IsNullOrEmpty(diff.NewPath) ? diff.OldPath : diff.NewPath;

            if (ShouldSkip(diff, out var reason))
            {
                skipped.Add($"{path} ({reason})");
                continue;
            }

            var header = new StringBuilder($"### {path}");
            if (diff.NewFile) header.Append(" (new)");
            if (diff.DeletedFile) header.Append(" (deleted)");
            if (diff.RenamedFile) header.Append($" (renamed from {diff.OldPath})");

            string block;
            if (!string.IsNullOrEmpty(diff.Diff))
            {
                block = $"{header}\n```diff\n{RedactSecrets(diff.Diff)}\n```\n\n";
            }
            else if (diff.Note is not null)
            {
                block = $"{header}\n[{diff.Note}]\n\n";
            }
            else if (diff.Collapsed || diff.TooLarge)
            {
                // Should not happen: the API recalculates these diffs first. Better to stop than to describe half of it.
                throw new ApiException(502, L.T($"The diff of {path} came back empty from GitLab and was not recalculated. The description was not generated so it would not be incomplete.", $"O diff de {path} veio vazio do GitLab e não foi recalculado. A descrição não foi gerada para não ficar incompleta."));
            }
            else
            {
                block = $"{header}\n[no text changes: empty file or permission change only]\n\n";
            }

            blocks.Add(block);
            included.Add(path);
        }

        return new BuiltDiff(string.Concat(blocks), blocks, included, skipped);
    }

    /// <summary>
    /// Splits the blocks into parts of up to maxChars, losing nothing. A file larger than the limit
    /// is split by lines, and each chunk carries the file name and the chunk number.
    /// </summary>
    public static List<string> SplitIntoParts(IReadOnlyList<string> blocks, int maxChars)
    {
        var pieces = new List<string>();
        foreach (var block in blocks)
        {
            if (block.Length <= maxChars) { pieces.Add(block); continue; }

            var lines = block.Split('\n');
            var title = lines[0];
            var body = lines.Skip(1).ToList();
            var chunks = new List<List<string>>();
            var current = new List<string>();
            var size = 0;
            var budget = Math.Max(1000, maxChars - title.Length - 100);
            foreach (var line in body)
            {
                if (size + line.Length + 1 > budget && current.Count > 0)
                {
                    chunks.Add(current);
                    current = new List<string>();
                    size = 0;
                }
                current.Add(line);
                size += line.Length + 1;
            }
            if (current.Count > 0) chunks.Add(current);

            for (var i = 0; i < chunks.Count; i++)
                pieces.Add($"{title} (chunk {i + 1} of {chunks.Count})\n{string.Join('\n', chunks[i])}\n");
        }

        var parts = new List<string>();
        var sb = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (sb.Length > 0 && sb.Length + piece.Length > maxChars)
            {
                parts.Add(sb.ToString());
                sb.Clear();
            }
            sb.Append(piece);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return parts;
    }

    private static int Priority(string path)
    {
        var p = path.ToLowerInvariant();
        if (p.EndsWith(".resx") || p.EndsWith(".xml") || p.EndsWith(".config") || p.EndsWith(".json")) return 2;
        if (p.EndsWith(".md") || p.EndsWith(".txt")) return 3;
        return 1;
    }
}

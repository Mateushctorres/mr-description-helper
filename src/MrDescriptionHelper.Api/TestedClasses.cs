using System.Text.RegularExpressions;

namespace MrDescriptionHelper;

/// <summary>
/// For each test class in the MR, finds which production class it tests and the namespace where that class is
/// declared. Looks for the class file in the repository (C# convention: class X in X.cs) and reads its namespace.
/// When it cannot be sure (no file, or several candidates with no tie-breaker), the class is left out.
/// </summary>
public sealed class TestedClassResolver(GitLabClient gitLab, ILogger<TestedClassResolver> logger)
{
    private static readonly Regex NamespaceDeclaration = new(@"^\s*namespace\s+([A-Za-z_][\w.]*)", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex TestSuffix = new(@"Tests?$", RegexOptions.Compiled);

    public async Task<List<TestedClass>> ResolveAsync(string projectPath, string headSha, BuiltDiff diff, CancellationToken ct)
    {
        var testFiles = diff.IncludedFiles.Where(PromptBuilder.IsTestFile).ToList();
        if (testFiles.Count == 0) return new();

        List<string> repoFiles;
        try
        {
            repoFiles = await gitLab.ListFilesAsync(projectPath, headSha, ct);
        }
        catch (ApiException ex)
        {
            logger.LogWarning(L.T("Could not list the repository files: {Message}", "Não consegui listar os arquivos do repositório: {Message}"), ex.Message);
            return new();
        }

        // Production classes: .cs files outside test projects and build folders
        var production = repoFiles
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => !PromptBuilder.IsTestFile(f))
            .Where(f => !f.Contains("/obj/") && !f.Contains("/bin/") && !f.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase))
            .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var usingsByFile = PromptBuilder.UsingsByFile(diff);
        var namespaceCache = new Dictionary<string, string?>();
        var result = new List<TestedClass>();

        foreach (var testFile in testFiles)
        {
            var testClass = Path.GetFileNameWithoutExtension(testFile);
            // Only test classes (…Tests/…Test). Helpers, builders and fixtures in the test project do not test a class
            if (!TestSuffix.IsMatch(testClass)) continue;
            var stem = TestSuffix.Replace(testClass, "");

            // Longest production class name that is a prefix of the test name (OrderServiceEdgeCasesTests → OrderService)
            var name = production.Keys
                .Where(k => k.Length > 0 && stem.StartsWith(k, StringComparison.Ordinal))
                .OrderByDescending(k => k.Length)
                .FirstOrDefault();
            if (name is null) continue;

            var candidates = new List<(string File, string Namespace)>();
            foreach (var file in production[name])
            {
                if (!namespaceCache.TryGetValue(file, out var ns))
                {
                    try
                    {
                        var (content, binary) = await gitLab.GetRawFileAsync(projectPath, file, headSha, ct);
                        ns = binary ? null : NamespaceDeclaration.Match(content) is { Success: true } m ? m.Groups[1].Value : null;
                    }
                    catch (ApiException) { ns = null; }
                    namespaceCache[file] = ns;
                }
                if (ns is not null) candidates.Add((file, ns));
            }

            // More than one file with the same name: break the tie with the test file's usings
            if (candidates.Count > 1 && usingsByFile.TryGetValue(testFile, out var usings))
                candidates = candidates.Where(c => usings.Contains(c.Namespace)).ToList();

            if (candidates.Count == 1)
                result.Add(new TestedClass(testClass, name, candidates[0].File, candidates[0].Namespace));
            else
                logger.LogInformation(L.T("Class tested by {Test} not identified with certainty ({Count} candidates).", "Classe testada por {Test} não identificada com certeza ({Count} candidatos)."), testClass, candidates.Count);
        }

        return result;
    }
}

using System.Text.RegularExpressions;

namespace MrDescriptionHelper;

/// <summary>
/// Descobre, para cada classe de teste do MR, qual classe de produção ela testa e em que namespace essa classe
/// é declarada. Procura o arquivo da classe no repositório (convenção do C#: classe X em X.cs) e lê o namespace dele.
/// Quando não dá para ter certeza (nenhum arquivo ou mais de um candidato sem desempate), a classe fica de fora.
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
            logger.LogWarning("Não consegui listar os arquivos do repositório: {Message}", ex.Message);
            return new();
        }

        // Classes de produção: arquivos .cs fora dos projetos de teste e das pastas de build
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
            // Só classes de teste (…Tests/…Test). Helpers, builders e fixtures do projeto de testes não testam uma classe
            if (!TestSuffix.IsMatch(testClass)) continue;
            var stem = TestSuffix.Replace(testClass, "");

            // Maior nome de classe de produção que é prefixo do nome do teste (OrderServiceEdgeCasesTests → OrderService)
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

            // Mais de um arquivo com o mesmo nome: desempata pelos usings do arquivo de teste
            if (candidates.Count > 1 && usingsByFile.TryGetValue(testFile, out var usings))
                candidates = candidates.Where(c => usings.Contains(c.Namespace)).ToList();

            if (candidates.Count == 1)
                result.Add(new TestedClass(testClass, name, candidates[0].File, candidates[0].Namespace));
            else
                logger.LogInformation("Classe testada por {Test} não identificada com certeza ({Count} candidatos).", testClass, candidates.Count);
        }

        return result;
    }
}

using System.Text.RegularExpressions;

namespace MrDescriptionHelper;

/// <summary>
/// Descobre se o MR leva alterações de outros cards: commits que citam outro card e cuja branch ainda não entrou no
/// destino. Os arquivos de cada card vêm da comparação destino → branch do outro card, e não da mensagem dos commits
/// (que pode estar com o card errado).
/// </summary>
public sealed class OtherCardResolver(GitLabClient gitLab, ILogger<OtherCardResolver> logger)
{
    private static readonly Regex AnyIssueKey = new(@"\b([A-Z][A-Z0-9]+-\d+)\b", RegexOptions.Compiled);

    private static bool IsMerge(GitLabCommit c) =>
        c.Title.StartsWith("Merge branch", StringComparison.OrdinalIgnoreCase) ||
        c.Title.StartsWith("Merge remote", StringComparison.OrdinalIgnoreCase);

    public async Task<List<OtherCard>> ResolveAsync(GenerateRequest request, string? issueKey,
        IReadOnlyList<GitLabCommit> commits, IReadOnlyList<string> includedFiles, IReadOnlyList<GitLabDiff> mrDiffs,
        CancellationToken ct)
    {
        // Commits de merge (ex.: "Merge branch 'ABC-456-…' into 'release'") não indicam alteração de outro card
        var keys = commits
            .Where(c => !IsMerge(c))
            .SelectMany(c => AnyIssueKey.Matches(c.Title).Select(m => m.Groups[1].Value))
            .Where(k => k != issueKey)
            .Distinct()
            .OrderBy(k => k)
            .ToList();

        var result = new List<OtherCard>();
        foreach (var key in keys)
        {
            // Destino já é a branch desse card: as alterações dele não entram no diff
            if (ProductProfiles.ExtractIssueKey(request.TargetBranch) == key) continue;

            string? branch = null;
            string? error = null;
            var files = new List<string>();
            var shared = new List<string>();
            var mislabeled = new List<GitLabCommit>();
            try
            {
                branch = (await gitLab.FindBranchesAsync(request.ProjectPath, key, ct)).FirstOrDefault();
                if (branch is not null)
                {
                    var other = await gitLab.CompareAsync(request.ProjectPath, request.TargetBranch, branch, ct);
                    var otherDiffs = other.Diffs.ToDictionary(d => string.IsNullOrEmpty(d.NewPath) ? d.OldPath : d.NewPath, d => d.Diff);
                    files = includedFiles.Where(otherDiffs.ContainsKey).ToList();

                    // Arquivo também alterado por este card: o diff do MR é diferente do diff só do outro card
                    var mrByPath = mrDiffs.GroupBy(d => string.IsNullOrEmpty(d.NewPath) ? d.OldPath : d.NewPath)
                                          .ToDictionary(g => g.Key, g => g.First().Diff);
                    shared = files.Where(f => !mrByPath.TryGetValue(f, out var mine) || string.IsNullOrEmpty(mine) ||
                                              string.IsNullOrEmpty(otherDiffs[f]) || mine != otherDiffs[f]).ToList();

                    // Commit que cita o card mas não está na branch dele: mensagem com o card errado
                    var otherShas = other.Commits.Select(c => c.Id).ToHashSet();
                    mislabeled = commits
                        .Where(c => AnyIssueKey.Matches(c.Title).Any(m => m.Groups[1].Value == key))
                        .Where(c => !otherShas.Contains(c.Id))
                        .Where(c => !c.Title.StartsWith("Merge", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }
            }
            catch (ApiException ex)
            {
                error = ex.Message;
                logger.LogWarning("Não consegui comparar com a branch do card {Key}: {Message}", key, ex.Message);
            }

            if (branch is null && error is null)
                error = $"nenhuma branch começando com \"{key}-\" foi encontrada no GitLab";

            // Branch encontrada, mas nenhum arquivo dela está no diff: o card não contribui com nada neste MR
            if (branch is not null && files.Count == 0) continue;

            result.Add(new OtherCard(key, branch, files, shared, mislabeled, error));
        }
        return result;
    }
}

using System.Text.RegularExpressions;

namespace MrDescriptionHelper;

/// <summary>
/// Finds out whether the MR carries changes from other issues: commits that mention another issue whose branch is not
/// in the target yet. Each issue's files come from comparing target → the other issue's branch, not from the commit
/// messages (which may name the wrong issue).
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
        // Merge commits (e.g. "Merge branch 'ABC-456-…' into 'release'") do not mean changes from another issue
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
            // The target already is that issue's branch: its changes are not in the diff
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

                    // File also changed by this issue: the MR diff differs from the other issue's own diff
                    var mrByPath = mrDiffs.GroupBy(d => string.IsNullOrEmpty(d.NewPath) ? d.OldPath : d.NewPath)
                                          .ToDictionary(g => g.Key, g => g.First().Diff);
                    shared = files.Where(f => !mrByPath.TryGetValue(f, out var mine) || string.IsNullOrEmpty(mine) ||
                                              string.IsNullOrEmpty(otherDiffs[f]) || mine != otherDiffs[f]).ToList();

                    // Commit that mentions the issue but is not in its branch: message with the wrong issue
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
                logger.LogWarning(L.T("Could not compare with the branch of issue {Key}: {Message}", "Não consegui comparar com a branch do card {Key}: {Message}"), key, ex.Message);
            }

            if (branch is null && error is null)
                error = L.T($"no branch starting with \"{key}-\" was found on GitLab", $"nenhuma branch começando com \"{key}-\" foi encontrada no GitLab");

            // Branch found, but none of its files are in the diff: the issue contributes nothing to this MR
            if (branch is not null && files.Count == 0) continue;

            result.Add(new OtherCard(key, branch, files, shared, mislabeled, error));
        }
        return result;
    }
}

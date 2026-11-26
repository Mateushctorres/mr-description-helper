using System.Text.RegularExpressions;

namespace MrDescriptionHelper;

public sealed record EvaluationItem(
    DateTimeOffset GeneratedAt,
    string GeneratorVersion,
    string ProjectPath,
    string SourceBranch,
    string? MergeRequestUrl,
    double? RetainedPercent,
    double? SimilarityPercent,
    decimal EstimatedCostUsd,
    long DurationMs,
    bool DiffTruncated);

/// <summary>Results of one generator version on published MRs.</summary>
public sealed record VersionSummary(
    string Version,
    int MergeRequests,
    double AverageRetainedPercent,
    double AverageSimilarityPercent,
    double PublishedUnchangedPercent);

public sealed record EvaluationReport(
    IReadOnlyList<VersionSummary> ByVersion,
    int Generations,
    int MergeRequestsFound,
    double? AverageRetainedPercent,
    double? AverageSimilarityPercent,
    decimal TotalCostUsd,
    decimal AverageCostUsd,
    double AverageDurationSeconds,
    IReadOnlyList<EvaluationItem> Items);

/// <summary>
/// Compares the generated text with the final MR description.
/// "Retained": share of the generated text that stayed in the MR.
/// "Similarity": how alike the two texts are overall (also penalizes what the dev added).
/// </summary>
public static class TextSimilarity
{
    private const int MaxWords = 1500;

    /// <summary>Similarity from which the MR counts as "published unchanged".</summary>
    public const double UnchangedThreshold = 99.0;
    private static readonly Regex WordRegex = new(@"[\p{L}\p{N}_]+", RegexOptions.Compiled);

    public static (double Retained, double Similarity) Compare(string generated, string final)
    {
        var a = Tokenize(generated);
        var b = Tokenize(final);
        if (a.Length == 0 && b.Length == 0) return (100, 100);
        if (a.Length == 0 || b.Length == 0) return (0, 0);

        var lcs = LongestCommonSubsequence(a, b);
        var retained = 100.0 * lcs / a.Length;
        var similarity = 100.0 * 2 * lcs / (a.Length + b.Length);
        return (Math.Round(retained, 1), Math.Round(similarity, 1));
    }

    private static string[] Tokenize(string text) =>
        WordRegex.Matches(text.ToLowerInvariant())
            .Select(m => m.Value)
            .Take(MaxWords)
            .ToArray();

    private static int LongestCommonSubsequence(string[] a, string[] b)
    {
        // Two-row dynamic programming: O(n*m) time and O(m) memory
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                curr[j] = a[i - 1] == b[j - 1]
                    ? prev[j - 1] + 1
                    : Math.Max(prev[j], curr[j - 1]);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }
}

using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace MrDescriptionHelper;

public sealed record ProductProfile(string Name, string Guidance, string TestsOnlyRisk);

/// <summary>
/// Picks the product profile from the project path on GitLab. Profiles (product context, typical risks,
/// team knowledge) come from the "Team" configuration section, usually in appsettings.Local.json, outside Git.
/// </summary>
public sealed class ProductProfiles(IOptionsMonitor<TeamOptions> options)
{
    private const string DefaultGuidance =
        "Mention behavior, database and integration risks only when they appear in the diff.";

    // The issue key comes at the start of the branch name or title (e.g. "ABC-123-add-tests", "Draft: ABC-123 ...")
    private static readonly Regex IssueKeyRegex = new(@"^\s*(?:draft:\s*)?([A-Z][A-Z0-9]+-\d+)(?![A-Z0-9])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public ProductProfile For(string projectPath)
    {
        var team = options.CurrentValue;
        var p = "/" + projectPath.Trim('/').ToLowerInvariant() + "/";
        var match = team.Profiles.FirstOrDefault(x =>
            !string.IsNullOrWhiteSpace(x.Match) && p.Contains(x.Match.ToLowerInvariant(), StringComparison.Ordinal));

        if (match is null)
            return new ProductProfile(
                string.IsNullOrWhiteSpace(team.DefaultProductName) ? projectPath : team.DefaultProductName,
                DefaultGuidance,
                "");

        return new ProductProfile(
            string.IsNullOrWhiteSpace(match.Name) ? projectPath : match.Name,
            match.Guidance.Count == 0 ? DefaultGuidance : string.Join("\n", match.Guidance),
            match.TestsOnlyRisk);
    }

    /// <summary>Extracts the issue key (e.g. ABC-123) from the start of the branch name or title.</summary>
    /// <remarks>"release-20261013" has no key: the text must start with the key.</remarks>
    public static string? ExtractIssueKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = IssueKeyRegex.Match(text.ToUpperInvariant());
        return m.Success ? m.Groups[1].Value : null;
    }
}

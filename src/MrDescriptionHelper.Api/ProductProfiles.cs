using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace MrDescriptionHelper;

public sealed record ProductProfile(string Name, string Guidance, string TestsOnlyRisk);

/// <summary>
/// Escolhe o perfil de produto pelo caminho do projeto no GitLab. Os perfis (contexto do produto, riscos típicos,
/// conhecimento do time) vêm da seção "Team" da configuração, normalmente no appsettings.Local.json, fora do Git.
/// </summary>
public sealed class ProductProfiles(IOptionsMonitor<TeamOptions> options)
{
    public const string DefaultTestsOnlyRisk =
        "Diff apenas de testes: nenhuma alteração em rotas, contratos de API, consultas ao banco ou integrações externas.";

    private const string DefaultGuidance =
        "Cite riscos de comportamento, banco de dados e integrações somente quando aparecerem no diff.";

    // A chave do card vem no início do nome da branch ou do título (ex.: "ABC-123-criar-testes", "Draft: ABC-123 ...")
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
                DefaultTestsOnlyRisk);

        return new ProductProfile(
            string.IsNullOrWhiteSpace(match.Name) ? projectPath : match.Name,
            match.Guidance.Count == 0 ? DefaultGuidance : string.Join("\n", match.Guidance),
            string.IsNullOrWhiteSpace(match.TestsOnlyRisk) ? DefaultTestsOnlyRisk : match.TestsOnlyRisk);
    }

    /// <summary>Extrai a chave do card (ex.: ABC-123) do início do nome da branch ou do título.</summary>
    /// <remarks>"release-20261013" não tem chave: o texto precisa começar pela chave.</remarks>
    public static string? ExtractIssueKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = IssueKeyRegex.Match(text.ToUpperInvariant());
        return m.Success ? m.Groups[1].Value : null;
    }
}

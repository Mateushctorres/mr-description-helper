namespace MrDescriptionHelper;

/// <summary>
/// Checks run by the API after generation. They become warnings in the panel, outside the description text.
/// </summary>
public static class ReviewChecks
{
    private static readonly string[] CiPatterns =
    {
        ".gitlab-ci.yml", ".gitlab/", ".github/workflows/", "azure-pipelines", "Jenkinsfile"
    };

    private static readonly System.Text.RegularExpressions.Regex AnyIssueKey = new(
        @"\b([A-Z][A-Z0-9]+-\d+)\b", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static List<string> Warnings(string description, IReadOnlyList<string> includedFiles,
        IReadOnlyList<GitLabCommit>? commits = null, string? issueKey = null, IReadOnlyList<OtherCard>? otherCards = null)
    {
        var warnings = new List<string>();

        foreach (var card in otherCards?.Where(c => c.Branch is null) ?? Enumerable.Empty<OtherCard>())
            warnings.Add(L.T($"The MR includes commits from issue {card.Key}, but its files could not be separated: {card.LookupError}.", $"O MR inclui commits do card {card.Key}, mas não consegui separar os arquivos dele: {card.LookupError}."));

        // Other issues found by branch: the description already splits by issue; only mislabeled commits are left to warn about
        if (otherCards is { Count: > 0 } && otherCards.All(c => c.Branch is not null))
        {
            foreach (var card in otherCards)
            {
                warnings.Add(L.T($"The MR includes the changes of issue {card.Key} (branch {card.Branch}). The description splits the files by issue.", $"O MR inclui as alterações do card {card.Key} (branch {card.Branch}). A descrição separa os arquivos por card."));
                if (card.MislabeledCommits.Count > 0)
                    warnings.Add(L.T($"Commits that mention {card.Key} but are not in its branch (the message probably has the wrong issue): ", $"Commits que citam {card.Key} mas não estão na branch dele (mensagem provavelmente com o card errado): ") +
                                 string.Join("; ", card.MislabeledCommits.Select(c => $"{c.ShortId} \"{c.Title}\"")) + ".");
            }
        }
        if (otherCards is { Count: > 0 })
            commits = null; // other issues already reported above

        // Commits that mention another issue: branch created from another unmerged branch, or a message with the wrong issue
        if (commits is not null && issueKey is not null)
        {
            var foreign = commits
                .Where(c => !c.Title.StartsWith("Merge branch", StringComparison.OrdinalIgnoreCase))
                .Select(c => (Commit: c, Keys: AnyIssueKey.Matches(c.Title).Select(m => m.Groups[1].Value).Distinct().ToList()))
                .Where(x => x.Keys.Count > 0 && !x.Keys.Contains(issueKey))
                .ToList();
            if (foreign.Count > 0)
            {
                var keys = foreign.SelectMany(x => x.Keys).Distinct().OrderBy(k => k);
                var list = string.Join("; ", foreign.Take(5).Select(x => $"{x.Commit.ShortId} \"{x.Commit.Title}\""));
                warnings.Add(L.T(
                    $"The MR has commits that mention another issue ({string.Join(", ", keys)}): {list}. " +
                    "If this branch depends on another unmerged branch, use that branch as the target and generate again. " +
                    "If the commit belongs to this issue, its message has the wrong issue.",
                    $"O MR tem commits que citam outro card ({string.Join(", ", keys)}): {list}. " +
                    "Se esta branch depende de outra ainda não mergeada, use a branch dela como destino e gere de novo. " +
                    "Se o commit é deste card, a mensagem está com o card errado."));
            }
        }

        var ci = includedFiles
            .Where(f => CiPatterns.Any(p => ("/" + f.Replace('\\', '/')).Contains(p, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (ci.Count > 0)
            warnings.Add(L.T($"The MR changes the CI configuration ({string.Join(", ", ci)}). Check whether this change belongs in it.", $"O MR altera a configuração de CI ({string.Join(", ", ci)}). Confira se essa mudança deveria fazer parte dele."));

        var missing = includedFiles
            .Where(f => !PromptBuilder.IsTestFile(f))
            .Where(f => !description.Contains(Stem(f), StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (missing.Count > 0)
            warnings.Add(L.T($"Changed files the description does not mention: {string.Join(", ", missing.Select(Path.GetFileName))}. Check whether something was left out.", $"Arquivos alterados que a descrição não cita: {string.Join(", ", missing.Select(Path.GetFileName))}. Confira se algo ficou de fora."));

        return warnings;
    }

    /// <summary>Name used to look for the file in the text: "message.pt-BR.resx" → "message", ".gitlab-ci.yml" → "gitlab-ci".</summary>
    public static string Stem(string path)
    {
        var name = Path.GetFileName(path.Replace('\\', '/')).TrimStart('.');
        var dot = name.IndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }
}

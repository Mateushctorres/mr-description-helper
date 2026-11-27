using System.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace MrDescriptionHelper;

public sealed class DescriptionService(
    GitLabClient gitLab,
    JiraClient jira,
    ILlmClient claude,
    GenerationLog log,
    IMemoryCache cache,
    IOptions<DiffOptions> diffOptions,
    TestedClassResolver testedClassResolver,
    OtherCardResolver otherCardResolver,
    ProductProfiles profiles,
    IOptionsMonitor<TeamOptions> team,
    ILogger<DescriptionService> logger)
{
    public async Task<GenerateResponse> GenerateAsync(GenerateRequest request, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var lang = (team.CurrentValue.AllowLanguageChoice ? OutputLanguage.Parse(request.Language) : null)
                   ?? OutputLanguage.Parse(team.CurrentValue.Language) ?? OutputLanguage.English;

        // from = target and to = source: GitLab compares from the point where the branch left the target
        var compare = await gitLab.CompareAsync(request.ProjectPath, request.TargetBranch, request.SourceBranch, ct);
        if (compare.CompareSameRef || compare.Diffs.Count == 0)
            throw new ApiException(422, L.T("There are no differences between the branches. Check that the source has commits that are not in the target yet.", "Não há diferenças entre as branches. Confira se a origem tem commits que ainda não estão no destino."));

        var headSha = compare.Commit?.Id ?? "";
        var issueKey = ProductProfiles.ExtractIssueKey(request.SourceBranch);
        var titleKey = ProductProfiles.ExtractIssueKey(request.Title);
        var mismatch = issueKey is not null && titleKey is not null && issueKey != titleKey;

        var cacheKey = $"{request.ProjectPath}|{request.TargetBranch}|{request.SourceBranch}|{headSha}|{claude.Model}|{GeneratorInfo.Version}|{lang.Code}";
        if (!request.Regenerate && cache.TryGetValue(cacheKey, out GenerateResponse? cached) && cached is not null)
        {
            // The title warning depends on the current title, so it is recalculated
            return cached with
            {
                TitleIssueKey = titleKey,
                IssueKeyMismatch = mismatch,
                FromCache = true,
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }

        var profile = profiles.For(request.ProjectPath);
        await RecalculateCollapsedDiffsAsync(request, compare, ct);
        var diff = DiffBuilder.Build(compare);
        if (diff.IncludedFiles.Count == 0)
            throw new ApiException(422, L.T("Every change is in skipped files (binary, generated or build output). There is nothing to describe.", "Todas as alterações são em arquivos ignorados (binários, gerados ou de build). Não há o que descrever."));

        var issue = issueKey is null ? null : await jira.GetIssueAsync(issueKey, ct);
        var system = PromptBuilder.SystemPrompt(profile, team.CurrentValue, lang);
        int inputTokens = 0, outputTokens = 0;

        // Large MR: analyze the full diff in parts and generate the description from the notes of all of them
        var parts = diff.Text.Length <= diffOptions.Value.MaxCharsPerCall
            ? new List<string>()
            : DiffBuilder.SplitIntoParts(diff.Blocks, diffOptions.Value.MaxCharsPerCall);

        List<string>? notes = null;
        if (parts.Count > 1)
        {
            logger.LogInformation(L.T("Large MR ({Chars} diff characters): analyzing in {Parts} parts.", "MR grande ({Chars} caracteres de diff): analisando em {Parts} partes."), diff.Text.Length, parts.Count);
            notes = new List<string>();
            for (var i = 0; i < parts.Count; i++)
            {
                var partResult = await claude.CompleteAsync(
                    PromptBuilder.PartSystemPrompt,
                    PromptBuilder.PartUserPrompt(request, parts[i], i + 1, parts.Count),
                    ct);
                if (string.IsNullOrWhiteSpace(partResult.Text))
                    throw new ApiException(502, L.T($"The AI returned an empty response for part {i + 1} of {parts.Count}. Try generating again.", $"A IA devolveu uma resposta vazia na parte {i + 1} de {parts.Count}. Tente gerar de novo."));
                notes.Add(partResult.Text);
                inputTokens += partResult.InputTokens;
                outputTokens += partResult.OutputTokens;
            }
        }

        var testedClasses = await testedClassResolver.ResolveAsync(request.ProjectPath, headSha, diff, ct);
        var otherCards = await otherCardResolver.ResolveAsync(request, issueKey, compare.Commits, diff.IncludedFiles, compare.Diffs, ct);
        var user = PromptBuilder.UserPrompt(request, issueKey, issue, compare.Commits, diff, notes, testedClasses, otherCards);
        var result = await claude.CompleteAsync(system, user, ct);
        if (string.IsNullOrWhiteSpace(result.Text))
            throw new ApiException(502, L.T("The AI returned an empty response. Try generating again.", "A IA devolveu uma resposta vazia. Tente gerar de novo."));
        inputTokens += result.InputTokens;
        outputTokens += result.OutputTokens;

        // Behaviors marked by the author in the tests: added with the exact text of the comments
        var description = result.Text;
        var behaviorsRisk = PromptBuilder.RegisteredBehaviorsRisk(PromptBuilder.RegisteredBehaviors(diff), lang);
        if (behaviorsRisk is not null)
            description = PromptBuilder.AppendRisk(description, behaviorsRisk, lang);

        stopwatch.Stop();
        var cost = claude.EstimateCost(inputTokens, outputTokens);
        var id = Guid.NewGuid().ToString("N")[..12];
        var partCount = Math.Max(1, parts.Count);

        var response = new GenerateResponse(
            Description: description,
            IssueKey: issueKey,
            TitleIssueKey: titleKey,
            IssueKeyMismatch: mismatch,
            Warnings: ReviewChecks.Warnings(description, diff.IncludedFiles, compare.Commits, issueKey, otherCards),
            DiffTruncated: false,
            TestsOnly: PromptBuilder.IsTestsOnly(diff.IncludedFiles),
            Parts: partCount,
            FilesIncluded: diff.IncludedFiles.Count,
            FilesSkipped: diff.SkippedFiles.Count,
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            EstimatedCostUsd: cost,
            DurationMs: stopwatch.ElapsedMilliseconds,
            FromCache: false,
            Model: claude.Model,
            Provider: claude.Provider,
            GeneratorVersion: GeneratorInfo.Version,
            GenerationId: id,
            Language: lang.Code);

        cache.Set(cacheKey, response, TimeSpan.FromHours(12));

        await log.AppendAsync(new GenerationRecord
        {
            Id = id,
            Timestamp = DateTimeOffset.UtcNow,
            ProjectPath = request.ProjectPath,
            SourceBranch = request.SourceBranch,
            TargetBranch = request.TargetBranch,
            HeadSha = headSha,
            IssueKey = issueKey,
            Model = claude.Model,
            Provider = claude.Provider,
            GeneratorVersion = GeneratorInfo.Version,
            Language = lang.Code,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            EstimatedCostUsd = cost,
            DurationMs = stopwatch.ElapsedMilliseconds,
            DiffTruncated = false,
            FilesIncluded = diff.IncludedFiles.Count,
            FilesSkipped = diff.SkippedFiles.Count,
            Description = description
        }, ct);

        logger.LogInformation(
            L.T("Description generated for {Project} {Source} -> {Target} ({Language}): {Files} files, {Parts} part(s), {In}+{Out} tokens, US$ {Cost}, {Ms} ms", "Descrição gerada para {Project} {Source} -> {Target} ({Language}): {Files} arquivos, {Parts} parte(s), {In}+{Out} tokens, US$ {Cost}, {Ms} ms"),
            request.ProjectPath, request.SourceBranch, request.TargetBranch, lang.Code,
            diff.IncludedFiles.Count, partCount, inputTokens, outputTokens, cost, stopwatch.ElapsedMilliseconds);

        return response;
    }

    /// <summary>
    /// GitLab "collapses" large diffs and returns them empty. For those files, the API fetches both versions
    /// (where the branch left the target, and on the source branch) and computes the diff itself.
    /// If any file cannot be read, generation stops with an error: it never goes on with an incomplete diff.
    /// </summary>
    private async Task RecalculateCollapsedDiffsAsync(GenerateRequest request, GitLabCompareResult compare, CancellationToken ct)
    {
        var pending = compare.Diffs
            .Where(d => string.IsNullOrEmpty(d.Diff) && (d.Collapsed || d.TooLarge))
            .Where(d => !DiffBuilder.ShouldSkip(d, out _))
            .ToList();
        if (pending.Count == 0) return;

        var headSha = compare.Commit?.Id;
        if (string.IsNullOrEmpty(headSha))
            throw new ApiException(502, L.T("GitLab did not return the last commit of the source branch.", "O GitLab não informou o último commit da branch de origem."));
        var baseSha = await gitLab.GetMergeBaseAsync(request.ProjectPath, request.TargetBranch, request.SourceBranch, ct);

        using var limiter = new SemaphoreSlim(4);
        await Task.WhenAll(pending.Select(async d =>
        {
            await limiter.WaitAsync(ct);
            try
            {
                var (oldText, oldBinary) = d.NewFile
                    ? ("", false)
                    : await gitLab.GetRawFileAsync(request.ProjectPath, d.OldPath, baseSha, ct);
                var (newText, newBinary) = d.DeletedFile
                    ? ("", false)
                    : await gitLab.GetRawFileAsync(request.ProjectPath, d.NewPath, headSha, ct);

                if (oldBinary || newBinary)
                {
                    d.Note = "binary file changed";
                }
                else
                {
                    var unified = LineDiff.Unified(oldText.TrimStart('\uFEFF'), newText.TrimStart('\uFEFF'));
                    if (string.IsNullOrEmpty(unified))
                        d.Note = "no content changes (line endings or encoding only)";
                    else
                        d.Diff = unified;
                }
                d.Reconstructed = true;
            }
            finally
            {
                limiter.Release();
            }
        }));

        logger.LogInformation(L.T("Diffs collapsed by GitLab: {Count} recalculated by the API.", "Diffs recolhidos pelo GitLab: {Count} recalculados pela API."), pending.Count);
    }

    /// <summary>For each generation, finds the MR created from it and measures how much of the text was kept.</summary>
    public async Task<EvaluationReport> EvaluateAsync(CancellationToken ct)
    {
        var records = await log.ReadAllAsync(ct);

        // Several generations for the same branch (regenerate): the last one before the MR counts
        var latest = records
            .GroupBy(r => (r.ProjectPath, r.SourceBranch, r.TargetBranch))
            .Select(g => g.OrderBy(r => r.Timestamp).Last())
            .OrderBy(r => r.Timestamp)
            .ToList();

        var items = new List<EvaluationItem>();
        foreach (var r in latest)
        {
            GitLabMergeRequest? mr = null;
            try
            {
                mr = await gitLab.FindMergeRequestAsync(r.ProjectPath, r.SourceBranch, r.TargetBranch, r.Timestamp, ct);
            }
            catch (ApiException ex)
            {
                logger.LogWarning(L.T("Could not fetch the MR of {Branch}: {Message}", "Não foi possível buscar o MR de {Branch}: {Message}"), r.SourceBranch, ex.Message);
            }

            double? retained = null, similarity = null;
            if (mr is not null)
                (retained, similarity) = TextSimilarity.Compare(r.Description, mr.Description ?? "");

            items.Add(new EvaluationItem(
                r.Timestamp, string.IsNullOrEmpty(r.GeneratorVersion) ? "?" : r.GeneratorVersion,
                r.ProjectPath, r.SourceBranch, mr?.WebUrl,
                retained, similarity, r.EstimatedCostUsd, r.DurationMs, r.DiffTruncated));
        }

        var withMr = items.Where(i => i.RetainedPercent is not null).ToList();
        var byVersion = withMr
            .GroupBy(i => i.GeneratorVersion)
            .OrderBy(g => System.Version.TryParse(g.Key, out var v) ? v : new System.Version(0, 0))
            .Select(g => new VersionSummary(
                g.Key,
                g.Count(),
                Math.Round(g.Average(i => i.RetainedPercent!.Value), 1),
                Math.Round(g.Average(i => i.SimilarityPercent!.Value), 1),
                Math.Round(100.0 * g.Count(i => i.SimilarityPercent >= TextSimilarity.UnchangedThreshold) / g.Count(), 1)))
            .ToList();

        return new EvaluationReport(
            ByVersion: byVersion,
            Generations: records.Count,
            MergeRequestsFound: withMr.Count,
            AverageRetainedPercent: withMr.Count == 0 ? null : Math.Round(withMr.Average(i => i.RetainedPercent!.Value), 1),
            AverageSimilarityPercent: withMr.Count == 0 ? null : Math.Round(withMr.Average(i => i.SimilarityPercent!.Value), 1),
            TotalCostUsd: records.Sum(r => r.EstimatedCostUsd),
            AverageCostUsd: records.Count == 0 ? 0 : Math.Round(records.Average(r => r.EstimatedCostUsd), 6),
            AverageDurationSeconds: records.Count == 0 ? 0 : Math.Round(records.Average(r => r.DurationMs) / 1000.0, 1),
            Items: items);
    }
}

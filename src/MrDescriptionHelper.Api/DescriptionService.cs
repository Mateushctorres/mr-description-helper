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

        // from = destino e to = origem: o GitLab compara a partir do ponto em que a branch saiu do destino
        var compare = await gitLab.CompareAsync(request.ProjectPath, request.TargetBranch, request.SourceBranch, ct);
        if (compare.CompareSameRef || compare.Diffs.Count == 0)
            throw new ApiException(422, "Não há diferenças entre as branches. Confira se a origem tem commits que ainda não estão no destino.");

        var headSha = compare.Commit?.Id ?? "";
        var issueKey = ProductProfiles.ExtractIssueKey(request.SourceBranch);
        var titleKey = ProductProfiles.ExtractIssueKey(request.Title);
        var mismatch = issueKey is not null && titleKey is not null && issueKey != titleKey;

        var cacheKey = $"{request.ProjectPath}|{request.TargetBranch}|{request.SourceBranch}|{headSha}|{claude.Model}|{GeneratorInfo.Version}";
        if (!request.Regenerate && cache.TryGetValue(cacheKey, out GenerateResponse? cached) && cached is not null)
        {
            // O aviso de título depende do título atual, então é recalculado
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
            throw new ApiException(422, "Todas as alterações são em arquivos ignorados (binários, gerados ou de build). Não há o que descrever.");

        var issue = issueKey is null ? null : await jira.GetIssueAsync(issueKey, ct);
        var system = PromptBuilder.SystemPrompt(profile, team.CurrentValue);
        int inputTokens = 0, outputTokens = 0;

        // MR grande: analisa o diff completo em partes e gera a descrição a partir das notas de todas elas
        var parts = diff.Text.Length <= diffOptions.Value.MaxCharsPerCall
            ? new List<string>()
            : DiffBuilder.SplitIntoParts(diff.Blocks, diffOptions.Value.MaxCharsPerCall);

        List<string>? notes = null;
        if (parts.Count > 1)
        {
            logger.LogInformation("MR grande ({Chars} caracteres de diff): analisando em {Parts} partes.", diff.Text.Length, parts.Count);
            notes = new List<string>();
            for (var i = 0; i < parts.Count; i++)
            {
                var partResult = await claude.CompleteAsync(
                    PromptBuilder.PartSystemPrompt,
                    PromptBuilder.PartUserPrompt(request, parts[i], i + 1, parts.Count),
                    ct);
                if (string.IsNullOrWhiteSpace(partResult.Text))
                    throw new ApiException(502, $"A IA devolveu uma resposta vazia na parte {i + 1} de {parts.Count}. Tente gerar de novo.");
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
            throw new ApiException(502, "A IA devolveu uma resposta vazia. Tente gerar de novo.");
        inputTokens += result.InputTokens;
        outputTokens += result.OutputTokens;

        // Comportamentos marcados pelo autor nos testes: entram com o texto exato dos comentários
        var description = result.Text;
        var behaviorsRisk = PromptBuilder.RegisteredBehaviorsRisk(PromptBuilder.RegisteredBehaviors(diff));
        if (behaviorsRisk is not null)
            description = PromptBuilder.AppendRisk(description, behaviorsRisk);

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
            GenerationId: id);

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
            "Descrição gerada para {Project} {Source} -> {Target}: {Files} arquivos, {Parts} parte(s), {In}+{Out} tokens, US$ {Cost}, {Ms} ms",
            request.ProjectPath, request.SourceBranch, request.TargetBranch,
            diff.IncludedFiles.Count, partCount, inputTokens, outputTokens, cost, stopwatch.ElapsedMilliseconds);

        return response;
    }

    /// <summary>
    /// O GitLab "recolhe" diffs grandes e os devolve vazios. Para esses arquivos, a API busca as duas
    /// versões (no ponto em que a branch saiu do destino e na branch de origem) e calcula o diff ela mesma.
    /// Se algum arquivo não puder ser lido, a geração para com erro: nunca segue com diff incompleto.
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
            throw new ApiException(502, "O GitLab não informou o último commit da branch de origem.");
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
                    d.Note = "arquivo binário alterado";
                }
                else
                {
                    var unified = LineDiff.Unified(oldText.TrimStart('\uFEFF'), newText.TrimStart('\uFEFF'));
                    if (string.IsNullOrEmpty(unified))
                        d.Note = "sem alterações de conteúdo (só fim de linha ou codificação)";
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

        logger.LogInformation("Diffs recolhidos pelo GitLab: {Count} recalculados pela API.", pending.Count);
    }

    /// <summary>Para cada geração, procura o MR criado a partir dela e mede quanto do texto foi mantido.</summary>
    public async Task<EvaluationReport> EvaluateAsync(CancellationToken ct)
    {
        var records = await log.ReadAllAsync(ct);

        // Várias gerações para a mesma branch (regenerar): vale a última antes do MR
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
                logger.LogWarning("Não foi possível buscar o MR de {Branch}: {Message}", r.SourceBranch, ex.Message);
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

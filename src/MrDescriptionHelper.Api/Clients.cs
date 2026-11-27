using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace MrDescriptionHelper;

public sealed class ApiException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

// ---------------------------------------------------------------- GitLab

public sealed class GitLabClient(HttpClient http, IOptions<GitLabOptions> options)
{
    private readonly GitLabOptions _options = options.Value;

    private HttpRequestMessage NewRequest(string relativeUrl)
    {
        if (string.IsNullOrWhiteSpace(_options.Token))
            throw new ApiException(500, L.T("GitLab token not configured. Run setup.ps1 or set GitLab:Token in the user secrets.", "Token do GitLab não configurado. Rode o setup.ps1 ou defina GitLab:Token nos user secrets."));

        var request = new HttpRequestMessage(HttpMethod.Get, $"{_options.BaseUrl.TrimEnd('/')}/api/v4/{relativeUrl}");
        request.Headers.Add("PRIVATE-TOKEN", _options.Token);
        return request;
    }

    public async Task<GitLabCompareResult> CompareAsync(string projectPath, string from, string to, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/compare" +
                  $"?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}";
        return await SendAsync<GitLabCompareResult>(url, ct);
    }

    /// <summary>Every file of the repository at a reference (paginated tree API).</summary>
    public async Task<List<string>> ListFilesAsync(string projectPath, string reference, CancellationToken ct)
    {
        var files = new List<string>();
        for (var page = 1; page <= 1000; page++)
        {
            var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/tree" +
                      $"?recursive=true&per_page=100&page={page}&ref={Uri.EscapeDataString(reference)}";
            var items = await SendAsync<List<GitLabTreeItem>>(url, ct);
            files.AddRange(items.Where(i => i.Type == "blob").Select(i => i.Path));
            if (items.Count < 100) break;
        }
        return files;
    }

    /// <summary>Branches whose name starts with the issue key (e.g. "ABC-123-…").</summary>
    public async Task<List<string>> FindBranchesAsync(string projectPath, string issueKey, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/branches" +
                  $"?search={Uri.EscapeDataString("^" + issueKey + "-")}&per_page=10";
        List<GitLabBranch> branches;
        try { branches = await SendAsync<List<GitLabBranch>>(url, ct); }
        catch (ApiException ex) when (ex.StatusCode is 502 or 404)
        {
            throw new ApiException(ex.StatusCode,
                L.T($"GitLab did not allow listing branches ({ex.Message}). Probably a missing permission: give the GitLab token Read on Branch", $"o GitLab não deixou listar as branches ({ex.Message}). Provável falta de permissão: dê Read em Branch no token do GitLab"));
        }
        return branches.Select(b => b.Name).ToList();
    }

    /// <summary>Commit where the source branch left the target (the same point compare uses).</summary>
    public async Task<string> GetMergeBaseAsync(string projectPath, string target, string source, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/merge_base" +
                  $"?refs[]={Uri.EscapeDataString(target)}&refs[]={Uri.EscapeDataString(source)}";
        var commit = await SendAsync<GitLabCommit>(url, ct);
        if (string.IsNullOrEmpty(commit.Id))
            throw new ApiException(502, L.T("GitLab did not return the point where the branch left the target (merge base).", "O GitLab não informou o ponto em que a branch saiu do destino (merge base)."));
        return commit.Id;
    }

    public const int MaxRawFileBytes = 5 * 1024 * 1024;

    /// <summary>
    /// Full content of a file at a reference (branch or commit).
    /// Returns IsBinary = true for non-text files. Failures become errors: it never returns partial content.
    /// </summary>
    public async Task<(string Content, bool IsBinary)> GetRawFileAsync(string projectPath, string filePath, string reference, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/files/{Uri.EscapeDataString(filePath)}/raw" +
                  $"?ref={Uri.EscapeDataString(reference)}";
        using var request = NewRequest(url);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new ApiException(502, L.T($"The GitLab token is not allowed to read the content of {filePath}. Check the Read permission on Code/Repository.", $"O token do GitLab não tem permissão para ler o conteúdo de {filePath}. Confira a permissão Read em Code/Repository."));
        if (!response.IsSuccessStatusCode)
            throw new ApiException(502, L.T($"Could not read {filePath} ({reference}) on GitLab: {(int)response.StatusCode}. Without it, the diff would be incomplete.", $"Não consegui ler {filePath} ({reference}) no GitLab: {(int)response.StatusCode}. Sem ele, o diff ficaria incompleto."));

        if (response.Content.Headers.ContentLength is > MaxRawFileBytes)
            throw new ApiException(422, L.T($"{filePath} is larger than 5 MB. Files this size are not analyzed.", $"{filePath} tem mais de 5 MB. Arquivos desse tamanho não são analisados."));

        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > MaxRawFileBytes)
            throw new ApiException(422, L.T($"{filePath} is larger than 5 MB. Files this size are not analyzed.", $"{filePath} tem mais de 5 MB. Arquivos desse tamanho não são analisados."));

        // NUL byte in the first 8 KB: the same rule git uses for binary files
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).IndexOf((byte)0) >= 0)
            return ("", true);

        return (Encoding.UTF8.GetString(bytes), false);
    }

    public async Task<GitLabMergeRequest?> FindMergeRequestAsync(string projectPath, string source, string target, DateTimeOffset createdAfter, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/merge_requests" +
                  $"?source_branch={Uri.EscapeDataString(source)}&target_branch={Uri.EscapeDataString(target)}" +
                  $"&state=all&order_by=created_at&sort=asc&per_page=20";
        var list = await SendAsync<List<GitLabMergeRequest>>(url, ct);
        // The first MR created after the generation is the one that came from that screen
        return list.FirstOrDefault(mr => mr.CreatedAt >= createdAfter.AddMinutes(-1));
    }

    private async Task<T> SendAsync<T>(string url, CancellationToken ct)
    {
        using var request = NewRequest(url);
        using var response = await http.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ApiException(502, L.T("GitLab rejected the token (401). Check that it exists, has not expired and has read permissions.", "O GitLab recusou o token (401). Confira se ele existe, não expirou e tem permissão de leitura."));
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ApiException(404, L.T("Project or branch not found on GitLab. Check that the source branch has been pushed.", "Projeto ou branch não encontrado no GitLab. Confira se a branch de origem já foi enviada (push)."));
        if (!response.IsSuccessStatusCode)
            throw new ApiException(502, L.T($"GitLab error: {(int)response.StatusCode} {response.ReasonPhrase}", $"Erro do GitLab: {(int)response.StatusCode} {response.ReasonPhrase}"));

        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
               ?? throw new ApiException(502, L.T("Empty response from GitLab.", "Resposta vazia do GitLab."));
    }
}

// ---------------------------------------------------------------- Jira (opcional)

public sealed class JiraClient(HttpClient http, IOptions<JiraOptions> options, ILogger<JiraClient> logger)
{
    private readonly JiraOptions _options = options.Value;

    public async Task<JiraIssue?> GetIssueAsync(string key, CancellationToken ct)
    {
        if (!_options.IsConfigured) return null;

        try
        {
            // API v2 returns the description as text, simpler than the ADF format of v3
            var url = $"{_options.BaseUrl.TrimEnd('/')}/rest/api/2/issue/{Uri.EscapeDataString(key)}?fields=summary,description";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.Email}:{_options.ApiToken}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);

            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(L.T("Jira returned {Status} for {Key}; continuing without the issue.", "Jira respondeu {Status} para {Key}; seguindo sem o card."), (int)response.StatusCode, key);
                return null;
            }

            var json = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            var fields = json?["fields"];
            return new JiraIssue(
                key,
                fields?["summary"]?.GetValue<string>() ?? "",
                fields?["description"] is JsonValue v && v.TryGetValue<string>(out var d) ? d : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The issue is extra context: if it fails, the description is based on the diff only
            logger.LogWarning(ex, L.T("Failed to fetch issue {Key} from Jira; continuing without it.", "Falha ao buscar o card {Key} no Jira; seguindo sem ele."), key);
            return null;
        }
    }
}

// ---------------------------------------------------------------- Claude

public sealed record ClaudeResult(string Text, int InputTokens, int OutputTokens);

/// <summary>Paid Anthropic API (Claude Console). Optional: the default is Claude Code with your subscription.</summary>
public sealed class ClaudeClient(HttpClient http, IOptions<AnthropicOptions> options) : ILlmClient
{
    private readonly AnthropicOptions _options = options.Value;

    public string Provider => "Api";
    public string Model => _options.Model;

    public async Task<ClaudeResult> CompleteAsync(string system, string user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new ApiException(500, L.T("Anthropic API key not configured. To use your subscription, set Llm:Provider to ClaudeCode in appsettings.json.", "Chave da Anthropic não configurada. Para usar a assinatura, defina Llm:Provider como ClaudeCode no appsettings.json."));

        var payload = new
        {
            model = _options.Model,
            max_tokens = _options.MaxOutputTokens,
            system,
            messages = new[] { new { role = "user", content = user } }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_options.BaseUrl.TrimEnd('/')}/v1/messages")
        {
            // StringContent sends Content-Length (JsonContent would use chunked transfer)
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-api-key", _options.ApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");

        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            var detail = TryGetErrorMessage(body) ?? response.ReasonPhrase;
            throw new ApiException(502, L.T($"Anthropic API error ({(int)response.StatusCode}): {detail}", $"Erro da API da Anthropic ({(int)response.StatusCode}): {detail}"));
        }

        var json = JsonNode.Parse(body)!;
        var text = string.Concat(
            (json["content"]?.AsArray() ?? new JsonArray())
                .Where(block => block?["type"]?.GetValue<string>() == "text")
                .Select(block => block!["text"]!.GetValue<string>()));

        return new ClaudeResult(
            text.Trim(),
            json["usage"]?["input_tokens"]?.GetValue<int>() ?? 0,
            json["usage"]?["output_tokens"]?.GetValue<int>() ?? 0);
    }

    public decimal EstimateCost(int inputTokens, int outputTokens) =>
        Math.Round(
            inputTokens / 1_000_000m * _options.InputPricePerMTok +
            outputTokens / 1_000_000m * _options.OutputPricePerMTok, 6);

    private static string? TryGetErrorMessage(string body)
    {
        try { return JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>(); }
        catch (JsonException) { return null; }
    }
}

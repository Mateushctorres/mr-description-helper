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
            throw new ApiException(500, "Token do GitLab não configurado. Rode o setup.ps1 ou defina GitLab:Token nos user secrets.");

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

    /// <summary>Commit em que a branch de origem saiu do destino (o mesmo ponto que o compare usa).</summary>
    /// <summary>Todos os arquivos do repositório em uma referência (lista paginada da API de árvore).</summary>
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

    /// <summary>Branches cujo nome começa com o card (ex.: "ABC-123-…").</summary>
    public async Task<List<string>> FindBranchesAsync(string projectPath, string issueKey, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/branches" +
                  $"?search={Uri.EscapeDataString("^" + issueKey + "-")}&per_page=10";
        List<GitLabBranch> branches;
        try { branches = await SendAsync<List<GitLabBranch>>(url, ct); }
        catch (ApiException ex) when (ex.StatusCode is 502 or 404)
        {
            throw new ApiException(ex.StatusCode,
                $"o GitLab não deixou listar as branches ({ex.Message}). Provável falta de permissão: dê Read em Branch no token do GitLab");
        }
        return branches.Select(b => b.Name).ToList();
    }

    public async Task<string> GetMergeBaseAsync(string projectPath, string target, string source, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/merge_base" +
                  $"?refs[]={Uri.EscapeDataString(target)}&refs[]={Uri.EscapeDataString(source)}";
        var commit = await SendAsync<GitLabCommit>(url, ct);
        if (string.IsNullOrEmpty(commit.Id))
            throw new ApiException(502, "O GitLab não informou o ponto em que a branch saiu do destino (merge base).");
        return commit.Id;
    }

    public const int MaxRawFileBytes = 5 * 1024 * 1024;

    /// <summary>
    /// Conteúdo completo de um arquivo em uma referência (branch ou commit).
    /// Devolve IsBinary = true para arquivos que não são texto. Falhas viram erro: nunca devolve conteúdo parcial.
    /// </summary>
    public async Task<(string Content, bool IsBinary)> GetRawFileAsync(string projectPath, string filePath, string reference, CancellationToken ct)
    {
        var url = $"projects/{Uri.EscapeDataString(projectPath)}/repository/files/{Uri.EscapeDataString(filePath)}/raw" +
                  $"?ref={Uri.EscapeDataString(reference)}";
        using var request = NewRequest(url);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new ApiException(502, $"O token do GitLab não tem permissão para ler o conteúdo de {filePath}. Confira a permissão Read em Code/Repository.");
        if (!response.IsSuccessStatusCode)
            throw new ApiException(502, $"Não consegui ler {filePath} ({reference}) no GitLab: {(int)response.StatusCode}. Sem ele, o diff ficaria incompleto.");

        if (response.Content.Headers.ContentLength is > MaxRawFileBytes)
            throw new ApiException(422, $"{filePath} tem mais de 5 MB. Arquivos desse tamanho não são analisados.");

        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > MaxRawFileBytes)
            throw new ApiException(422, $"{filePath} tem mais de 5 MB. Arquivos desse tamanho não são analisados.");

        // Byte nulo nos primeiros 8 KB: mesmo critério do git para arquivo binário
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
        // O primeiro MR criado depois da geração é o que nasceu daquela tela
        return list.FirstOrDefault(mr => mr.CreatedAt >= createdAfter.AddMinutes(-1));
    }

    private async Task<T> SendAsync<T>(string url, CancellationToken ct)
    {
        using var request = NewRequest(url);
        using var response = await http.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ApiException(502, "O GitLab recusou o token (401). Confira se ele existe, não expirou e tem o escopo read_api.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ApiException(404, "Projeto ou branch não encontrado no GitLab. Confira se a branch de origem já foi enviada (push).");
        if (!response.IsSuccessStatusCode)
            throw new ApiException(502, $"Erro do GitLab: {(int)response.StatusCode} {response.ReasonPhrase}");

        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
               ?? throw new ApiException(502, "Resposta vazia do GitLab.");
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
            // API v2 devolve a descrição em texto, mais simples que o formato ADF da v3
            var url = $"{_options.BaseUrl.TrimEnd('/')}/rest/api/2/issue/{Uri.EscapeDataString(key)}?fields=summary,description";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.Email}:{_options.ApiToken}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);

            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Jira respondeu {Status} para {Key}; seguindo sem o card.", (int)response.StatusCode, key);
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
            // O card é contexto extra: se falhar, a descrição sai só com o diff
            logger.LogWarning(ex, "Falha ao buscar o card {Key} no Jira; seguindo sem ele.", key);
            return null;
        }
    }
}

// ---------------------------------------------------------------- Claude

public sealed record ClaudeResult(string Text, int InputTokens, int OutputTokens);

/// <summary>API paga da Anthropic (Claude Console). Opcional: o padrão é o Claude Code da assinatura.</summary>
public sealed class ClaudeClient(HttpClient http, IOptions<AnthropicOptions> options) : ILlmClient
{
    private readonly AnthropicOptions _options = options.Value;

    public string Provider => "Api";
    public string Model => _options.Model;

    public async Task<ClaudeResult> CompleteAsync(string system, string user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new ApiException(500, "Chave da Anthropic não configurada. Para usar a assinatura, defina Llm:Provider como ClaudeCode no appsettings.json.");

        var payload = new
        {
            model = _options.Model,
            max_tokens = _options.MaxOutputTokens,
            system,
            messages = new[] { new { role = "user", content = user } }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_options.BaseUrl.TrimEnd('/')}/v1/messages")
        {
            // StringContent envia Content-Length (JsonContent usaria envio em partes)
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-api-key", _options.ApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");

        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            var detail = TryGetErrorMessage(body) ?? response.ReasonPhrase;
            throw new ApiException(502, $"Erro da API da Anthropic ({(int)response.StatusCode}): {detail}");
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

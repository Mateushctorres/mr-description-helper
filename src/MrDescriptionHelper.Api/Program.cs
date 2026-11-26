using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using MrDescriptionHelper;

var builder = WebApplication.CreateBuilder(args);

// Configuração do time (prefixo dos projetos, perfis, glossário): appsettings.Local.json, fora do Git
// Entra logo depois do appsettings.json, para que variáveis de ambiente e user secrets continuem valendo mais
var localJson = new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource
{
    Path = "appsettings.Local.json", Optional = true, ReloadOnChange = true
};
var lastJson = builder.Configuration.Sources.ToList()
    .FindLastIndex(s => s is Microsoft.Extensions.Configuration.Json.JsonConfigurationSource);
builder.Configuration.Sources.Insert(lastJson + 1, localJson);
// Os segredos ficam nos user secrets do .NET (fora do código e da extensão)
builder.Configuration.AddUserSecrets<Program>(optional: true);

builder.Services.Configure<HelperOptions>(builder.Configuration.GetSection("Helper"));
builder.Services.Configure<GitLabOptions>(builder.Configuration.GetSection("GitLab"));
builder.Services.Configure<LlmOptions>(builder.Configuration.GetSection("Llm"));
builder.Services.Configure<ClaudeCodeOptions>(builder.Configuration.GetSection("ClaudeCode"));
builder.Services.Configure<AnthropicOptions>(builder.Configuration.GetSection("Anthropic"));
builder.Services.Configure<JiraOptions>(builder.Configuration.GetSection("Jira"));
builder.Services.Configure<DiffOptions>(builder.Configuration.GetSection("Diff"));
builder.Services.Configure<TeamOptions>(builder.Configuration.GetSection("Team"));

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<GenerationLog>();
builder.Services.AddHttpClient<GitLabClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient<JiraClient>(c => c.Timeout = TimeSpan.FromSeconds(10));
var provider = builder.Configuration["Llm:Provider"] ?? "ClaudeCode";
if (provider.Equals("Api", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<ClaudeClient>(c => c.Timeout = TimeSpan.FromSeconds(300));
    builder.Services.AddTransient<ILlmClient>(sp => sp.GetRequiredService<ClaudeClient>());
}
else
{
    builder.Services.AddSingleton<ILlmClient, ClaudeCodeClient>();
}
builder.Services.AddSingleton<ProductProfiles>();
builder.Services.AddTransient<TestedClassResolver>();
builder.Services.AddTransient<OtherCardResolver>();
builder.Services.AddTransient<DescriptionService>();

var app = builder.Build();

var helper = app.Services.GetRequiredService<IOptions<HelperOptions>>().Value;
if (string.IsNullOrWhiteSpace(helper.LocalToken))
{
    app.Logger.LogError("Helper:LocalToken não configurado. Rode o setup.ps1 antes de iniciar a API.");
    return;
}
if (string.IsNullOrWhiteSpace(helper.AllowedProjectPrefix.Trim('/')))
{
    app.Logger.LogError("Helper:AllowedProjectPrefix não configurado. Rode o setup.ps1 ou preencha o appsettings.Local.json.");
    return;
}

// Toda chamada precisa do token da extensão. Como é um header customizado, páginas comuns
// não conseguem enviá-lo para cá sem uma liberação de CORS (que esta API não dá).
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/health")
    {
        await next();
        return;
    }

    var provided = context.Request.Headers["X-Helper-Token"].FirstOrDefault();
    // O relatório pode ser aberto direto no navegador, por isso aceita o token na URL
    if (provided is null && context.Request.Path == "/api/report")
        provided = context.Request.Query["token"].FirstOrDefault();

    if (provided is null || !FixedTimeEquals(provided, helper.LocalToken))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "Token local inválido. Confira o token nas opções da extensão." });
        return;
    }

    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// Usado pela tela de opções da extensão para conferir URL e token
app.MapGet("/api/ping", () => Results.Ok(new { status = "ok" }));

app.MapPost("/api/describe", async (GenerateRequest request, DescriptionService service, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.ProjectPath) ||
        string.IsNullOrWhiteSpace(request.SourceBranch) ||
        string.IsNullOrWhiteSpace(request.TargetBranch))
        return Error(400, "Informe o projeto e as branches de origem e destino.");

    var projectPath = request.ProjectPath.Trim('/');
    var prefix = helper.AllowedProjectPrefix.Trim('/') + "/";
    if (!(projectPath + "/").StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        return Error(403, $"Projeto fora do escopo configurado ({prefix}).");

    try
    {
        var response = await service.GenerateAsync(request with { ProjectPath = projectPath }, ct);
        return Results.Ok(response);
    }
    catch (ApiException ex)
    {
        return Error(ex.StatusCode, ex.Message);
    }
    catch (TaskCanceledException) when (!ct.IsCancellationRequested)
    {
        return Error(504, "O GitLab ou a IA demoraram demais para responder. Tente de novo.");
    }
    catch (HttpRequestException ex)
    {
        app.Logger.LogError(ex, "Falha de rede");
        return Error(502, "Falha de rede ao chamar o GitLab, o Jira ou a IA. Confira sua conexão.");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Erro inesperado");
        return Error(500, $"Erro inesperado na API local: {ex.Message}");
    }
});

app.MapGet("/api/report", async (DescriptionService service, CancellationToken ct) =>
    Results.Ok(await service.EvaluateAsync(ct)));

app.Logger.LogInformation("Gerando com: {Provider} ({Model})", app.Services.GetRequiredService<ILlmClient>().Provider, app.Services.GetRequiredService<ILlmClient>().Model);
app.Logger.LogInformation("Projetos aceitos: {Prefix}", helper.AllowedProjectPrefix);
app.Logger.LogInformation("Log das gerações: {Path}", app.Services.GetRequiredService<GenerationLog>().FilePath);
app.Run();

static IResult Error(int status, string message) =>
    Results.Json(new { error = message }, statusCode: status);

static bool FixedTimeEquals(string a, string b) =>
    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

public partial class Program;

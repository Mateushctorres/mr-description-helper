using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using MrDescriptionHelper;

var builder = WebApplication.CreateBuilder(args);

// Team configuration (project prefix, profiles, glossary): appsettings.Local.json, outside Git
// Added right after appsettings.json, so environment variables and user secrets still take precedence
var localJson = new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource
{
    Path = "appsettings.Local.json", Optional = true, ReloadOnChange = true
};
var lastJson = builder.Configuration.Sources.ToList()
    .FindLastIndex(s => s is Microsoft.Extensions.Configuration.Json.JsonConfigurationSource);
builder.Configuration.Sources.Insert(lastJson + 1, localJson);
// Secrets live in the .NET user secrets (outside the code and the extension)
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
    app.Logger.LogError("Helper:LocalToken is not configured. Run setup.ps1 before starting the API.");
    return;
}
if (string.IsNullOrWhiteSpace(helper.AllowedProjectPrefix.Trim('/')))
{
    app.Logger.LogError("Helper:AllowedProjectPrefix is not configured. Run setup.ps1 or fill in appsettings.Local.json.");
    return;
}

// Every call needs the extension token. Since it is a custom header, regular web pages cannot
// send it here without a CORS allowance (which this API does not give).
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/health")
    {
        await next();
        return;
    }

    var provided = context.Request.Headers["X-Helper-Token"].FirstOrDefault();
    // The report can be opened straight in the browser, so it accepts the token in the URL
    if (provided is null && context.Request.Path == "/api/report")
        provided = context.Request.Query["token"].FirstOrDefault();

    if (provided is null || !FixedTimeEquals(provided, helper.LocalToken))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "Invalid local token. Check the token in the extension options." });
        return;
    }

    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// Used by the extension options page to check the URL and token
app.MapGet("/api/ping", () => Results.Ok(new { status = "ok" }));

app.MapPost("/api/describe", async (GenerateRequest request, DescriptionService service, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.ProjectPath) ||
        string.IsNullOrWhiteSpace(request.SourceBranch) ||
        string.IsNullOrWhiteSpace(request.TargetBranch))
        return Error(400, "Provide the project and the source and target branches.");

    var projectPath = request.ProjectPath.Trim('/');
    if (!string.IsNullOrWhiteSpace(request.Language) && OutputLanguage.Parse(request.Language) is null)
        return Error(400, $"Unsupported language \"{request.Language}\". Use pt-BR, en or es.");

    var prefix = helper.AllowedProjectPrefix.Trim('/') + "/";
    if (!(projectPath + "/").StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        return Error(403, $"Project outside the configured scope ({prefix}).");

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
        return Error(504, "GitLab or the AI took too long to respond. Try again.");
    }
    catch (HttpRequestException ex)
    {
        app.Logger.LogError(ex, "Network failure");
        return Error(502, "Network failure calling GitLab, Jira or the AI. Check your connection.");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Erro inesperado");
        return Error(500, $"Erro inesperado na API local: {ex.Message}");
    }
});

app.MapGet("/api/report", async (DescriptionService service, CancellationToken ct) =>
    Results.Ok(await service.EvaluateAsync(ct)));

app.Logger.LogInformation("Generating with: {Provider} ({Model})", app.Services.GetRequiredService<ILlmClient>().Provider, app.Services.GetRequiredService<ILlmClient>().Model);
app.Logger.LogInformation("Accepted projects: {Prefix}", helper.AllowedProjectPrefix);
app.Logger.LogInformation("Generation log: {Path}", app.Services.GetRequiredService<GenerationLog>().FilePath);
app.Run();

static IResult Error(int status, string message) =>
    Results.Json(new { error = message }, statusCode: status);

static bool FixedTimeEquals(string a, string b) =>
    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

public partial class Program;

namespace MrDescriptionHelper;

public sealed class HelperOptions
{
    /// <summary>Token shared with the extension. Keeps other websites from calling the local API.</summary>
    public string LocalToken { get; set; } = "";

    /// <summary>Only projects with this prefix are accepted (e.g. "my-group/my-projects/"). Required.</summary>
    public string AllowedProjectPrefix { get; set; } = "";

    /// <summary>Folder for the generation log (relative to the API folder).</summary>
    public string DataDirectory { get; set; } = "data";
}

public sealed class LlmOptions
{
    /// <summary>ClaudeCode (your Claude subscription, no extra cost) or Api (Claude Console, pay per use).</summary>
    public string Provider { get; set; } = "ClaudeCode";
}

public sealed class GitLabOptions
{
    public string BaseUrl { get; set; } = "https://gitlab.com";
    public string Token { get; set; } = "";
}

public sealed class AnthropicOptions
{
    public string BaseUrl { get; set; } = "https://api.anthropic.com";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "claude-haiku-5-5";
    public int MaxOutputTokens { get; set; } = 1500;
    public decimal InputPricePerMTok { get; set; } = 0.10m;
    public decimal OutputPricePerMTok { get; set; } = 0.50m;
}

public sealed class JiraOptions
{
    public string BaseUrl { get; set; } = "";
    public string Email { get; set; } = "";
    public string ApiToken { get; set; } = "";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(Email) &&
        !string.IsNullOrWhiteSpace(ApiToken);
}

public sealed class DiffOptions
{
    /// <summary>
    /// Maximum diff size per AI call (~65k tokens). Larger MRs are analyzed in parts,
    /// always with the full diff: nothing is cut.
    /// </summary>
    public int MaxCharsPerCall { get; set; } = 250_000;
}

/// <summary>Team and product context sent in the prompt. Lives in appsettings.Local.json (outside Git).</summary>
public sealed class TeamOptions
{
    /// <summary>Who reads the descriptions, in Portuguese, e.g. "o time de desenvolvimento da Empresa X".</summary>
    public string Name { get; set; } = "";

    /// <summary>Description language when the extension does not send one: pt-BR, en or es.</summary>
    public string Language { get; set; } = "en";

    /// <summary>False: the extension hides the language option and the API always uses Language.</summary>
    public bool AllowLanguageChoice { get; set; } = true;

    /// <summary>Product name when no profile matches the project.</summary>
    public string DefaultProductName { get; set; } = "";

    /// <summary>Domain terms and how to write them in Portuguese (one line per item).</summary>
    public List<string> Glossary { get; set; } = [];

    /// <summary>Profiles per product. The first one whose Match appears in the project path is used.</summary>
    public List<ProductProfileOptions> Profiles { get; set; } = [];
}

public sealed class ProductProfileOptions
{
    /// <summary>Part of the project path on GitLab, e.g. "/backend/".</summary>
    public string Match { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Product context, typical risks and team knowledge (one line per item).</summary>
    public List<string> Guidance { get; set; } = [];

    /// <summary>Fixed Risks line for tests-only MRs. Empty uses the default line.</summary>
    public string TestsOnlyRisk { get; set; } = "";
}

namespace MrDescriptionHelper;

public sealed class HelperOptions
{
    /// <summary>Token compartilhado com a extensão. Impede que outros sites chamem a API local.</summary>
    public string LocalToken { get; set; } = "";

    /// <summary>Só projetos com este prefixo são aceitos (ex.: "meu-grupo/meus-projetos/"). Obrigatório.</summary>
    public string AllowedProjectPrefix { get; set; } = "";

    /// <summary>Pasta onde fica o log das gerações (relativa à pasta da API).</summary>
    public string DataDirectory { get; set; } = "data";
}

public sealed class LlmOptions
{
    /// <summary>ClaudeCode (assinatura Pro, sem custo extra) ou Api (Claude Console, pago por uso).</summary>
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
    /// Tamanho máximo de diff por chamada à IA (~65 mil tokens). MRs maiores são analisados em partes,
    /// sempre com o diff completo: nada é cortado.
    /// </summary>
    public int MaxCharsPerCall { get; set; } = 250_000;
}

/// <summary>Contexto do time e dos produtos, enviado no prompt. Fica no appsettings.Local.json (fora do Git).</summary>
public sealed class TeamOptions
{
    /// <summary>Quem recebe as descrições, ex.: "o time de desenvolvimento da Empresa X".</summary>
    public string Name { get; set; } = "";

    /// <summary>Nome do produto quando nenhum perfil casa com o projeto.</summary>
    public string DefaultProductName { get; set; } = "";

    /// <summary>Termos do domínio e como escrevê-los em português (uma linha por item).</summary>
    public List<string> Glossary { get; set; } = [];

    /// <summary>Perfis por produto. O primeiro cujo Match aparece no caminho do projeto é usado.</summary>
    public List<ProductProfileOptions> Profiles { get; set; } = [];
}

public sealed class ProductProfileOptions
{
    /// <summary>Trecho do caminho do projeto no GitLab, ex.: "/backend/".</summary>
    public string Match { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Contexto do produto, riscos típicos e conhecimento do time (uma linha por item).</summary>
    public List<string> Guidance { get; set; } = [];

    /// <summary>Linha fixa de Riscos em MR só de testes. Vazio usa a linha padrão.</summary>
    public string TestsOnlyRisk { get; set; } = "";
}

namespace MrDescriptionHelper;

/// <summary>
/// Language the description is written in, with the fixed texts the API and the prompt use for it
/// (section headings, fixed sentences, the risk item built by the API).
/// </summary>
public sealed record OutputLanguage(
    string Code,
    string Name,
    string Summary,
    string WhatChanged,
    string Risks,
    string HowToTest,
    string None,
    string TestsOnlySummary,
    string TestsOnlyRisk,
    string RunTests,
    string RunChangedNamespaces,
    string IncludedInThisMr,
    string RegisteredBehaviorsHeader,
    string ExampleLine,
    string NaturalExample)
{
    public static readonly OutputLanguage PortugueseBr = new(
        "pt-BR",
        "Brazilian Portuguese",
        "Resumo",
        "O que mudou",
        "Riscos e pontos de atenção",
        "Como testar",
        "Nenhum.",
        "Adiciona <total tests from the facts> testes unitários para <tested production namespaces, from the facts> (pasta <test folder, from the facts>, card <issue>). Não há alteração de código de produção.",
        "Diff apenas de testes: nenhuma alteração em rotas, contratos de API, consultas ao banco ou integrações externas.",
        "Rodar `dotnet test <test project from the facts>` na branch `<source branch>`.",
        "Para rodar só os namespaces alterados: `dotnet test <test project> --filter \"<filter from the facts>\"`.",
        "(incluído neste MR)",
        "- Comportamentos de produção que os testes registram (não corrigidos neste MR):",
        "- **OrderService** (`OrderServiceTests`): antes vazio, agora com 70 testes de consulta, persistência, descontos e parcelas.",
        "\"tipos não mapeados ignorados\", not \"ignorância de None\"");

    public static readonly OutputLanguage English = new(
        "en",
        "English",
        "Summary",
        "What changed",
        "Risks and points of attention",
        "How to test",
        "None.",
        "Adds <total tests from the facts> unit tests for <tested production namespaces, from the facts> (folder <test folder, from the facts>, issue <issue>). No production code changes.",
        "Tests-only diff: no changes to routes, API contracts, database queries or external integrations.",
        "Run `dotnet test <test project from the facts>` on branch `<source branch>`.",
        "To run only the changed namespaces: `dotnet test <test project> --filter \"<filter from the facts>\"`.",
        "(included in this MR)",
        "- Production behaviors recorded by the tests (not fixed in this MR):",
        "- **OrderService** (`OrderServiceTests`): previously empty, now with 70 tests for queries, persistence, discounts and installments.",
        "\"unmapped types are ignored\", not \"ignorance of None\"");

    public static readonly OutputLanguage Spanish = new(
        "es",
        "Spanish",
        "Resumen",
        "Qué cambió",
        "Riesgos y puntos de atención",
        "Cómo probar",
        "Ninguno.",
        "Agrega <total tests from the facts> pruebas unitarias para <tested production namespaces, from the facts> (carpeta <test folder, from the facts>, tarjeta <issue>). No hay cambios en el código de producción.",
        "Diff solo de pruebas: sin cambios en rutas, contratos de API, consultas a la base de datos ni integraciones externas.",
        "Ejecutar `dotnet test <test project from the facts>` en la branch `<source branch>`.",
        "Para ejecutar solo los namespaces modificados: `dotnet test <test project> --filter \"<filter from the facts>\"`.",
        "(incluida en este MR)",
        "- Comportamientos de producción que registran las pruebas (no corregidos en este MR):",
        "- **OrderService** (`OrderServiceTests`): antes vacío, ahora con 70 pruebas de consulta, persistencia, descuentos y cuotas.",
        "\"tipos no mapeados ignorados\", not \"ignorancia de None\"");

    public static readonly IReadOnlyList<OutputLanguage> All = [PortugueseBr, English, Spanish];

    /// <summary>Accepts "pt-BR", "pt", "ptbr", "en", "en-US", "es", "es-ES"... Returns null for anything else.</summary>
    public static OutputLanguage? Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var c = code.Trim().ToLowerInvariant().Replace('_', '-');
        if (c is "pt" or "ptbr" || c.StartsWith("pt-")) return PortugueseBr;
        if (c == "en" || c.StartsWith("en-")) return English;
        if (c == "es" || c.StartsWith("es-")) return Spanish;
        return null;
    }
}

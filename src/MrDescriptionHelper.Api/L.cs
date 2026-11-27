namespace MrDescriptionHelper;

/// <summary>
/// Interface language of the API messages (errors, panel warnings, logs). It follows Team:Language:
/// Portuguese for pt-BR, English otherwise.
/// </summary>
public static class L
{
    public static bool Portuguese { get; set; }

    public static void Configure(string? teamLanguage) =>
        Portuguese = OutputLanguage.Parse(teamLanguage) == OutputLanguage.PortugueseBr;

    /// <summary>Picks the English or the Portuguese text.</summary>
    public static string T(string en, string pt) => Portuguese ? pt : en;
}

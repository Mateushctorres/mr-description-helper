using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace MrDescriptionHelper;

/// <summary>Quem gera o texto: a API paga da Anthropic ou o Claude Code da sua assinatura.</summary>
public interface ILlmClient
{
    string Provider { get; }
    string Model { get; }
    Task<ClaudeResult> CompleteAsync(string system, string user, CancellationToken ct);

    /// <summary>Custo extra em dólares. Na assinatura, é zero: o uso sai dos limites do plano.</summary>
    decimal EstimateCost(int inputTokens, int outputTokens);
}

public sealed class ClaudeCodeOptions
{
    /// <summary>Comando do Claude Code. "claude" funciona se ele estiver no PATH.</summary>
    public string Command { get; set; } = "claude";

    /// <summary>Alias do modelo: haiku, sonnet ou opus.</summary>
    public string Model { get; set; } = "haiku";

    public int TimeoutSeconds { get; set; } = 300;
}

/// <summary>
/// Gera o texto com "claude -p", usando o login do Claude Code (assinatura Pro).
/// Roda numa pasta vazia, sem ferramentas, sem MCP, sem comandos e sem salvar a sessão:
/// o modelo só lê o prompt e devolve texto.
/// </summary>
public sealed class ClaudeCodeClient(IOptions<ClaudeCodeOptions> options, IOptions<HelperOptions> helper, IHostEnvironment env)
    : ILlmClient
{
    private readonly ClaudeCodeOptions _options = options.Value;

    public string Provider => "ClaudeCode";
    public string Model => _options.Model;
    public decimal EstimateCost(int inputTokens, int outputTokens) => 0m;

    public async Task<ClaudeResult> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var dataDir = Path.IsPathRooted(helper.Value.DataDirectory)
            ? helper.Value.DataDirectory
            : Path.Combine(env.ContentRootPath, helper.Value.DataDirectory);

        // Pasta vazia: o Claude Code não encontra CLAUDE.md, hooks nem .mcp.json de projeto nenhum
        var workDir = Path.Combine(dataDir, "claude-workdir");
        Directory.CreateDirectory(workDir);

        var systemFile = Path.Combine(Path.GetTempPath(), $"mr-helper-system-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(systemFile, system, new UTF8Encoding(false), ct);

        try
        {
            var args = new List<string>
            {
                "-p",
                "--output-format", "json",
                "--model", _options.Model,
                "--system-prompt-file", systemFile,
                "--tools", "",
                "--disallowedTools", "mcp__*",
                "--strict-mcp-config",
                "--setting-sources", "project",
                "--disable-slash-commands",
                "--no-session-persistence",
                "--max-turns", "1",
            };

            var (exitCode, stdout, stderr) = await RunAsync(args, user, workDir, ct);
            return Parse(exitCode, stdout, stderr);
        }
        finally
        {
            try { File.Delete(systemFile); } catch (IOException) { /* arquivo temporário */ }
        }
    }

    internal static ClaudeResult Parse(int exitCode, string stdout, string stderr)
    {
        JsonNode? json = null;
        try { json = JsonNode.Parse(stdout.Trim()); }
        catch (Exception) when (exitCode != 0 || string.IsNullOrWhiteSpace(stdout)) { /* trata abaixo */ }
        catch (Exception)
        {
            throw new ApiException(502, "O Claude Code devolveu uma resposta que não é JSON. Atualize o Claude Code e tente de novo.");
        }

        var result = json?["result"]?.GetValue<string>() ?? "";
        var isError = json?["is_error"]?.GetValue<bool>() ?? false;

        if (json is null || isError || exitCode != 0)
        {
            var detail = FirstNonEmpty(result, stderr, stdout);
            if (detail.Contains("login", StringComparison.OrdinalIgnoreCase) ||
                detail.Contains("authenticat", StringComparison.OrdinalIgnoreCase))
                throw new ApiException(502, "O Claude Code não está logado. Rode \"claude\" no terminal, faça /login com sua conta Pro e tente de novo.");
            if (detail.Contains("limit", StringComparison.OrdinalIgnoreCase))
                throw new ApiException(429, $"Limite de uso da assinatura atingido: {Truncate(detail)}");
            throw new ApiException(502, $"O Claude Code falhou: {Truncate(detail)}");
        }

        var usage = json["usage"];
        int Tokens(string name) => usage?[name]?.GetValue<int>() ?? 0;
        var input = Tokens("input_tokens") + Tokens("cache_read_input_tokens") + Tokens("cache_creation_input_tokens");

        return new ClaudeResult(result.Trim(), input, Tokens("output_tokens"));
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        List<string> args, string stdin, string workDir, CancellationToken ct)
    {
        var start = BuildStartInfo(args);
        start.WorkingDirectory = workDir;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        start.StandardInputEncoding = new UTF8Encoding(false);
        // Garante que o login da assinatura seja usado, mesmo se houver uma chave de API no ambiente
        start.Environment.Remove("ANTHROPIC_API_KEY");

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new ApiException(500,
                $"Não encontrei o Claude Code (\"{_options.Command}\"). Confira se \"claude --version\" funciona no terminal " +
                "ou informe o caminho completo em ClaudeCode:Command no appsettings.json.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteAsync(stdin.AsMemory(), ct);
        process.StandardInput.Close();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            throw new ApiException(504, $"O Claude Code passou de {_options.TimeoutSeconds}s sem responder.");
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>
    /// No Windows, o Claude Code pode estar instalado como claude.exe (instalador nativo)
    /// ou claude.cmd (npm). O .cmd só roda pelo cmd.exe.
    /// </summary>
    private ProcessStartInfo BuildStartInfo(List<string> args)
    {
        var command = _options.Command;
        if (!OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo(command);
            args.ForEach(psi.ArgumentList.Add);
            return psi;
        }

        var resolved = ResolveOnWindows(command) ?? command;
        if (resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            // cmd /s /c "<comando com argumentos entre aspas>"
            var line = string.Join(' ', new[] { resolved }.Concat(args).Select(QuoteForCmd));
            return new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"{line}\"" };
        }

        var exe = new ProcessStartInfo(resolved);
        args.ForEach(exe.ArgumentList.Add);
        return exe;
    }

    private static string? ResolveOnWindows(string command)
    {
        if (Path.IsPathRooted(command)) return File.Exists(command) ? command : null;

        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var extensions = Path.HasExtension(command) ? new[] { "" } : new[] { ".exe", ".cmd", ".bat" };
        foreach (var dir in dirs)
        foreach (var ext in extensions)
        {
            var candidate = Path.Combine(dir.Trim('"'), command + ext);
            if (File.Exists(candidate)) return candidate;
        }

        // Instalador nativo do Claude Code
        var native = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        return File.Exists(native) ? native : null;
    }

    private static string QuoteForCmd(string arg) =>
        arg.Length > 0 && arg.All(c => char.IsLetterOrDigit(c) || "-_./:\\*=".Contains(c))
            ? arg
            : "\"" + arg.Replace("\"", "\\\"") + "\"";

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "sem detalhes";

    private static string Truncate(string text) => text.Length > 300 ? text[..300] + "…" : text;
}

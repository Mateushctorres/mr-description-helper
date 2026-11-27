using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace MrDescriptionHelper;

/// <summary>What generates the text: the paid Anthropic API or Claude Code with your subscription.</summary>
public interface ILlmClient
{
    string Provider { get; }
    string Model { get; }
    Task<ClaudeResult> CompleteAsync(string system, string user, CancellationToken ct);

    /// <summary>Extra cost in dollars. With the subscription it is zero: usage comes out of the plan limits.</summary>
    decimal EstimateCost(int inputTokens, int outputTokens);
}

public sealed class ClaudeCodeOptions
{
    /// <summary>Claude Code command. "claude" works if it is on the PATH.</summary>
    public string Command { get; set; } = "claude";

    /// <summary>Model alias: haiku, sonnet or opus.</summary>
    public string Model { get; set; } = "haiku";

    public int TimeoutSeconds { get; set; } = 300;
}

/// <summary>
/// Generates the text with "claude -p", using the Claude Code login (your subscription).
/// Runs in an empty folder, with no tools, no MCP, no commands and no saved session:
/// the model only reads the prompt and returns text.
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

        // Empty folder: Claude Code finds no project CLAUDE.md, hooks or .mcp.json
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
            try { File.Delete(systemFile); } catch (IOException) { /* temporary file */ }
        }
    }

    internal static ClaudeResult Parse(int exitCode, string stdout, string stderr)
    {
        JsonNode? json = null;
        try { json = JsonNode.Parse(stdout.Trim()); }
        catch (Exception) when (exitCode != 0 || string.IsNullOrWhiteSpace(stdout)) { /* trata abaixo */ }
        catch (Exception)
        {
            throw new ApiException(502, L.T("Claude Code returned a response that is not JSON. Update Claude Code and try again.", "O Claude Code devolveu uma resposta que não é JSON. Atualize o Claude Code e tente de novo."));
        }

        var result = json?["result"]?.GetValue<string>() ?? "";
        var isError = json?["is_error"]?.GetValue<bool>() ?? false;

        if (json is null || isError || exitCode != 0)
        {
            var detail = FirstNonEmpty(result, stderr, stdout);
            if (detail.Contains("login", StringComparison.OrdinalIgnoreCase) ||
                detail.Contains("authenticat", StringComparison.OrdinalIgnoreCase))
                throw new ApiException(502, L.T("Claude Code is not logged in. Run \"claude\" in a terminal, use /login with your account and try again.", "O Claude Code não está logado. Rode \"claude\" no terminal, faça /login com sua conta e tente de novo."));
            if (detail.Contains("limit", StringComparison.OrdinalIgnoreCase))
                throw new ApiException(429, L.T($"Subscription usage limit reached: {Truncate(detail)}", $"Limite de uso da assinatura atingido: {Truncate(detail)}"));
            throw new ApiException(502, L.T($"Claude Code failed: {Truncate(detail)}", $"O Claude Code falhou: {Truncate(detail)}"));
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
        // Makes sure the subscription login is used, even if there is an API key in the environment
        start.Environment.Remove("ANTHROPIC_API_KEY");

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new ApiException(500,
                L.T($"Claude Code not found (\"{_options.Command}\"). Check that \"claude --version\" works in a terminal " +
                "or set the full path in ClaudeCode:Command.", $"Não encontrei o Claude Code (\"{_options.Command}\"). Confira se \"claude --version\" funciona no terminal " +
                "ou informe o caminho completo em ClaudeCode:Command."));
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
            throw new ApiException(504, L.T($"Claude Code did not respond within {_options.TimeoutSeconds}s.", $"O Claude Code passou de {_options.TimeoutSeconds}s sem responder."));
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>
    /// On Windows, Claude Code may be installed as claude.exe (native installer)
    /// or claude.cmd (npm). The .cmd only runs through cmd.exe.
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
            // cmd /s /c "<command with quoted arguments>"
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

        // Claude Code native installer
        var native = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        return File.Exists(native) ? native : null;
    }

    private static string QuoteForCmd(string arg) =>
        arg.Length > 0 && arg.All(c => char.IsLetterOrDigit(c) || "-_./:\\*=".Contains(c))
            ? arg
            : "\"" + arg.Replace("\"", "\\\"") + "\"";

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "no details";

    private static string Truncate(string text) => text.Length > 300 ? text[..300] + "…" : text;
}

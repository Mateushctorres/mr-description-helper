using System.Text.Json;
using Microsoft.Extensions.Options;

namespace MrDescriptionHelper;

/// <summary>
/// Guarda cada descrição gerada em data/generations.jsonl (uma linha JSON por geração),
/// para depois comparar com o texto final dos MRs.
/// </summary>
public sealed class GenerationLog
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _filePath;

    public GenerationLog(IOptions<HelperOptions> options, IHostEnvironment env)
    {
        var dir = Path.IsPathRooted(options.Value.DataDirectory)
            ? options.Value.DataDirectory
            : Path.Combine(env.ContentRootPath, options.Value.DataDirectory);
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "generations.jsonl");
    }

    public string FilePath => _filePath;

    public async Task AppendAsync(GenerationRecord record, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(record, JsonOptions) + Environment.NewLine;
        await _lock.WaitAsync(ct);
        try { await File.AppendAllTextAsync(_filePath, line, ct); }
        finally { _lock.Release(); }
    }

    public async Task<List<GenerationRecord>> ReadAllAsync(CancellationToken ct)
    {
        if (!File.Exists(_filePath)) return new();

        await _lock.WaitAsync(ct);
        try
        {
            var records = new List<GenerationRecord>();
            foreach (var line in await File.ReadAllLinesAsync(_filePath, ct))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var r = JsonSerializer.Deserialize<GenerationRecord>(line, JsonOptions);
                    if (r is not null) records.Add(r);
                }
                catch (JsonException) { /* linha corrompida: ignora */ }
            }
            return records;
        }
        finally { _lock.Release(); }
    }
}

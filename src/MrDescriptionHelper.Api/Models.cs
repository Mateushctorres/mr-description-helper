using System.Text.Json.Serialization;

namespace MrDescriptionHelper;

public sealed record GenerateRequest(
    string ProjectPath,
    string SourceBranch,
    string TargetBranch,
    string? Title,
    bool Regenerate = false,
    string? Language = null);

public sealed record GenerateResponse(
    string Description,
    string? IssueKey,
    string? TitleIssueKey,
    bool IssueKeyMismatch,
    IReadOnlyList<string> Warnings,
    bool DiffTruncated,
    bool TestsOnly,
    int Parts,
    int FilesIncluded,
    int FilesSkipped,
    int InputTokens,
    int OutputTokens,
    decimal EstimatedCostUsd,
    long DurationMs,
    bool FromCache,
    string Model,
    string Provider,
    string GeneratorVersion,
    string GenerationId,
    string Language = "pt-BR");

// ----- GitLab compare API -----

public sealed class GitLabCompareResult
{
    [JsonPropertyName("commit")] public GitLabCommit? Commit { get; set; }
    [JsonPropertyName("commits")] public List<GitLabCommit> Commits { get; set; } = new();
    [JsonPropertyName("diffs")] public List<GitLabDiff> Diffs { get; set; } = new();
    [JsonPropertyName("compare_timeout")] public bool CompareTimeout { get; set; }
    [JsonPropertyName("compare_same_ref")] public bool CompareSameRef { get; set; }
}

public sealed class GitLabCommit
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("short_id")] public string ShortId { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
}

public sealed class GitLabDiff
{
    [JsonPropertyName("old_path")] public string OldPath { get; set; } = "";
    [JsonPropertyName("new_path")] public string NewPath { get; set; } = "";
    [JsonPropertyName("diff")] public string Diff { get; set; } = "";
    [JsonPropertyName("new_file")] public bool NewFile { get; set; }
    [JsonPropertyName("renamed_file")] public bool RenamedFile { get; set; }
    [JsonPropertyName("deleted_file")] public bool DeletedFile { get; set; }
    [JsonPropertyName("collapsed")] public bool Collapsed { get; set; }
    [JsonPropertyName("too_large")] public bool TooLarge { get; set; }

    /// <summary>True when GitLab collapsed the diff and the API recalculated it from both versions of the file.</summary>
    [JsonIgnore] public bool Reconstructed { get; set; }

    /// <summary>Text used instead of the diff when there is none (e.g. binary file).</summary>
    [JsonIgnore] public string? Note { get; set; }
    [JsonPropertyName("generated_file")] public bool? GeneratedFile { get; set; }
}

public sealed class GitLabBranch
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

/// <summary>Another issue whose changes are part of this MR (branch created from another unmerged branch).</summary>
public sealed record OtherCard(string Key, string? Branch, IReadOnlyList<string> Files, IReadOnlyList<string> SharedFiles,
    IReadOnlyList<GitLabCommit> MislabeledCommits, string? LookupError = null);

public sealed class GitLabTreeItem
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
}

public sealed record TestedClass(string TestClass, string ProductionClass, string ProductionFile, string Namespace);

public sealed class GitLabMergeRequest
{
    [JsonPropertyName("iid")] public int Iid { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("web_url")] public string WebUrl { get; set; } = "";
    [JsonPropertyName("created_at")] public DateTimeOffset CreatedAt { get; set; }
}

// ----- Jira -----

public sealed record JiraIssue(string Key, string Summary, string? Description);

// ----- Generation log -----

public sealed class GenerationRecord
{
    public string Id { get; set; } = "";
    public DateTimeOffset Timestamp { get; set; }
    public string ProjectPath { get; set; } = "";
    public string SourceBranch { get; set; } = "";
    public string TargetBranch { get; set; } = "";
    public string HeadSha { get; set; } = "";
    public string? IssueKey { get; set; }
    public string Model { get; set; } = "";
    public string Provider { get; set; } = "";
    public string GeneratorVersion { get; set; } = "";
    public string Language { get; set; } = "";
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public decimal EstimatedCostUsd { get; set; }
    public long DurationMs { get; set; }
    public bool DiffTruncated { get; set; }
    public int FilesIncluded { get; set; }
    public int FilesSkipped { get; set; }
    public string Description { get; set; } = "";
}

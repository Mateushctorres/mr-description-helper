# MR Description Helper

Fills in the description of a new GitLab merge request with AI, from the full diff of the branches.
The dev reviews the text and creates the MR: the tool **never creates anything** on GitLab.

Descriptions can be written in **Brazilian Portuguese, English or Spanish**. The interface (extension, panel warnings,
errors and setup script) is available in English and Portuguese, following the team language.

Everything runs on your machine: a Chrome/Edge extension and a local ASP.NET Core 8 API. The AI is called through
**Claude Code** with your Claude subscription (no extra cost) or, if you prefer, through the Anthropic API.

## How it works

1. You click **Compare branches and continue** on GitLab.
2. The extension detects the new MR screen and sends the project and branches to the local API.
3. The API fetches the diff from GitLab and computes facts the AI should not have to guess: number of tests per
   file, test project and `dotnet test` filter, tested namespaces, changed projects, renamed translation keys and
   other issues included in the MR.
4. The AI writes the description from that data. The instructions require facts that can be verified in the diff.
5. The extension fills in the description, but only if it is empty or still has the text GitLab put there.
   If you already wrote something, an **Insert description** button appears and nothing is overwritten.

**The diff is always complete.** When GitLab collapses the diff of a large file, the API fetches both versions of
the file and computes the diff itself. Large MRs are analyzed in parts. If a file cannot be read, the API shows an
error instead of generating a partial description.

The extension panel also shows **review warnings** that do not go into the description: CI configuration changed,
files the text does not mention, commits that mention another issue, title with a different issue than the branch.

```
extension/                     Chrome/Edge extension (Manifest V3, plain JavaScript, no build)
src/MrDescriptionHelper.Api/   Local ASP.NET Core 8 API, no external NuGet packages
setup.ps1                      Sets up tokens (.NET user secrets) and the team configuration
```

## Requirements

- **Permission to send the code to the AI provider.** Check your company policy before using it.
- Windows with PowerShell, the **.NET 8 SDK** (`dotnet --list-sdks`) and Chrome or Edge.
- **Claude Code** installed and logged in (`claude --version`; if needed, run `claude` and use `/login`).
- A **read-only GitLab token**, either:
  - *fine-grained*: **Read** on **Code**, **Commit**, **Merge Request**, **Repository** and **Branch** for the
    projects you will use; or
  - *legacy*: the **`read_api`** scope.

  Set an expiration date. **Branch** permission is used to split the files by issue when the MR includes another one.
- Optional: a **Jira API token**, to use the issue as context.

## Installation

### 1. Team configuration

The API only accepts projects from a configured group, and uses product profiles (context, typical risks and team
knowledge), a glossary and a default language. All of this lives in `src/MrDescriptionHelper.Api/appsettings.Local.json`,
which **is not committed to Git**.

- If your team already has this file, copy it to that folder.
- If not, `setup.ps1` creates a basic one. To write profiles and a glossary, see
  [`appsettings.Local.example.json`](src/MrDescriptionHelper.Api/appsettings.Local.example.json) and
  [Product profiles](#product-profiles).

### 2. Tokens

In PowerShell, in the project folder:

```powershell
.\setup.ps1
```

If Windows blocks the script, run `Set-ExecutionPolicy -Scope Process Bypass` first.
Tokens are stored in the .NET *user secrets*, in your Windows profile, outside the project folder.
At the end, the script prints the **local token**: it connects the extension to the API.

### 3. API

Keep a terminal open with:

```powershell
dotnet run --project src\MrDescriptionHelper.Api
```

It listens only on `http://127.0.0.1:5179`. Check `http://127.0.0.1:5179/health`.

### 4. Extension

1. Open `chrome://extensions` (or `edge://extensions`) and turn on **Developer mode**.
2. Click **Load unpacked** and pick the `extension` folder.
3. In **Details → Extension options**:
   - **GitLab group:** the address of the group where the extension will work, e.g. `https://gitlab.com/my-group/`.
     The browser asks for permission for that site; accept it.
   - **Description language:** Português (Brasil), English, Español, or the API default. Hidden when the team
     configuration fixes the language (`Team:AllowLanguageChoice` = `false`).
   - **Local token:** the one `setup.ps1` printed.
4. Click **Test connection** and reload the GitLab page.

## Daily use

1. Start the API (`dotnet run --project src\MrDescriptionHelper.Api`).
2. On GitLab, open **New merge request**, pick the branches and click **Compare branches and continue**.
3. Wait for the panel in the bottom-right corner. The description is filled in automatically.
4. Read the panel warnings, review the text and create the MR.

- **Generate again:** the panel button skips the cache (useful after a new push).
- **Branch created from another branch that is not merged yet:** the description says the MR also contains the
  other issue and splits "What changed" by issue. If you want an MR with only your issue, use the other issue's
  branch as the target.
- **Rich text editor:** the extension switches to plain text before filling in, so the markdown is exact.
  If nothing works, the text is copied for you to paste with Ctrl+V.

**After updating the project:** API changes need an API restart (Ctrl+C and `dotnet run` again).
Extension changes need **Reload** in `chrome://extensions` and a reload of the GitLab page.

## Description format

Section headings follow the chosen language (e.g. Summary / What changed / Risks and points of attention / How to test).

- **MR with production code:** summary, what changed (every production file mentioned, business rules of new code),
  risks (at most 3, only what the diff shows) and how to test (steps for QA).
- **Tests-only MR:** a fixed sentence with the exact number of tests and the tested namespaces, and the `dotnet test`
  commands with the filter for the changed namespaces.
- Comments `// Current behavior:`, `// Defect:` or `// Bug:` in the tests (also `// Comportamento atual:` and
  `// Comportamiento actual:`) go into the risks with the test's own text.

## Product profiles

In `appsettings.Local.json`, the `Team` section tells the AI who it writes for and what it knows about each product:

| Key | Purpose |
|---|---|
| `Team:Name` | Who reads the descriptions, e.g. `the development team of Company X`. |
| `Team:Language` | Description language: `pt-BR`, `en` or `es`. Also sets the interface language (Portuguese for `pt-BR`, English otherwise). |
| `Team:AllowLanguageChoice` | `true` lets each dev pick the description language in the extension options; `false` hides the option and always uses `Team:Language`. |
| `Team:DefaultProductName` | Product name when no profile matches the project. |
| `Team:Glossary` | Code terms and how to write them, one item per line. |
| `Team:Profiles[].Match` | Part of the project path on GitLab, e.g. `/backend/`. The first match wins. |
| `Team:Profiles[].Name` | Product name in the description. |
| `Team:Profiles[].Guidance` | Product context, typical risks and team knowledge, one line per item. |
| `Team:Profiles[].TestsOnlyRisk` | Fixed risks line for tests-only MRs. Empty uses the default line of the chosen language. |

Good profile instructions are **facts the diff does not show**: where a routine runs (for "How to test"), what must be
updated together on deploy, terms the team uses. When a description gets something wrong for lack of context, add a
line to the profile instead of fixing it by hand. Profiles and the glossary can be written in any language.

## Configuration

Defaults are in `src/MrDescriptionHelper.Api/appsettings.json`. To change them, use `appsettings.Local.json`.

| Key | Default | Purpose |
|---|---|---|
| `Helper:AllowedProjectPrefix` | (required) | Only projects with this prefix are accepted, e.g. `my-group/my-projects/`. |
| `GitLab:BaseUrl` | `https://gitlab.com` | GitLab address, for self-hosted instances. |
| `Team:Language` | `en` | Description and interface language. |
| `Team:AllowLanguageChoice` | `true` | Whether each dev can pick the description language. |
| `Llm:Provider` | `ClaudeCode` | `ClaudeCode` uses your subscription. `Api` uses the paid API (needs `Anthropic:ApiKey` in the user secrets). |
| `ClaudeCode:Model` | `haiku` | Switch to `sonnet` if quality is not enough. Uses more of the subscription limit. |
| `ClaudeCode:Command` | `claude` | Full path to Claude Code, if it is not on the PATH. |
| `ClaudeCode:TimeoutSeconds` | `300` | Maximum time for each Claude Code call. |
| `Diff:MaxCharsPerCall` | `250000` | Diff size per call. Larger MRs are analyzed in parts, without cutting anything. |

## Measuring results

Each generation is saved in `src/MrDescriptionHelper.Api/data/generations.jsonl` (outside Git). To compare what was
generated with the final description of the published MRs:

```
http://127.0.0.1:5179/api/report?token=YOUR_LOCAL_TOKEN
```

Under `byVersion`, per generator version: `averageRetainedPercent` (how much of the generated text stayed),
`averageSimilarityPercent` and `publishedUnchangedPercent` (MRs published without edits).

## Security

- Tokens live in the .NET user secrets, never in the extension, the code or Git. The team configuration lives in
  `appsettings.Local.json`, which is in `.gitignore`.
- The API listens only on `127.0.0.1` and requires the local token on every call except `/health`.
- The extension only runs on the configured GitLab group and only talks to the local API.
- The GitLab token is read-only. The tool never creates or changes anything on GitLab.
- Claude Code runs in an empty folder with no tools, no MCP, no commands and no saved session: the model only reads
  the data and returns text. The diff is treated as data, and the instructions say to ignore requests written in it.
- Before sending, the API redacts passwords, connection strings and tokens with known formats. This is an extra
  safeguard, not a guarantee: secrets should not be in the code.

## Troubleshooting

| Symptom | What to do |
|---|---|
| The panel does not appear | Check the **GitLab group** in the options, that the URL has the branches (`merge_request[source_branch]`), and reload the page. |
| "Could not reach the local API" | The API is not running. Start it with `dotnet run`. |
| "Invalid local token" | The token in the options differs from `Helper:LocalToken`. To see it: `dotnet user-secrets list --project src\MrDescriptionHelper.Api`. |
| "Project outside the configured scope" | The project does not start with `Helper:AllowedProjectPrefix`. |
| The API exits on startup | `Helper:LocalToken` or `Helper:AllowedProjectPrefix` is missing. Run `setup.ps1`. |
| "GitLab rejected the token (401)" | Token expired or without permission. Create another one and run `setup.ps1`. |
| "GitLab did not allow listing branches" | The token is missing **Read** on **Branch**. |
| "Could not read ... on GitLab" | The token is missing **Read** on **Code** or **Repository**. |
| "Claude Code is not logged in" | Run `claude` in a terminal and use `/login`. |
| "Subscription usage limit reached" | The limits are shared with your Claude Code usage. Wait for the window to reset. |
| "Project or branch not found" | The source branch has not been pushed yet. |
| The language did not change | Save the options and reload the GitLab page. |

## License

[MIT](LICENSE)

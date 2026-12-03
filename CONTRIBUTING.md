# Contributing to Windows MCP

Thank you for your interest in contributing to the Windows MCP Server! This document provides guidelines and instructions for contributing.

## Code of Conduct

This project adheres to the Contributor Covenant. By participating, you are expected to uphold this code. Please report unacceptable behavior to the project maintainers.

## Getting Started

### Prerequisites

- Windows 10/11
- .NET 10.0 SDK
- Node.js 18+ (for VS Code extension development)
- Visual Studio 2022 or VS Code with C# extension

### Setup Development Environment

1. **Clone the repository:**
   ```bash
   git clone https://github.com/sbroenne/mcp-windows.git
   cd mcp-windows
   ```

2. **Restore dependencies:**
   ```bash
   dotnet restore
   ```

3. **Build the project:**
   ```bash
   dotnet build
   ```

4. **Run tests:**
   ```bash
   dotnet test
   ```

## Development Workflow

### Documentation

Follow [.github/documentation.instructions.md](.github/documentation.instructions.md)
for public messaging, evidence requirements, and source ownership.
GitHub Pages has plain-English user guides separate from the developer references.
Only the detailed benchmark measurements are included from a canonical repository
file; do not edit that generated copy. Link to developer manuals and skill files
instead of pasting them into the user guides.
See [the website guide](gh-pages/README.md) for a strict build and local preview.
Benchmark numbers must identify their source revision, workload, and measurement
unit rather than imply universal speed or model-cost savings.

### Portable npm Lockfiles

Each npm project with a tracked lockfile must have its own `.npmrc` containing:

```ini
omit-lockfile-registry-resolved=true
```

Keep any existing project configuration when adding this setting. A repository-root
`.npmrc` does not supply it to nested npm projects. Do not change registry, proxy,
credentials, or user/global npm configuration for this safeguard.
Restore/install commands should keep using inherited npm, NuGet, and Python
package-source settings; do not add flags that replace local feeds. Explicit
publishing destinations and pinned Git dependencies are separate and should be
preserved.

From each affected npm project directory, regenerate the lockfile with npm:

```powershell
npm install --package-lock-only --ignore-scripts
```

This omits fixed registry download addresses so installs use the environment's
configured registry. Keep package versions and integrity hashes unchanged for
portability-only changes; review the diff rather than deleting or hand-editing the
lockfile. Direct URL dependencies require a separate dependency decision: the guard
rejects their fixed `resolved` addresses too. Local file and workspace links are allowed.

Run the focused checks from the repository root (Python 3.13 and Git required):

```powershell
python scripts\validate_npm_lockfiles.py
python -m unittest scripts.tests.test_validate_npm_lockfiles
```

The existing CI build-and-test job runs both checks with two-minute timeouts.
Each npm-installing CI, integration, and release job also validates before installing.
The guard discovers tracked `package-lock.json` and `npm-shrinkwrap.json` files,
including new nested projects, and ignores `node_modules` and untracked files.
It requires a tracked `.npmrc` with the setting enabled in each discovered project,
without reading or changing user or machine configuration.
Diagnostics identify the lockfile but never print its download addresses.

An optional pre-commit hook checks the staged lockfiles, so unstaged repairs cannot
hide a bad staged copy. If you do not already use a hook setup, enable it locally:

```powershell
git config --local core.hooksPath .githooks
```

If you already have hooks, keep them and call
`python scripts\validate_npm_lockfiles.py --staged` from your existing pre-commit hook
instead. This command must succeed before the hook allows a commit.

### Branch Naming

Use descriptive branch names following this pattern:

```
<type>/<short-description>
```

Examples:
- `feature/keyboard-macro-support`
- `fix/window-activation-timeout`
- `docs/update-readme`
- `test/add-integration-tests`

Types:
- `feature/` - New features
- `fix/` - Bug fixes
- `docs/` - Documentation updates
- `test/` - Test additions
- `refactor/` - Code refactoring
- `perf/` - Performance improvements

### Commit Messages

Follow conventional commits format:

```
<type>(<scope>): <subject>

<body>

<footer>
```

Examples:
```
feat(keyboard): add macro recording support

Implement ability to record and replay keyboard sequences.
Fixes #123
```

```
fix(window): resolve activation timeout on slow systems

Increase default timeout and add exponential backoff retry logic.
```

Types:
- `feat:` - New feature
- `fix:` - Bug fix
- `docs:` - Documentation
- `test:` - Test-related
- `refactor:` - Code refactoring
- `perf:` - Performance improvement
- `chore:` - Maintenance tasks

### Pull Requests

1. **Create a feature branch** from `main`
2. **Make your changes** with clear, focused commits
3. **Write or update tests** for your changes
4. **Update documentation** if needed
5. **Push to your fork** and create a pull request

**Pull Request Guidelines:**
- Use a clear, descriptive title
- Link related issues (`Fixes #123`)
- Provide context and motivation for changes
- Include testing instructions if applicable
- Ensure all CI checks pass

## Testing

Automatic desktop tests run only when a PR changes application code, desktop-test
code or assets, or build/dependency files. Workflow, helper-script, documentation,
VS Code extension, and model-evaluation changes alone use their normal checks
without starting the Windows desktop. The required **PR integration tests** check
explicitly reports when desktop tests are not needed. It fails if change detection
fails. Renames and deletions count; diffs of 300 files or more still require desktop
tests because GitHub may not return every changed file.
Quick checks stay outside the shared desktop queue. Only the reusable desktop worker
holds that queue slot, from runner startup through VM cleanup and result reporting.

Manual runs keep their selected scope. Approved fork runs always require the full
desktop suite, even if an automatic run would not need it.

### Maintainer-approved desktop tests for fork PRs

Keep the contributor's PR and discussion. Do not open a replacement PR or push to
their branch. A maintainer with repository write access can approve the full desktop
suite for one reviewed fork commit:

```powershell
gh workflow run integration-tests.yml --repo sbroenne/mcp-windows --ref main `
  -f scope=all -f fork_pr=PR_NUMBER -f fork_sha=FULL_40_CHARACTER_REVIEWED_HEAD_SHA
```

Replace both placeholders with the PR number and the exact head commit you reviewed.
Do not fetch a fresh head SHA inside this command: it could approve code you have not
reviewed. This workflow and its helper must already be on the default branch. Always
dispatch on `main`, never on a contributor branch or the temporary testing branch.
Leave both fork inputs empty for ordinary manual runs; their existing scopes still work.
Existing PRs also need checks using the current workflow. An old failed Actions check
named **PR integration tests** cannot be overridden by a commit status with that name.
Bring the PR up to date with the default branch before approving its new head SHA.

**Before dispatching, reserve the shared desktop runner and wait for its entire
workflow group to be empty**, including VM deallocation and runner maintenance.
There is only one running and one pending slot. Another dispatch can replace
someone else's pending run even with cancellation disabled. Do not cancel their run.

Approval authorizes the reviewed code, build steps, and dependencies to run on the
shared Windows machine. Review them accordingly; a read-only token is not a sandbox.
The workflow checks the approving and rerun actors' write access, the fork and base
repository identities, the full head SHA, and the current base and merge commits.
Narrow scopes cannot produce an approved fork result.

Trusted default-branch code creates an internal
`approved-fork/pr-<number>/run-<run-id>-<attempt>` branch at the PR's test merge commit.
The existing full desktop suite checks out that exact commit with read-only repository
access. It has no saved Git credentials, Actions package cache, Azure credentials, or
permission to request cloud tokens. Separate hosted jobs start and stop the VM. They
never run contributor code. The temporary branch does not become a replacement PR.

The original PR receives the required **PR integration tests** commit status on the
reviewed head commit. When desktop tests are needed, the automatic fork job uses a
different name, **Fork desktop approval required**, so it cannot satisfy that
requirement without approved tests.
GitHub can regenerate its temporary test merge commit without changing any code.
Reporting on the reviewed head keeps the result attached to a stable commit, rather
than leaving it on a temporary merge commit that GitHub no longer uses.
The run link records the reviewed head, base, and tested merge.

A new contributor commit needs a new review and dispatch. A changed base, merge parents,
or merged file contents also invalidates the run: the reporter checks these again before
publishing success. A regenerated merge with the same parents and file contents remains
valid. A stale result is never copied to a new head commit. The full suite,
runner startup, and VM deallocation must all succeed.

The reporter removes only its own temporary branch and only while it still points to
the approved merge. Cancellation, an API outage, or changed branch permissions can
prevent reporting or cleanup. Treat a pending or missing result as **not passed**.
Inspect the run summary and remove only its named temporary branch after verifying
the target commit and that the run has finished; do not delete branches by prefix.
If the branch moved, investigate instead of deleting it automatically. Rerunning the
workflow checks the current PR and permissions again; it cannot approve a different SHA.
Use **Re-run all jobs**, not only failed jobs: a new attempt needs its own temporary
branch and fresh validation. The workflow does not request a stronger token if GitHub
or branch rules reject ref creation or status updates; it fails and leaves the PR blocked.

The non-desktop regression checks use Python and Node.js and make no GitHub API calls:

```powershell
python -m unittest scripts.tests.test_approved_fork_checks
```

### Running Tests

```bash
# All tests
dotnet test

# Specific category
dotnet test --filter "Category=Unit"
dotnet test --filter "Category=Integration"

# Specific test class
dotnet test --filter "FullyQualifiedName~MouseInputServiceTests"

# With code coverage (Debug config so PDBs exist for instrumentation;
# Release strips symbols via DebugType=none, which yields empty coverage)
dotnet test tests/Sbroenne.WindowsMcp.Tests/Sbroenne.WindowsMcp.Tests.csproj `
  --configuration Debug --collect:"XPlat Code Coverage" --settings .runsettings
# Cobertura reports land under TestResults/<guid>/coverage.cobertura.xml
# CI collects the same report and uploads it as the "code-coverage" artifact.
```

### Writing Tests

- Place unit tests in `tests/Sbroenne.WindowsMcp.Tests/Unit/`
- Place integration tests in `tests/Sbroenne.WindowsMcp.Tests/Integration/`
- Use descriptive test names: `public void MethodName_WithCondition_ReturnsExpected()`
- Mark integration tests with `[Trait("Category", "Integration")]`
- Mock external dependencies in unit tests

Example:
```csharp
[Fact]
public void Click_WithValidCoordinates_SendsClickInput()
{
    // Arrange
    var service = new MouseInputService();
    
    // Act
    var result = service.Click(100, 200);
    
    // Assert
    Assert.True(result.Success);
}
```

### LLM Integration Tests

LLM integration tests verify that AI agents can correctly use the MCP tools with **real AI models**. These tests are critical because:

- **Tool descriptions must be LLM-friendly** — If an AI misunderstands a parameter, it fails silently
- **Response formats affect reasoning** — Structured hints guide the LLM to correct next steps  
- **Edge cases surface quickly** — Real models find ambiguities that unit tests miss

These tests use [pytest-skill-engineering](https://github.com/sbroenne/pytest-skill-engineering) and require:
- GitHub authentication (`GITHUB_TOKEN` or an existing `gh auth login`)
- Windows desktop session with GUI access
- Python 3.12+ and uv

**LLM tests are intentionally manual-only.** They never run as part of PR, CI, or release workflows. Run them from the dedicated **LLM Integration Tests** workflow in GitHub Actions, or locally as described below. See [.github/RELEASE_SETUP.md](.github/RELEASE_SETUP.md) for details.

#### Running LLM Tests

```powershell
# Run all LLM tests
cd tests/Sbroenne.WindowsMcp.LLM.Tests
uv run pytest -v

# Run specific test
uv run pytest test_notepad_ui.py -v

# Run integration tests
uv run pytest integration/ -v
```

#### Available Test Suites

| Test File | Description |
|-----------|-------------|
| `integration/test_window_management.py` | Find, activate, move, resize windows |
| `integration/test_window_activate.py` | Window activation |
| `test_notepad_ui.py` / `integration/test_file_dialog.py` | Notepad UI automation and Save As dialogs |
| `test_paint_workflow.py` / `integration/test_paint_ui.py` | Paint ribbon UI and canvas drawing |
| `integration/test_screenshot.py` / `test_screenshot_workflow.py` | Screenshot capture with annotations |
| `integration/test_keyboard_mouse.py` | Keyboard and mouse control |
| `integration/test_run_dialog.py` / `integration/test_app_tool_uwp.py` | App launch (classic + UWP) |
| `test_calculator_workflow.py` / `eval/` | Multi-step, real-world workflows |

#### Test Design Principles

- **Use well-known apps**: Tests target Notepad, Paint, Calculator (apps LLMs recognize)
- **Manual-only execution**: Run the suite explicitly through the dedicated workflow or locally
- **Real model**: Tests run against GPT-5.5 via GitHub Copilot
- **Token tracking**: Tests report token usage to validate optimization

#### Adding New LLM Tests

1. Create a new YAML file in `tests/Sbroenne.WindowsMcp.LLM.Tests/Scenarios/`
2. Follow the existing test structure with sessions, tests, and assertions
3. Use `app` tool to launch applications LLMs know (not custom paths)
4. Include assertions for `tool_called`, `no_hallucinated_tools`, and `output_regex`
5. Run locally before committing

See [`tests/Sbroenne.WindowsMcp.LLM.Tests/README.md`](tests/Sbroenne.WindowsMcp.LLM.Tests/README.md) for complete documentation.

## Code Style

### C# Standards

- Follow [Microsoft C# Coding Conventions](https://learn.microsoft.com/en-us/dotnet/csharp/fundamentals/coding-style/coding-conventions)
- Use `var` for obvious types, explicit types for clarity
- Use nullable reference types (`#nullable enable`)
- Prefer records for immutable data types
- Use dependency injection for services

### EditorConfig

The repository includes `.editorconfig` for consistent formatting. Most editors will apply these settings automatically.

### Code Review Checklist

Before submitting a PR, ensure:

- [ ] Code follows project style guidelines
- [ ] All tests pass (`dotnet test`)
- [ ] New tests added for new functionality
- [ ] Documentation updated (README, comments, etc.)
- [ ] No commented-out code or debug statements
- [ ] Commit messages follow conventional commits
- [ ] Branch is up-to-date with `main`

## Documentation

### Updating README

Update [README.md](https://github.com/sbroenne/mcp-windows/blob/main/README.md) when:
- Adding new features or tools
- Changing configuration options
- Updating installation instructions
- Adding new examples

### Code Comments

- Add XML documentation comments to public APIs
- Explain complex logic with clear comments
- Avoid obvious comments ("increment i")

Example:
```csharp
/// <summary>
/// Sends a mouse click at the specified coordinates.
/// </summary>
/// <param name="x">X coordinate in screen space</param>
/// <param name="y">Y coordinate in screen space</param>
/// <returns>Result indicating success or failure</returns>
public ClickResult Click(int x, int y)
{
    // Implementation
}
```

## Extension Development

### VS Code Extension Structure

```
vscode-extension/
├── src/
│   └── extension.ts          # Main extension entry point
├── package.json              # Extension manifest
├── tsconfig.json             # TypeScript configuration
└── bin/                       # Compiled MCP server binaries
```

### Building the Extension

```bash
cd vscode-extension

# Install dependencies
npm install

# Build TypeScript
npm run compile

# Package VSIX
npm run package

# Run in development mode
npm run watch
```

### Extension Guidelines

- Keep extension code minimal
- Focus on server implementation in .NET
- Use TypeScript for type safety
- Follow VS Code extension best practices

## Releases

Releases are triggered by git tags following semantic versioning:

- **MCP Server**: `mcp-v<major>.<minor>.<patch>` (e.g., `mcp-v1.2.0`)
- **VS Code Extension**: `vscode-v<major>.<minor>.<patch>` (e.g., `vscode-v1.2.0`)

Release workflows automatically:
1. Build and test
2. Create GitHub Release with notes
3. Publish VS Code extension to Marketplace

### Release Checklist

Before creating a release tag:

- [ ] All changes merged to `main`
- [ ] Version numbers updated in relevant files
- [ ] CHANGELOG updated with release notes
- [ ] All tests passing
- [ ] Documentation up-to-date

## Reporting Issues

### Bug Reports

Include:
- Windows version (10/11, build number)
- .NET version (`dotnet --version`)
- Steps to reproduce
- Expected behavior
- Actual behavior
- Relevant error messages or logs

### Feature Requests

Include:
- Use case and motivation
- Proposed solution (if any)
- Alternative approaches
- Example scenarios

## License

By contributing, you agree that your contributions will be licensed under the MIT License.

## Questions?

- Open a Discussion on GitHub
- Check existing Issues and PRs
- Review Architecture in README

Thank you for contributing! 🚀

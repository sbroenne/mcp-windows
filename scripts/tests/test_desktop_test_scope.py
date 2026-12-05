"""Run the workflow's actual change detection without GitHub or desktop access."""

import json
import os
from pathlib import Path
import subprocess
import textwrap
import unittest


WORKFLOW = Path(__file__).resolve().parents[2] / ".github/workflows/integration-tests.yml"
HARNESS = r"""
const input = JSON.parse(process.argv[1]), outputs = {}, warnings = [], calls = [];
const context = {
  eventName: input.event || 'pull_request',
  repo: {owner: 'owner', repo: 'base'},
  payload: {pull_request: {base: {sha: 'b'.repeat(40)}, head: {sha: 'a'.repeat(40)}}}
};
const github = {rest: {repos: {compareCommitsWithBasehead: async args => {
  calls.push(args);
  if (input.fail) throw new Error('API unavailable');
  return {data: {files: input.files}};
}}}};
const core = {
  setOutput: (key, value) => { outputs[key] = value; },
  info: () => {},
  warning: message => warnings.push(message)
};
(async () => {
  let error;
  try {
    const AsyncFunction = Object.getPrototypeOf(async function () {}).constructor;
    await new AsyncFunction('github', 'context', 'core', process.argv[2])(github, context, core);
  } catch (e) { error = e.message; }
  console.log(JSON.stringify({outputs, calls, warnings, error}));
})();
"""


class DesktopTestScopeTests(unittest.TestCase):
    def classify(self, files=None, **options):
        job = WORKFLOW.read_text().split("\n  classify-changes:\n", 1)[1].split(
            "\n  desktop:\n", 1)[0]
        script = textwrap.dedent(job.split("          script: |\n", 1)[1])
        result = subprocess.run(
            ["node", "-e", HARNESS, json.dumps({"files": files, **options}), script],
            capture_output=True, text=True, timeout=60, check=True,
        )
        return json.loads(result.stdout)

    def test_workflows_docs_helpers_extension_and_model_checks_need_no_desktop(self):
        files = [{"filename": path} for path in (
            ".github/workflows/integration-tests.yml", ".github/workflows/windows-desktop-worker.yml",
            ".github/testing.instructions.md",
            "README.md", "CONTRIBUTING.md", "gh-pages/docs/index.md",
            "src/Sbroenne.WindowsMcp/README.md", "scripts/approved-fork-checks.cjs",
            "scripts/tests/test_approved_fork_checks.py",
            "scripts/tests/test_desktop_test_scope.py", "vscode-extension/src/extension.ts",
            "tests/usage_evals/test_task.py", "tests/Sbroenne.WindowsMcp.LLM.Tests/test_ui.py",
        )]
        result = self.classify(files)
        self.assertNotIn("error", result)
        self.assertEqual(result["outputs"]["desktop_required"], "false")

    def test_application_desktop_tests_and_build_inputs_require_desktop(self):
        for path in (
            "src/Sbroenne.WindowsMcp/Program.cs", "src/Sbroenne.WindowsMcp/app.manifest",
            "src/Sbroenne.WindowsMcp/Sbroenne.WindowsMcp.csproj",
            "tests/Sbroenne.WindowsMcp.Tests/Integration/ElectronHarness/index.html",
            "tests/Sbroenne.WindowsMcp.ModernHarness/MainWindow.xaml",
            "tests/NewHarness/expected.txt", "Directory.Packages.props",
            "Directory.Build.targets", "Sbroenne.WindowsMcp.sln", "example.slnx",
            "global.json", "NuGet.Config", ".runsettings",
        ):
            with self.subTest(path=path):
                result = self.classify([{"filename": path, "status": "modified"}])
                self.assertEqual(result["outputs"]["desktop_required"], "true")

    def test_code_deletions_and_renames_out_of_code_paths_still_require_desktop(self):
        for file in (
            {"filename": "src/Old.cs", "status": "removed"},
            {"filename": "docs/Old.cs", "previous_filename": "src/Old.cs", "status": "renamed"},
        ):
            with self.subTest(file=file):
                self.assertEqual(self.classify([file])["outputs"]["desktop_required"], "true")

    def test_comparison_uses_immutable_event_commits(self):
        result = self.classify([{"filename": "README.md"}])
        self.assertEqual(result["calls"], [{
            "owner": "owner", "repo": "base",
            "basehead": "b" * 40 + "..." + "a" * 40, "per_page": 1,
        }])

    def test_manual_runs_always_keep_the_requested_desktop_scope(self):
        result = self.classify(event="workflow_dispatch")
        self.assertEqual(result["outputs"]["desktop_required"], "true")
        self.assertEqual(result["calls"], [])

    def test_potentially_truncated_comparisons_require_desktop_and_explain_why(self):
        result = self.classify([{"filename": f"docs/{index}.md"} for index in range(300)])
        self.assertEqual(result["outputs"]["desktop_required"], "true")
        self.assertTrue(result["warnings"])

    def test_missing_comparison_or_api_failure_cannot_skip_tests(self):
        for options in ({"fail": True}, {}):
            with self.subTest(options=options):
                result = self.classify(**options)
                self.assertIn("error", result)
                self.assertNotIn("desktop_required", result["outputs"])

    def test_required_gate_checks_change_detection_before_allowing_a_skip(self):
        workflow = WORKFLOW.read_text()
        start = workflow.split("\n  desktop:\n", 1)[1].split(
            "\n  integration-gate:\n", 1)[0]
        gate = workflow.split("\n  integration-gate:\n", 1)[1].split(
            "\n  deallocate-runner:\n", 1)[0]
        self.assertIn("needs.classify-changes.outputs.desktop_required == 'true'", start)
        self.assertIn("needs.classify-changes.outputs.desktop_required == 'true'", gate)
        self.assertLess(gate.index('$env:CLASSIFY_RESULT -ne "success"'),
                        gate.index('$env:DESKTOP_REQUIRED -eq "false"'))
        self.assertIn("Desktop tests are not needed", gate)

    def test_only_the_reusable_desktop_lifetime_holds_the_shared_lock(self):
        workflow = WORKFLOW.read_text()
        worker = WORKFLOW.with_name("windows-desktop-worker.yml").read_text()
        self.assertNotIn("concurrency:", workflow)
        self.assertIn("uses: ./.github/workflows/windows-desktop-worker.yml", workflow)
        self.assertIn("workflow_call:", worker)
        self.assertNotIn("workflow_dispatch:", worker)
        self.assertIn("group: windows-ui-integration-tests", worker)
        self.assertIn("cancel-in-progress: false", worker)
        self.assertIn("\n  start-runner:\n", worker)
        self.assertIn("\n  integration-tests:\n", worker)
        self.assertIn("\n  deallocate-runner:\n", worker)
        self.assertIn("value: ${{ jobs.deallocate-runner.outputs.start_result }}", worker)
        self.assertIn("value: ${{ jobs.deallocate-runner.outputs.test_result }}", worker)
        self.assertIn('if ($env:START_RESULT -ne "success"', workflow)
        self.assertIn('$env:TEST_RESULT -ne "success"', workflow)

    def test_gate_allows_verified_no_desktop_changes_but_rejects_unknown_decisions(self):
        gate = WORKFLOW.read_text().split("\n  integration-gate:\n", 1)[1].split(
            "\n  deallocate-runner:\n", 1)[0]
        script = textwrap.dedent(gate.split("        run: |\n", 1)[1])
        for classification, required, start, tests, worker, passed in (
            ("success", "false", "skipped", "skipped", "skipped", True),
            ("failure", "false", "skipped", "skipped", "skipped", False),
            ("success", "", "skipped", "skipped", "skipped", False),
            ("success", "true", "skipped", "skipped", "success", False),
            ("success", "true", "success", "success", "success", True),
            ("success", "true", "success", "success", "failure", False),
        ):
            with self.subTest(classification=classification, required=required):
                result = subprocess.run(
                    ["pwsh", "-NoProfile", "-NonInteractive", "-Command", script],
                    env={
                        **os.environ, "CLASSIFY_RESULT": classification,
                        "DESKTOP_REQUIRED": required,
                        "START_RESULT": start, "TEST_RESULT": tests,
                        "DESKTOP_RESULT": worker, "GITHUB_EVENT_NAME": "workflow_dispatch",
                    },
                    capture_output=True, text=True, timeout=15,
                )
                self.assertEqual(result.returncode == 0, passed, result.stdout + result.stderr)
                if passed and required == "false":
                    self.assertIn("Desktop tests are not needed", result.stdout)


if __name__ == "__main__":
    unittest.main()

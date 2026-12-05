"""Exercise the actual approval script without GitHub, Azure, or desktop access."""

import json
from pathlib import Path
import subprocess
import unittest


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "approved-fork-checks.cjs"
HEAD = "a" * 40
BASE = "b" * 40
MERGE = "c" * 40
TREE = "e" * 40
REGENERATED_MERGE = "f" * 40
REF = "heads/approved-fork/pr-264/run-42-1"

HARNESS = r"""
const input = JSON.parse(process.argv[1]);
const calls = [];
const outputs = {};
const head = 'a'.repeat(40), base = 'b'.repeat(40), merge = 'c'.repeat(40);
const commits = {
  [merge]: {parents: input.parents || [{sha: base}, {sha: head}], tree: {sha: 'e'.repeat(40)}},
  ...input.commits
};
const repository = {id: 1, full_name: 'owner/base', default_branch: 'main'};
const fork = {id: 2, full_name: 'contributor/fork', fork: true, source: {id: 1}};
const pr = {
  number: 264, state: 'open', draft: false, merged: false,
  base: {ref: 'main', sha: base, repo: repository},
  head: {sha: head, repo: fork}, merge_commit_sha: merge,
  ...input.pr
};
Object.assign(repository, input.repository);
Object.assign(fork, input.fork);
const context = {
  eventName: 'workflow_dispatch', ref: 'refs/heads/main',
  repo: {owner: 'owner', repo: 'base'}, actor: 'maintainer', runId: 42,
  payload: {repository, inputs: {fork_pr: '264', fork_sha: head, scope: 'all', ...input.inputs}},
  ...input.context
};
process.env.GITHUB_WORKFLOW_REF = 'owner/base/.github/workflows/integration-tests.yml@refs/heads/main';
process.env.GITHUB_RUN_ATTEMPT = '1';
process.env.GITHUB_TRIGGERING_ACTOR = 'maintainer';
process.env.GITHUB_SERVER_URL = 'https://github.example';
process.env.WINDOWS_UI_RUNNER_ENABLED = 'true';
Object.assign(process.env, {
  APPROVED_MERGE_SHA: merge, APPROVED_BASE_SHA: base, APPROVED_FORK_ID: '2',
  TEMPORARY_REF: 'heads/approved-fork/pr-264/run-42-1', REF_CREATED: 'true',
  PREPARE_RESULT: 'success', START_RESULT: 'success', TEST_RESULT: 'success',
  DEALLOCATE_RESULT: 'success'
}, input.env);
function api(name, result) {
  return async args => {
    calls.push({name, args});
    if (input.fail === name) throw new Error('injected API failure');
    return {data: typeof result === 'function' ? result(args) : result};
  };
}
const github = {rest: {
  repos: {
    get: api('repository', args => args.owner === 'owner' ? repository : fork),
    getCollaboratorPermissionLevel: api('permission', args => ({
      permission: input.permissions?.[args.username] || input.permission || 'write'
    })),
    createCommitStatus: api('status', {})
  },
  pulls: {get: api('pull', pr)},
  git: {
    getCommit: api('commit', args => commits[args.commit_sha] || {parents: []}),
    createRef: api('createRef', {}),
    getRef: api('getRef', {object: {sha: input.refSha || merge}}),
    deleteRef: api('deleteRef', {})
  }
}};
const core = {
  setOutput: (key, value) => { outputs[key] = value; },
  summary: {addHeading() {return this;}, addRaw() {return this;}, async write() {}}
};
(async () => {
  let error;
  try {
    await require(process.argv[2])({github, context, core, mode: input.mode || 'prepare'});
  } catch (e) { error = e.message; }
  console.log(JSON.stringify({calls, outputs, error}));
})();
"""


class ApprovedForkChecksTests(unittest.TestCase):
    def run_script(self, **values):
        result = subprocess.run(
            ["node", "-e", HARNESS, json.dumps(values), str(SCRIPT)],
            capture_output=True, text=True, timeout=60, check=True,
        )
        return json.loads(result.stdout)

    def writes(self, result):
        return [call for call in result["calls"]
                if call["name"] in ("status", "createRef", "deleteRef")]

    def test_preparation_binds_approval_to_head_base_and_merge(self):
        result = self.run_script()
        self.assertNotIn("error", result)
        self.assertEqual(result["outputs"]["merge_sha"], MERGE)
        self.assertEqual(result["outputs"]["base_sha"], BASE)
        self.assertEqual(result["outputs"]["fork_id"], "2")
        self.assertEqual(result["outputs"]["temporary_ref"], REF)
        writes = self.writes(result)
        self.assertEqual([call["name"] for call in writes], ["createRef", "status"])
        self.assertEqual(writes[0]["args"]["sha"], MERGE)
        self.assertEqual(writes[0]["args"]["ref"], "refs/" + REF)
        self.assertEqual(writes[1]["args"]["state"], "pending")
        self.assertEqual(writes[1]["args"]["sha"], HEAD)
        self.assertEqual(writes[1]["args"]["context"], "PR integration tests")

    def test_invalid_or_stale_requests_never_write(self):
        cases = [
            {"inputs": {"fork_sha": "main"}},
            {"inputs": {"fork_sha": "d" * 40}},
            {"inputs": {"fork_pr": "264; echo injected"}},
            {"inputs": {"fork_sha": ""}},
            {"inputs": {"fork_pr": ""}},
            {"inputs": {"scope": "keyboard"}},
            {"context": {"eventName": "pull_request"}},
            {"context": {"ref": "refs/heads/contributor"}},
            {"env": {"GITHUB_WORKFLOW_REF": "owner/base/.github/workflows/evil.yml@refs/heads/main"}},
            {"env": {"WINDOWS_UI_RUNNER_ENABLED": "false"}},
            {"permission": "read"},
            {"permission": "triage"},
            {"pr": {"state": "closed"}},
            {"pr": {"draft": True}},
            {"pr": {"merged": True}},
            {"pr": {"head": {"sha": HEAD, "repo": None}}},
            {"pr": {"head": {"sha": HEAD, "repo": {"id": 1, "full_name": "owner/base"}}}},
            {"pr": {"base": {"ref": "release", "sha": BASE, "repo": {"id": 1}}}},
            {"pr": {"base": {"ref": "main", "sha": BASE, "repo": {"id": 99}}}},
            {"pr": {"merge_commit_sha": None}},
            {"fork": {"source": {"id": 99}}},
            {"fork": {"fork": False}},
            {"parents": [{"sha": BASE}, {"sha": "d" * 40}]},
            {"parents": [{"sha": "d" * 40}, {"sha": HEAD}]},
        ]
        for case in cases:
            with self.subTest(case=case):
                result = self.run_script(**case)
                self.assertIn("error", result)
                self.assertEqual(self.writes(result), [])

    def test_rerun_actor_also_needs_write_permission(self):
        result = self.run_script(env={"GITHUB_TRIGGERING_ACTOR": "other-maintainer"})
        self.assertNotIn("error", result)
        actors = [call["args"]["username"] for call in result["calls"]
                  if call["name"] == "permission"]
        self.assertEqual(actors, ["maintainer", "other-maintainer"])
        denied = self.run_script(
            env={"GITHUB_TRIGGERING_ACTOR": "reader"},
            permissions={"reader": "read"},
        )
        self.assertIn("error", denied)
        self.assertEqual(self.writes(denied), [])

    def test_prepare_api_failure_does_not_claim_approval(self):
        for failure in ("pull", "permission", "commit", "createRef", "status"):
            with self.subTest(failure=failure):
                result = self.run_script(fail=failure)
                self.assertIn("error", result)
                if failure in ("pull", "permission", "commit", "createRef"):
                    self.assertNotIn("ref_created", result["outputs"])

    def test_reporting_success_updates_reviewed_head_status_and_cleans_owned_ref(self):
        result = self.run_script(mode="finish")
        self.assertNotIn("error", result)
        writes = self.writes(result)
        self.assertEqual([call["name"] for call in writes], ["status", "deleteRef"])
        self.assertEqual(writes[0]["args"]["state"], "success")
        self.assertEqual(writes[0]["args"]["sha"], HEAD)
        self.assertEqual(writes[0]["args"]["context"], "PR integration tests")
        self.assertEqual(writes[1]["args"]["ref"], REF)

    def test_regenerated_merge_with_same_parents_and_tree_keeps_approval(self):
        result = self.run_script(
            mode="finish", pr={"merge_commit_sha": REGENERATED_MERGE},
            commits={REGENERATED_MERGE: {
                "parents": [{"sha": BASE}, {"sha": HEAD}], "tree": {"sha": TREE},
            }},
        )
        self.assertNotIn("error", result)
        writes = self.writes(result)
        self.assertEqual([call["name"] for call in writes], ["status", "deleteRef"])
        self.assertEqual(writes[0]["args"]["state"], "success")
        self.assertEqual(writes[0]["args"]["sha"], HEAD)
        commit_reads = [call["args"]["commit_sha"] for call in result["calls"]
                        if call["name"] == "commit"]
        self.assertIn(MERGE, commit_reads)
        self.assertIn(REGENERATED_MERGE, commit_reads)

    def test_changed_or_unverifiable_merge_content_can_never_report_success(self):
        original = {"parents": [{"sha": BASE}, {"sha": HEAD}], "tree": {"sha": TREE}}
        for changed in (
            {**original, "tree": {"sha": "d" * 40}},
            {**original, "parents": [{"sha": "d" * 40}, {"sha": HEAD}]},
            {**original, "parents": [{"sha": BASE}, {"sha": "d" * 40}]},
            {**original, "parents": [{"sha": BASE}, {"sha": HEAD}, {"sha": MERGE}]},
            {**original, "tree": {}},
        ):
            for commit in (MERGE, REGENERATED_MERGE):
                with self.subTest(commit=commit, changed=changed):
                    result = self.run_script(
                        mode="finish", pr={"merge_commit_sha": REGENERATED_MERGE},
                        commits={MERGE: original, REGENERATED_MERGE: original, commit: changed},
                    )
                    self.assertIn("error", result)
                    writes = self.writes(result)
                    self.assertEqual([call["args"]["state"] for call in writes
                                      if call["name"] == "status"], ["error"])
                    self.assertEqual(writes[0]["args"]["sha"], HEAD)
                    self.assertEqual(writes[-1]["name"], "deleteRef")

    def test_every_required_job_must_succeed(self):
        for job in ("PREPARE_RESULT", "START_RESULT", "TEST_RESULT", "DEALLOCATE_RESULT"):
            for state in ("failure", "cancelled", "skipped", ""):
                with self.subTest(job=job, state=state):
                    result = self.run_script(mode="finish", env={job: state})
                    statuses = [call["args"]["state"] for call in self.writes(result)
                                if call["name"] == "status"]
                    self.assertEqual(statuses, ["failure"])
                    self.assertEqual(self.writes(result)[-1]["name"], "deleteRef")

    def test_stale_head_base_or_merge_can_never_report_success(self):
        for case in (
            {"pr": {"head": {"sha": "d" * 40, "repo": {
                "id": 2, "full_name": "contributor/fork"}}}},
            {"env": {"APPROVED_BASE_SHA": "d" * 40}},
            {"env": {"APPROVED_MERGE_SHA": "d" * 40}, "refSha": "d" * 40},
            {"env": {"APPROVED_FORK_ID": "99"}},
        ):
            with self.subTest(case=case):
                result = self.run_script(mode="finish", **case)
                self.assertIn("error", result)
                statuses = [call["args"] for call in self.writes(result)
                            if call["name"] == "status"]
                self.assertEqual([status["state"] for status in statuses], ["error"])
                self.assertEqual(statuses[0]["sha"], HEAD)
                self.assertEqual(self.writes(result)[-1]["name"], "deleteRef")

    def test_changed_ref_is_never_deleted_or_approved(self):
        result = self.run_script(mode="finish", refSha="d" * 40)
        self.assertIn("error", result)
        self.assertNotIn("success", [call["args"].get("state")
                                    for call in self.writes(result)])
        self.assertNotIn("deleteRef", [call["name"] for call in result["calls"]])

    def test_status_failure_still_attempts_owned_cleanup(self):
        result = self.run_script(mode="finish", fail="status")
        self.assertIn("error", result)
        self.assertEqual(self.writes(result)[-1]["name"], "deleteRef")

    def test_no_cleanup_without_confirmed_ref_creation(self):
        result = self.run_script(mode="finish", env={"REF_CREATED": ""})
        self.assertEqual(self.writes(result), [])

    def test_reporting_cannot_target_another_runs_ref_or_reuse_old_attempt_outputs(self):
        for values in (
            {"TEMPORARY_REF": "heads/approved-fork/pr-264/run-99-1"},
            {"GITHUB_RUN_ATTEMPT": "2"},
            {"APPROVED_MERGE_SHA": "main"},
        ):
            with self.subTest(values=values):
                result = self.run_script(mode="finish", env=values)
                self.assertIn("error", result)
                self.assertEqual(self.writes(result), [])

    def test_workflow_keeps_fork_code_out_of_privileged_jobs(self):
        workflow = (ROOT / ".github/workflows/integration-tests.yml").read_text()
        worker = (ROOT / ".github/workflows/windows-desktop-worker.yml").read_text()
        start_job = worker.split("\n  start-runner:\n")[1].split(
            "\n  integration-tests:\n")[0]
        test_job = worker.split("\n  integration-tests:\n")[1].split(
            "\n  deallocate-runner:\n")[0]
        deallocate_job = worker.split("\n  deallocate-runner:\n")[1].split(
            "\n  report-fork:\n")[0]
        prepare_job = worker.split("\n  prepare-fork:\n")[1].split(
            "\n  start-runner:\n")[0]
        reporter = worker.split("\n  report-fork:\n")[1]
        self.assertIn("contents: read", test_job)
        self.assertNotIn("id-token: write", test_job)
        self.assertNotIn("secrets.", test_job)
        self.assertNotIn("environment:", test_job)
        self.assertIn("persist-credentials: false", test_job)
        self.assertIn("needs.prepare-fork.outputs.temporary_ref", test_job)
        self.assertIn(
            "ref: ${{ needs.prepare-fork.outputs.temporary_ref && "
            "format('refs/{0}', needs.prepare-fork.outputs.temporary_ref) || github.sha }}",
            test_job,
        )
        self.assertIn("needs.prepare-fork.result == 'success'", start_job)
        self.assertIn("needs.start-runner.result != 'skipped'", deallocate_job)
        self.assertLess(prepare_job.index("test \"$GITHUB_REF\""),
                        prepare_job.index("uses: actions/checkout"))
        for privileged in (prepare_job, reporter):
            self.assertIn("ref: ${{ github.workflow_sha }}", privileged)
            self.assertNotIn("id-token: write", privileged)
        self.assertIn("cache: ${{ needs.prepare-fork.result != 'success' && 'npm' || '' }}",
                      test_job)
        self.assertIn("package-manager-cache: ${{ needs.prepare-fork.result != 'success' }}",
                      test_job)
        self.assertIn("Fork desktop approval required", workflow)
        self.assertIn("statuses: write", worker)
        self.assertNotIn("pull_request_target", workflow + worker)
        self.assertIn("group: windows-ui-integration-tests", worker)
        self.assertIn("cancel-in-progress: false", worker)
        self.assertIn("github.workflow_sha", worker)
        self.assertIn("TEST_SCOPE:", test_job)
        self.assertIn("inputs.scope", test_job)


if __name__ == "__main__":
    unittest.main()

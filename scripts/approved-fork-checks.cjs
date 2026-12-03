'use strict';

const checkName = 'PR integration tests';
const shaPattern = /^[0-9a-f]{40}$/;

function requireValue(condition, message) {
  if (!condition) throw new Error(message);
}

function request(context) {
  const {fork_pr: number, fork_sha: sha, scope} = context.payload.inputs;
  requireValue(/^[1-9][0-9]*$/.test(number) && Number.isSafeInteger(Number(number)),
    'Supply a PR number and its full reviewed head SHA.');
  requireValue(shaPattern.test(sha), 'Supply the full 40-character reviewed head SHA.');
  requireValue(scope === 'all', 'Fork approval requires scope=all.');
  requireValue(/^[1-9][0-9]*$/.test(String(context.runId)) &&
    /^[1-9][0-9]*$/.test(process.env.GITHUB_RUN_ATTEMPT), 'Invalid workflow run identity.');
  return {
    number: Number(number), sha,
    ref: `heads/approved-fork/pr-${number}/run-${context.runId}-${process.env.GITHUB_RUN_ATTEMPT}`,
    url: `${process.env.GITHUB_SERVER_URL}/${context.repo.owner}/${context.repo.repo}/actions/runs/${context.runId}`,
  };
}

async function validate(github, context, approved) {
  requireValue(context.eventName === 'workflow_dispatch', 'Approval requires workflow_dispatch.');
  const repository = (await github.rest.repos.get(context.repo)).data;
  const fullName = `${context.repo.owner}/${context.repo.repo}`;
  const defaultRef = `refs/heads/${repository.default_branch}`;
  requireValue(repository.id === context.payload.repository.id &&
    repository.full_name === fullName, 'Unexpected base repository.');
  requireValue(context.ref === defaultRef && process.env.GITHUB_WORKFLOW_REF ===
    `${fullName}/.github/workflows/integration-tests.yml@${defaultRef}`,
  'Dispatch the trusted integration workflow on the default branch.');
  requireValue(process.env.WINDOWS_UI_RUNNER_ENABLED === 'true', 'The desktop runner is disabled.');

  for (const username of new Set([context.actor, process.env.GITHUB_TRIGGERING_ACTOR])) {
    requireValue(Boolean(username), 'Missing approving actor.');
    const permission = (await github.rest.repos.getCollaboratorPermissionLevel({
      ...context.repo, username,
    })).data.permission;
    requireValue(['admin', 'maintain', 'write'].includes(permission),
      'Both the approving actor and rerun actor must have repository write permission.');
  }

  const pull = (await github.rest.pulls.get({
    ...context.repo, pull_number: approved.number,
  })).data;
  requireValue(pull.state === 'open' && !pull.draft && !pull.merged,
    'Approval requires an open, ready-for-review PR.');
  requireValue(pull.base.repo.id === repository.id &&
    pull.base.ref === repository.default_branch, 'The PR must target this repository default branch.');
  requireValue(pull.head.repo && pull.head.repo.id !== repository.id &&
    pull.head.sha === approved.sha, 'The fork PR head no longer matches the reviewed SHA.');
  const [owner, repo, extra] = pull.head.repo.full_name.split('/');
  requireValue(owner && repo && !extra, 'Invalid fork repository identity.');
  const fork = (await github.rest.repos.get({owner, repo})).data;
  requireValue(fork.id === pull.head.repo.id && fork.full_name === pull.head.repo.full_name &&
    fork.fork === true && (fork.source?.id === repository.id || fork.parent?.id === repository.id),
  'The head repository is not a fork of this base repository.');
  requireValue(shaPattern.test(pull.base.sha) && shaPattern.test(pull.merge_commit_sha),
    'The PR has no current test merge commit. Resolve conflicts and try again.');
  const merge = (await github.rest.git.getCommit({
    ...context.repo, commit_sha: pull.merge_commit_sha,
  })).data;
  requireValue(merge.parents.length === 2 && merge.parents[0].sha === pull.base.sha &&
    merge.parents[1].sha === approved.sha && shaPattern.test(merge.tree?.sha),
  'The test merge does not match the reviewed head and current base, or has no valid tree.');
  return {pull, merge};
}

async function status(github, context, approved, state, description) {
  await github.rest.repos.createCommitStatus({
    ...context.repo, sha: approved.sha, context: checkName, state,
    target_url: approved.url, description,
  });
}

module.exports = async function ({github, context, core, mode}) {
  const approved = request(context);
  if (mode === 'prepare') {
    const {pull} = await validate(github, context, approved);
    core.setOutput('temporary_ref', approved.ref);
    core.setOutput('merge_sha', pull.merge_commit_sha);
    core.setOutput('base_sha', pull.base.sha);
    core.setOutput('fork_id', String(pull.head.repo.id));
    await github.rest.git.createRef({
      ...context.repo, ref: `refs/${approved.ref}`, sha: pull.merge_commit_sha,
    });
    core.setOutput('ref_created', 'true');
    await status(github, context, approved, 'pending',
      `Approved desktop tests for PR #${approved.number}, head ${approved.sha.slice(0, 12)}.`);
    await core.summary.addHeading('Approved fork desktop tests')
      .addRaw(`PR #${approved.number}\n\nReviewed head: ${approved.sha}\n\n` +
        `Base: ${pull.base.sha}\n\nTested merge: ${pull.merge_commit_sha}\n\n` +
        `Temporary ref: refs/${approved.ref}\n`).write();
    return;
  }

  requireValue(mode === 'finish', 'Unknown approval operation.');
  if (process.env.REF_CREATED !== 'true') return;
  const mergeSha = process.env.APPROVED_MERGE_SHA;
  requireValue(shaPattern.test(mergeSha) && shaPattern.test(process.env.APPROVED_BASE_SHA) &&
    process.env.TEMPORARY_REF === approved.ref &&
    /^[1-9][0-9]*$/.test(process.env.APPROVED_FORK_ID), 'Invalid approval outputs.');
  const checkOwnedRef = async () => {
    const ref = (await github.rest.git.getRef({...context.repo, ref: approved.ref})).data;
    requireValue(ref.object.sha === mergeSha, 'The temporary ref changed; refusing to approve or delete it.');
  };
  try {
    const {pull, merge} = await validate(github, context, approved);
    requireValue(pull.base.sha === process.env.APPROVED_BASE_SHA &&
      String(pull.head.repo.id) === process.env.APPROVED_FORK_ID,
    'The PR head, base, or fork changed. A new approval is required.');
    await checkOwnedRef();
    const testedMerge = (await github.rest.git.getCommit({
      ...context.repo, commit_sha: mergeSha,
    })).data;
    requireValue(testedMerge.parents.length === 2 &&
      testedMerge.parents.every((parent, index) => parent.sha === merge.parents[index].sha) &&
      testedMerge.tree?.sha === merge.tree.sha,
    'The tested merge parents or tree changed. A new approval is required.');
    const passed = ['PREPARE_RESULT', 'START_RESULT', 'TEST_RESULT', 'DEALLOCATE_RESULT']
      .every(key => process.env[key] === 'success');
    await status(github, context, approved, passed ? 'success' : 'failure',
      passed ? 'Full approved desktop suite passed for this exact head and base.' :
        'Approved desktop validation did not complete successfully. See the run.');
  } catch (error) {
    await status(github, context, approved, 'error',
      'Approval expired or could not be verified. Review the current commit and approve again.');
    throw error;
  } finally {
    await checkOwnedRef();
    await github.rest.git.deleteRef({...context.repo, ref: approved.ref});
  }
};

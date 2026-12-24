import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const read = path => JSON.parse(readFileSync(path, 'utf8').replace(/^\uFEFF/, ''));
const runner = fileURLToPath(new URL('./extension-e2e.mjs', import.meta.url));
const wrapper = fileURLToPath(new URL('../../scripts/Test-AutofillNativeIntegration.ps1', import.meta.url));

function plan(groups) {
  assert(groups.length);
  const ids = new Set(), roots = new Set(), pids = new Set();
  for (const group of groups) {
    const { pid, directory, cases } = group;
    assert(Number.isInteger(pid) && pid > 0 && !pids.has(pid));
    pids.add(pid);
    const root = resolve(directory).toLowerCase();
    assert(directory && !roots.has(root));
    roots.add(root);
    assert(cases.length && cases.every(prefix => /^E\d\d[\w-]*$/.test(prefix)));
    group.selected = JSON.parse(execFileSync(process.execPath, [runner, '--list'], {
      env: { ...process.env, YOURSAFE_E2E_CASE_PREFIX: cases.join(',') }
    }));
    assert(cases.every(prefix => group.selected.some(id => id.startsWith(prefix))));
    for (const id of group.selected) {
      assert(!ids.has(id), 'Duplicate case');
      ids.add(id);
      if (id.startsWith('E11')) assert(group.selected.length === 1 && group.minutes === 1);
      if (id.startsWith('E14')) assert(group === groups.at(-1), 'Desktop close must run last');
    }
  }
  return [...ids];
}

function launch(group, runId) {
  const { pid, directory, cases, port = 49173 } = group;
  const child = spawnSync('pwsh', ['-NoProfile', '-File', wrapper, '-ProcessId', String(pid),
    '-TestDirectory', resolve(directory), '-CasePrefix', cases.join(','), '-FixturePort', String(port),
    '-BrowserExecutable', process.env.YOURSAFE_BROWSER_EXECUTABLE,
    '-PlaywrightPackage', process.env.YOURSAFE_PLAYWRIGHT_PACKAGE], {
    stdio: 'inherit', env: { ...process.env, YOURSAFE_CAMPAIGN_RUN: runId }
  });
  const cleanup = read(join(directory, 'ui-results/native-registration-cleanup.json'));
  assert.equal(cleanup.runId, runId);
  const evidence = read(join(directory, 'extension-e2e-results-' + runId, 'results.json'));
  assert.deepEqual(evidence.selected, group.selected);
  return { code: child.status, cleanup, results: evidence.results };
}

function campaign(groups, run, save) {
  const selected = plan(groups);
  const report = { selected, verified: [], failed: [], blocked: [], notRun: [...selected], groups: [], exitCode: 1 };
  save(report);
  let failed = false;
  for (const group of groups) {
    const entry = { runId: randomUUID(), selected: group.selected, restored: false };
    report.groups.push(entry);
    try {
      const { code, cleanup, results } = run(group, entry.runId);
      entry.code = code;
      entry.results = results;
      for (const { id, status } of results) {
        assert(['verified', 'failed', 'blocked'].includes(status));
        report[status].push(id);
        report.notRun = report.notRun.filter(item => item !== id);
      }
      failed ||= code !== 0 && code !== 2;
      entry.restored = cleanup.manifestMatchesBaseline === true && cleanup.cleanupFailures.length === 0 &&
        cleanup.registrations.length === 3 && cleanup.registrations.every(item => item.matchesBaseline === true) &&
        cleanup.environment.length > 0 && cleanup.environment.every(item => item.matchesBaseline === true);
    } catch {
      entry.error = 'Missing or invalid fixture evidence. Check wrapper output.';
    }
    save(report);
    if (!entry.restored) return report;
  }
  report.exitCode = failed || report.failed.length || report.notRun.length ? 1 : report.blocked.length ? 2 : 0;
  save(report);
  return report;
}

if (process.argv[2] === '--self-check') {
  const groups = [{ pid: 1, directory: 'a', cases: ['E08-delete', 'E09'] },
    { pid: 2, directory: 'b', cases: ['E11'], minutes: 1 }, { pid: 3, directory: 'c', cases: ['E14'] }];
  const ok = { matchesBaseline: true };
  const cleanup = { manifestMatchesBaseline: true, registrations: [ok, ok, ok], environment: [ok], cleanupFailures: [] };
  const simulate = group => ({ cleanup, code: group.pid === 1 ? 1 : 0, results: group.pid === 1 ?
    [{ id: group.selected[0], status: 'verified' }, { id: group.selected[0] + '-cleanup', status: 'failed' }] :
    group.selected.map(id => ({ id, status: 'verified' })) });
  const result = campaign(groups, simulate, () => {});
  assert.equal(result.exitCode, 1);
  assert.deepEqual(result.notRun, groups[0].selected.slice(1));
  assert.equal(result.verified.at(-1), groups[2].selected[0]);
  assert.equal(result.failed.length, 1);
  cleanup.manifestMatchesBaseline = false;
  assert.equal(campaign(groups, simulate, () => {}).groups.length, 1);
  cleanup.manifestMatchesBaseline = true;
  cleanup.registrations[0] = { matchesBaseline: false };
  assert.equal(campaign(groups, simulate, () => {}).groups.length, 1);
  console.log('PASS: fixture isolation, incomplete scope and baseline gates');
} else {
  assert(process.env.YOURSAFE_BROWSER_EXECUTABLE && process.env.YOURSAFE_PLAYWRIGHT_PACKAGE);
  const output = resolve('campaign-' + randomUUID() + '.json');
  console.log(output);
  process.exitCode = campaign(read(process.argv[2]), launch, report =>
    writeFileSync(output, JSON.stringify(report, null, 2))).exitCode;
}

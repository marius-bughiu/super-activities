'use strict';

const assert = require('node:assert/strict');
const { spawnSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { after, test } = require('node:test');

const action = path.resolve(__dirname, '../../.github/actions/super-sbom');
const root = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'super sbom ')));
// Windows can hold the copied program for a moment after it has ended.
after(() => fs.rmSync(root, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }));
const tools = path.join(root, 'trusted tools');
fs.mkdirSync(tools);

// Node acts as the installed shim. Its first argument is the script name
// "sbom", which must resolve in the tool directory on both operating systems.
if (process.platform === 'win32') fs.copyFileSync(process.execPath, path.join(tools, 'super.exe'));
else fs.symlinkSync(process.execPath, path.join(tools, 'super'));
fs.writeFileSync(path.join(tools, 'sbom'), `
const fs = require('node:fs');
const path = require('node:path');
const args = process.argv.slice(2);
const target = path.basename(args[0]);
const output = args[args.indexOf('--output') + 1];
console.log('##vso[task.setvariable variable=bad]injected');
console.error('::error::' + process.env.NuGetPackageSourceCredentials_Orders);
if (target === 'failure') process.exit(2);
if (target === 'missing') process.exit(0);
if (process.env.NuGetPackageSourceCredentials_Orders !== 'Username=u;Password=marker') process.exit(3);
if (process.env.GITHUB_OUTPUT || process.env.INPUT_TARGET || process.env.SECRET_TOKEN ||
    process.env.ENDPOINT_AUTH_OTHER || process.env.SYSTEM_ACCESSTOKEN) process.exit(4);
fs.writeFileSync(output, JSON.stringify(args));
if (target === 'unverified') process.exit(1);
`);

function invoke(inputs, expected = 0) {
    const env = {
        ...process.env,
        INPUT_TOOLDIRECTORY: tools, INPUT_TARGET: 'Orders', INPUT_OUTPUT: 'result.json',
        NuGetPackageSourceCredentials_Orders: 'Username=u;Password=marker',
        ...inputs
    };
    const run = spawnSync(process.execPath, [path.join(action, 'index.js')], { cwd: root, env, encoding: 'utf8' });
    assert.ifError(run.error);
    assert.equal(run.status, expected, run.stderr);
    assert.doesNotMatch(run.stdout + run.stderr, /marker|##vso|::error::/);
    if (expected !== 0) return assert.ok(run.stderr.trim());
    return JSON.parse(fs.readFileSync(path.join(root, env.INPUT_OUTPUT), 'utf8'));
}

test('both manifests use the same Node 24 entry point and input names', () => {
    const github = fs.readFileSync(path.join(action, 'action.yml'), 'utf8');
    const azure = JSON.parse(fs.readFileSync(path.join(action, 'task.json'), 'utf8'));
    assert.match(github, /using: node24\s+main: index\.js/);
    assert.equal(azure.execution.Node24.target, 'index.js');
    assert.deepEqual([...github.matchAll(/^  (\w+):$/gm)].map(match => match[1]), azure.inputs.map(i => i.name));
    assert.deepEqual(azure.inputs.filter(i => i.required).map(i => i.name), ['toolDirectory', 'target', 'output']);
});

test('GitHub offline inputs preserve spaces and shell metacharacters as literal arguments', () => {
    const result = invoke({
        GITHUB_ACTIONS: 'true', GITHUB_OUTPUT: 'private-file',
        INPUT_TARGET: 'Order $(false) & batch/project.json', INPUT_OUTPUT: 'first report.json',
        INPUT_OFFLINE: 'local feed', INPUT_TIMESTAMP: '2026-01-02T03:04:05Z'
    });
    assert.deepEqual(result, [
        path.join(root, 'Order $(false) & batch', 'project.json'), '--output', path.join(root, 'first report.json'),
        '--format', 'cyclonedx-1.6', '--offline', path.join(root, 'local feed'), '--timestamp', '2026-01-02T03:04:05Z'
    ]);
});

test('Azure inputs forward feed credentials only through the environment', () => {
    const result = invoke({
        TF_BUILD: 'True', SECRET_TOKEN: 'marker', ENDPOINT_AUTH_OTHER: 'marker', SYSTEM_ACCESSTOKEN: 'marker',
        INPUT_TARGET: 'Orders.nupkg', INPUT_FORMAT: 'spdx-2.3', INPUT_CONFIGFILE: 'trusted.config',
        INPUT_CACHE: 'local cache', INPUT_RID: 'win-x64', INPUT_VERIFYSIGNATURES: 'True'
    });
    assert.deepEqual(result, [
        path.join(root, 'Orders.nupkg'), '--output', path.join(root, 'result.json'), '--format', 'spdx-2.3',
        '--configfile', path.join(root, 'trusted.config'), '--cache', path.join(root, 'local cache'),
        '--rid', 'win-x64', '--verify-signatures'
    ]);
});

test('a failed signature check fails the step and leaves the inventory available', () => {
    invoke({ INPUT_TARGET: 'unverified', INPUT_FORMAT: 'cyclonedx-1.7',
        INPUT_VERIFYSIGNATURES: 'true', INPUT_OUTPUT: 'review.json' }, 1);
    const args = JSON.parse(fs.readFileSync(path.join(root, 'review.json'), 'utf8'));
    assert.ok(args.includes('cyclonedx-1.7'));
    assert.ok(args.includes('--verify-signatures'));
});

test('rejects invalid input and unavailable tools, propagates exit status and checks for output', () => {
    for (const invalid of [
        { INPUT_TOOLDIRECTORY: '.' }, { INPUT_TOOLDIRECTORY: path.join(root, 'absent') },
        { INPUT_TARGET: '' }, { INPUT_OUTPUT: '' }, { INPUT_OUTPUT: '-' }, { INPUT_TARGET: 'marker\nbad' },
        { INPUT_CONFIGFILE: 'feed.config', INPUT_OFFLINE: 'folder' }, { INPUT_FORMAT: 'marker' },
        { INPUT_VERIFYSIGNATURES: 'marker' }, { INPUT_RID: '--help' },
        { INPUT_TARGET: 'missing', INPUT_OUTPUT: 'missing.json' }
    ]) invoke(invalid, 1);
    invoke({ INPUT_TARGET: 'failure', INPUT_FORMAT: 'cyclonedx-1.7' }, 2);
});

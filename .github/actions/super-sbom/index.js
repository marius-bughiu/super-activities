'use strict';

const { spawnSync } = require('node:child_process');
const { statSync } = require('node:fs');
const path = require('node:path');

class InvalidInput extends Error {}

// Both agents uppercase input names and supply INPUT_* variables. GitHub does
// not enforce required inputs, so use the same checks on both platforms.
function input(name) {
    const value = process.env['INPUT_' + name.toUpperCase()] || '';
    if (/[\r\n]/.test(value)) throw new InvalidInput('Use a single line for ' + name + '.');
    return value.trim();
}

function run() {
    const tools = input('toolDirectory');
    const target = input('target');
    const output = input('output');
    if (!path.isAbsolute(tools)) throw new InvalidInput('Set toolDirectory to an absolute, trusted directory.');
    if (!target || !output || output === '-') throw new InvalidInput('Specify a target and an output file.');
    if (input('configFile') && input('offline')) throw new InvalidInput('Choose either configFile or offline.');

    const format = input('format') || 'cyclonedx-1.6';
    if (!['cyclonedx-1.6', 'cyclonedx-1.7', 'spdx-2.3'].includes(format)) throw new InvalidInput('Unsupported format.');
    const verify = input('verifySignatures').toLowerCase() || 'false';
    if (verify !== 'true' && verify !== 'false') throw new InvalidInput('Set verifySignatures to true or false.');

    // Resolve workspace paths before moving the child to the trusted tool directory.
    const file = path.resolve(output);
    const args = ['sbom', path.resolve(target), '--output', file, '--format', format];
    for (const name of ['configFile', 'offline', 'cache']) {
        const value = input(name);
        if (value) args.push('--' + name.toLowerCase(), path.resolve(value));
    }
    for (const name of ['timestamp', 'rid']) {
        const value = input(name);
        if (value.startsWith('-')) throw new InvalidInput('Expected a value for ' + name + '.');
        if (value) args.push('--' + name, value);
    }
    if (verify === 'true') args.push('--verify-signatures');

    // Keep configured NuGet credentials available, but remove agent controls and
    // unrelated Azure task secrets. Child output can contain CI logging commands.
    const env = { ...process.env };
    for (const name of Object.keys(env)) {
        if (/^(INPUT_|GITHUB_|ACTIONS_|ENDPOINT_|SECRET_|SECUREFILE_|VSTS_SECRET_VARIABLES$|SYSTEM_ACCESSTOKEN$)/i.test(name))
            delete env[name];
    }
    const executable = path.join(tools, process.platform === 'win32' ? 'super.exe' : 'super');
    const result = spawnSync(executable, args, { cwd: tools, env, shell: false, stdio: 'ignore' });
    if (result.error || result.signal) throw new InvalidInput('Cannot run Super CLI. Check toolDirectory and the .NET runtime.');
    if (result.status !== 0) {
        console.error(result.status === 1 && verify === 'true'
            ? 'Package signature verification failed. Inspect the SBOM.'
            : 'super sbom failed. Check the target, feeds and new output path.');
        return result.status || 1;
    }
    const report = statSync(file, { throwIfNoEntry: false });
    if (!report?.isFile() || report.size === 0) throw new InvalidInput('Super CLI did not write an SBOM.');
    return 0;
}

try {
    process.exitCode = run();
} catch (error) {
    console.error(error instanceof InvalidInput ? error.message : 'Cannot generate or inspect the SBOM.');
    process.exitCode = 1;
}

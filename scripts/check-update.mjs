#!/usr/bin/env node
// Drives `protostar update` end to end: two real published binaries with different versions, and a local server that
// answers as GitHub's releases API and download host do. Run by CI on Linux and Windows, or by hand:
//
//   node scripts/check-update.mjs
//
// The server's address is compiled into these two binaries with -p:UpdateTestServer (ADR 0003). Everything happens in a
// temp folder with its own HOME and PROTOSTAR_CONFIG_DIR.
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import readline from 'node:readline';
import { fileURLToPath } from 'node:url';

const windows = process.platform === 'win32';
const exe = windows ? '.exe' : '';
const platform = `${{ win32: 'win', darwin: 'osx' }[process.platform] ?? 'linux'}-${process.arch}`;
const asset = `protostar-${platform}${exe}`;
const repo = '/voidprojectssoftware/protostar-cli';
const root = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'protostar-check-update-'));
const OLD = '1.0.0';
const NEW = '1.1.0';

// What the server does, changed by the scenarios.
const gh = { lookups: 0, downloads: 0, agents: new Set(), auth: 0 };
const honest = () => ({ status: 200, stable: NEW, edge: '1.1.1-alpha.0.2', digest: undefined, cut: 0, short: 0, slow: false, lookupDelay: 0 });
let mode = honest();
const files = {};

const server = http.createServer(async (req, res) => {
  const url = req.url ?? '';
  if (url.startsWith(`/repos${repo}/releases/`)) {
    gh.lookups++;
    gh.agents.add(req.headers['user-agent']);
    if (req.headers.authorization) gh.auth++;
    await sleep(mode.lookupDelay);
    if (mode.status !== 200) return res.writeHead(mode.status).end('{}');
    const edge = url.endsWith('/tags/edge');
    // A release by its tag, as `update --version` asks for one: only the two published here exist.
    const pinned = /\/tags\/v([^/]+)$/.exec(url)?.[1];
    if (pinned && !files[pinned]) return res.writeHead(404).end('{}');
    const file = files[pinned ?? NEW];
    const digest = mode.digest === undefined ? `sha256:${sha256(file)}` : mode.digest;
    res.writeHead(200, { 'content-type': 'application/json' });
    return res.end(JSON.stringify({
      tag_name: edge ? 'edge' : `v${pinned ?? mode.stable}`,
      body: edge ? `Version: ${mode.edge}\n\nRolling prerelease.` : 'Notes.',
      assets: [{ name: asset, state: 'uploaded', size: fs.statSync(file).size, digest }],
    }));
  }
  if (url.startsWith(`${repo}/releases/download/`)) {
    gh.downloads++;
    const tag = decodeURIComponent(url.split('/').at(-2));
    const bytes = fs.readFileSync(files[tag.replace(/^v/, '')] ?? files[NEW]);
    if (mode.short) return res.writeHead(200).end(bytes.subarray(0, mode.short));
    res.writeHead(200, { 'content-length': bytes.length });
    if (mode.cut) return res.write(bytes.subarray(0, mode.cut), () => setTimeout(() => res.destroy(), 100));
    if (!mode.slow) return res.end(bytes);
    for (let at = 0; at < bytes.length && !res.destroyed; at += 1 << 20) {
      res.write(bytes.subarray(at, at + (1 << 20)));
      await sleep(100);
    }
    return res.end();
  }
  // Anything else is the CLI using this server as its registry, which has nothing to say.
  res.writeHead(404).end();
});

const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const sha256 = file => createHash('sha256').update(fs.readFileSync(file)).digest('hex');

function environment(dir, extra = {}) {
  const env = { ...process.env };
  for (const name of Object.keys(env))
    // Spectre colours even a pipe under GitHub Actions, which no user's machine does.
    if (/^(PROTOSTAR_|CLAUDE_|GITHUB_|CI$|NO_COLOR$)/.test(name)) delete env[name];
  return { ...env, HOME: dir, USERPROFILE: dir, PROTOSTAR_CONFIG_DIR: path.join(dir, 'config'), PROTOSTAR_CLAUDE: path.join(dir, 'none'), ...extra };
}

function run(file, args, { env, dir = path.dirname(file) } = {}) {
  const child = spawn(file, args, { env: env ?? environment(dir), stdio: ['ignore', 'pipe', 'pipe'] });
  let output = '';
  child.stdout.on('data', d => (output += d));
  child.stderr.on('data', d => (output += d));
  const timer = setTimeout(() => child.kill('SIGKILL'), 120_000);
  const done = new Promise((resolve, reject) => {
    child.on('error', reject);
    child.on('close', code => { clearTimeout(timer); resolve({ code, output: output.trim() }); });
  });
  return Object.assign(done, { child });
}

let count = 0;
/** A folder with the old version installed in it. */
function install(version = OLD) {
  const dir = path.join(work, `case-${++count}`);
  fs.mkdirSync(dir);
  const bin = path.join(dir, `protostar${exe}`);
  fs.copyFileSync(files[version], bin);
  if (!windows) fs.chmodSync(bin, 0o750);
  return { dir, bin };
}

const version = async bin => (await run(bin, ['--version'])).output;
const strays = dir => fs.readdirSync(dir).filter(f => f.startsWith('protostar.'));
const expectedStrays = windows ? ['protostar.exe'] : [];

async function expectUntouched({ dir, bin }) {
  assert.equal(sha256(bin), sha256(files[OLD]), 'the old binary changed');
  assert.equal(await version(bin), OLD);
  assert.deepEqual(strays(dir), expectedStrays);
}

async function expectUpdated({ dir, bin }) {
  assert.equal(sha256(bin), sha256(files[NEW]));
  assert.equal(await version(bin), NEW);
  // On Windows a later run removes the old file, once the system has let go of it.
  for (let tries = 0; tries < 10 && strays(dir).length > expectedStrays.length; tries++) {
    await sleep(500);
    await version(bin);
  }
  assert.deepEqual(strays(dir), expectedStrays);
}

const scenarios = {
  async 'old to new, keeping the file mode'() {
    const it = install();
    const { code, output } = await run(it.bin, ['update']);
    assert.equal(code, 0, output);
    assert.match(output, /Updated protostar from 1\.0\.0 to 1\.1\.0/);
    // What is new comes from the new binary's own changelog, which alone has 1.1.0 (ADR 0005).
    assert.match(output, /What's new:\s+1\.1\.0 \(2027-01-01\)\s+Features\s+cli: a change only 1\.1\.0 has\s+The full changelog: https:\/\/github\.com\//);
    assert.doesNotMatch(output, /0\.10\.0|abcdef0/);
    await expectUpdated(it);
    if (!windows) assert.equal(fs.statSync(it.bin).mode & 0o777, 0o750);
    const again = await run(it.bin, ['update']);
    assert.equal(again.code, 0);
    assert.match(again.output, /Already the newest stable version: 1\.1\.0/);
    return output;
  },

  async 'the progress bar on a terminal'() {
    if (process.platform !== 'linux') return 'skipped: needs script(1) from Linux';
    const it = install();
    mode.slow = true;
    const env = environment(it.dir, { TERM: 'xterm-256color' });
    const { code, output } = await run('script', ['-qec', `'${it.bin}' update`, '/dev/null'], { env, dir: it.dir });
    assert.equal(code, 0, output);
    await expectUpdated(it);
    const frames = output.replace(/\x1b\[[0-9;?]*[A-Za-z]/g, '').split(/[\r\n]+/).filter(l => /Downloading .*\d%/.test(l));
    assert.ok(frames.length > 3, output);
    return [frames[0], frames.at(-1), output.split('\n').at(-1)].join('\n');
  },

  async 'the first run after an upgrade by hand says what is new, once'() {
    if (process.platform !== 'linux') return 'skipped: needs script(1) from Linux';
    // As the install script leaves it: the new binary in place, and this machine's record of the old version.
    const it = install(NEW);
    const record = path.join(it.dir, 'config', 'version-seen.json');
    fs.mkdirSync(path.dirname(record), { recursive: true });
    fs.writeFileSync(record, JSON.stringify({ version: OLD }));
    const env = environment(it.dir, { TERM: 'xterm-256color' });
    const plain = text => text.replace(/\x1b\[[0-9;?]*[A-Za-z]/g, '').replace(/\r/g, '');
    const onTerminal = async () => plain((await run('script', ['-qec', `'${it.bin}' sessions status`, '/dev/null'], { env, dir: it.dir })).output);

    const piped = await run(it.bin, ['sessions', 'status'], { env });
    assert.doesNotMatch(piped.output, /what's new/);
    assert.equal(JSON.parse(fs.readFileSync(record, 'utf8')).version, OLD);

    const first = await onTerminal();
    const second = await onTerminal();
    assert.match(first, /protostar 1\.1\.0: what's new since 1\.0\.0\s+1\.1\.0 \(2027-01-01\)\s+Features\s+cli: a change only 1\.1\.0 has/);
    assert.doesNotMatch(second, /what's new/);
    assert.equal(JSON.parse(fs.readFileSync(record, 'utf8')).version, NEW);
    return first.split('\n').slice(0, 5).join('\n');
  },

  async '--check changes nothing'() {
    const it = install();
    const before = gh.downloads;
    const { code, output } = await run(it.bin, ['update', '--check']);
    // 100, not 0: a newer version is there, which a script acts on; 1 would be a failure to check.
    assert.equal(code, 100, output);
    // It only looked, so it says what it found, never "Not updated" (cli#308).
    assert.match(output, /protostar 1\.1\.0 is available \(you have 1\.0\.0\)/);
    assert.doesNotMatch(output, /Not updated/);
    assert.match(output, /protostar update/);
    const json = await run(it.bin, ['update', '--check', '--json']);
    assert.equal(json.code, 100, json.output);
    assert.deepEqual(JSON.parse(json.output), { outcome: 'available', channel: 'stable', from: '1.0.0', to: NEW });
    assert.equal(gh.downloads, before);
    await expectUntouched(it);
    const newest = await run(install(NEW).bin, ['update', '--check']);
    assert.equal(newest.code, 0, newest.output);
    assert.match(newest.output, /You have the latest \(1\.1\.0\)\./);
    return `${output}\n${json.output}\n${newest.output}`;
  },

  async 'a chosen version: down, again, one that does not exist, then up'() {
    const it = install(NEW);
    // Without a terminal it asks nothing and changes nothing until --yes says so.
    const asked = await run(it.bin, ['update', '--version', OLD]);
    assert.equal(asked.code, 1, asked.output);
    assert.match(asked.output, /Not installed: confirmation is needed .* Pass --yes to install 1\.0\.0/s);
    assert.equal(await version(it.bin), NEW);

    const down = await run(it.bin, ['update', '--version', OLD, '--yes']);
    assert.equal(down.code, 0, down.output);
    assert.match(down.output, /Installed protostar 1\.0\.0 in place of 1\.1\.0, an older version/);
    assert.equal(sha256(it.bin), sha256(files[OLD]));
    assert.equal(await version(it.bin), OLD);

    const again = await run(it.bin, ['update', '--version', OLD, '--yes', '--json']);
    assert.equal(again.code, 0, again.output);
    assert.equal(JSON.parse(again.output).outcome, 'alreadyInstalled');

    const missing = await run(it.bin, ['update', '--version', '9.9.9', '--yes']);
    assert.equal(missing.code, 1, missing.output);
    assert.match(missing.output, /There is no release 9\.9\.9/);
    assert.equal(await version(it.bin), OLD);

    const up = await run(it.bin, ['update', '--version', NEW, '--yes', '--json']);
    assert.equal(up.code, 0, up.output);
    const { path: replaced, ...rest } = JSON.parse(up.output);
    assert.deepEqual(rest, { outcome: 'updated', channel: 'stable', from: OLD, to: NEW });
    // Windows may spell the temp folder in its short 8.3 form on one side, so compare the files, not the strings.
    assert.equal(fs.realpathSync.native(replaced), fs.realpathSync.native(it.bin));
    await expectUpdated(it);
    return [asked, down, again, missing, up].map(r => r.output).join('\n');
  },

  async 'a chosen version is verified as any update is'() {
    const it = install(NEW);
    mode.digest = `sha256:${'0'.repeat(64)}`;
    const { code, output } = await run(it.bin, ['update', '--version', OLD, '--yes']);
    assert.equal(code, 1, output);
    assert.match(output.replace(/\s+/g, ' '), /digest does not match.*protostar 1\.1\.0 is still installed/);
    assert.equal(sha256(it.bin), sha256(files[NEW]));
    return output;
  },

  async 'a wrong digest'() {
    mode.digest = `sha256:${'0'.repeat(64)}`;
    return expectFailure(/digest does not match/);
  },

  async 'no digest'() {
    mode.digest = null;
    return expectFailure(/no sha256 digest/);
  },

  async 'a download cut off'() {
    mode.cut = 5_000_000;
    return expectFailure(/download failed/);
  },

  async 'a download that ends early without an error'() {
    mode.short = 5_000_000;
    return expectFailure(/expected \d+ bytes, got 5000000/);
  },

  async 'a file that is another version than the release'() {
    mode.stable = '1.2.0';
    return expectFailure(/says it is version "1\.1\.0", not 1\.2\.0/);
  },

  async 'GitHub limiting requests'() {
    mode.status = 403;
    return expectFailure(/limiting requests/);
  },

  async 'a kill in the middle, then another update'() {
    const it = install();
    mode.slow = true;
    const update = run(it.bin, ['update']);
    await waitFor(() => strays(it.dir).some(f => f.startsWith('protostar.new-') && fs.statSync(path.join(it.dir, f)).size > 0));
    update.child.kill('SIGKILL');
    await update;
    const left = strays(it.dir);
    assert.equal(sha256(it.bin), sha256(files[OLD]));
    assert.equal(await version(it.bin), OLD);
    mode = honest();
    const next = await run(it.bin, ['update']);
    assert.equal(next.code, 0, next.output);
    await expectUpdated(it);
    return `left behind: ${left.join(', ')}; the next update removed it`;
  },

  async 'Ctrl+C during the download'() {
    if (windows) return 'skipped: no SIGINT to another process on Windows';
    const it = install();
    mode.slow = true;
    const update = run(it.bin, ['update']);
    await waitFor(() => strays(it.dir).some(f => f.startsWith('protostar.new-')));
    update.child.kill('SIGINT');
    const { code, output } = await update;
    assert.equal(code, 1);
    assert.match(output, /Stopped\. protostar 1\.0\.0 is still installed/);
    await expectUntouched(it);
    return output;
  },

  async 'a folder that cannot be written'() {
    if (windows || process.getuid() === 0) return 'skipped: needs a Unix user other than root';
    const it = install();
    fs.mkdirSync(path.join(it.dir, 'config'));
    fs.chmodSync(it.dir, 0o555);
    try {
      const { code, output } = await run(it.bin, ['update']);
      assert.equal(code, 3, output);
      assert.match(output, /You cannot write to/);
      assert.match(output, /install\.sh \| sh$/);
      assert.doesNotMatch(output, /sudo/);
      await expectUntouched(it);
      return output;
    } finally {
      fs.chmodSync(it.dir, 0o755);
    }
  },

  async 'a symlinked install'() {
    if (windows) return 'skipped: creating a symlink needs a privilege on Windows';
    const it = install();
    const link = path.join(it.dir, 'on-path', 'protostar');
    fs.mkdirSync(path.dirname(link));
    fs.symlinkSync(it.bin, link);
    const { code, output } = await run(link, ['update'], { dir: it.dir });
    assert.equal(code, 0, output);
    assert.ok(fs.lstatSync(link).isSymbolicLink());
    assert.equal(await version(link), NEW);
    assert.deepEqual(fs.readdirSync(path.dirname(link)).filter(f => f !== 'config'), ['protostar']);
    await expectUpdated(it);
    return output;
  },

  async 'two updates at once'() {
    const it = install();
    mode.slow = true;
    const first = run(it.bin, ['update']);
    await waitFor(() => strays(it.dir).some(f => f.startsWith('protostar.new-')));
    const second = await run(it.bin, ['update']);
    assert.equal(second.code, 1);
    assert.match(second.output, /Another update is running/);
    const { code, output } = await first;
    assert.equal(code, 0, output);
    await expectUpdated(it);
    return `${second.output}\n${output}`;
  },

  async 'every start during an update finds a whole binary'() {
    if (windows) return 'skipped: Windows has a moment without the file (ADR 0003)';
    const it = install();
    const seen = { [OLD]: 0, [NEW]: 0, cut: 0 };
    let going = true;
    let swapped = false;
    const hammer = Array.from({ length: 4 }, async () => {
      while (going) {
        const after = swapped;
        // Rejects when the file is missing or cannot be executed.
        const { output } = await run(it.bin, ['--version']);
        if (after) assert.equal(output, NEW);
        // Started before the swap and still loading: ADR 0003 says why this can happen.
        if (output === OLD || output === NEW) seen[output]++;
        else if (/Could not load file or assembly|Failed to|BadImageFormat|Failure processing application bundle/.test(output)) seen.cut++;
        else assert.fail(output);
      }
    });
    // Handled from the start, so a start that fails is reported as this case failing, not as a crash of the script.
    const hammered = Promise.all(hammer);
    hammered.catch(() => { going = false; });
    const { code, output } = await run(it.bin, ['update']);
    swapped = true;
    // Until a start that began after the swap has finished, however slow a cold start of the binary is.
    for (const end = Date.now() + 20_000; going && seen[NEW] === 0 && Date.now() < end;) await sleep(100);
    going = false;
    await hammered;
    assert.equal(code, 0, output);
    assert.ok(seen[OLD] > 0 && seen[NEW] > 0 && seen.cut <= hammer.length, JSON.stringify(seen));
    return `${seen[OLD]} starts got ${OLD}, ${seen[NEW]} got ${NEW}, ${seen.cut} were starting at the moment of the swap and stopped`;
  },

  async '`protostar mcp` started before the swap answers after it'() {
    const it = install();
    const env = environment(it.dir, { PROTOSTAR_TOKEN: 'protostar_pat_check' });
    const mcp = spawn(it.bin, ['mcp', '--registry', address()], { env, stdio: ['pipe', 'pipe', 'inherit'] });
    const waiting = new Map();
    readline.createInterface({ input: mcp.stdout }).on('line', line => {
      const message = JSON.parse(line);
      waiting.get(message.id)?.(message);
    });
    const ask = (id, method, params) => new Promise((resolve, reject) => {
      waiting.set(id, resolve);
      setTimeout(() => reject(new Error(`mcp did not answer ${method}`)), 30_000).unref();
      mcp.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', id, method, params })}\n`);
    });
    const hello = await ask(1, 'initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'check', version: '1' } });
    assert.equal(hello.result.serverInfo.version, OLD);
    mcp.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');

    const { code, output } = await run(it.bin, ['update']);
    assert.equal(code, 0, output);
    const during = strays(it.dir);
    assert.equal(sha256(it.bin), sha256(files[NEW]));

    // The first tool call, so everything it needs is used for the first time after the swap.
    const answer = await ask(2, 'tools/call', { name: 'search', arguments: { query: 'anything' } });
    const text = answer.result.content[0].text;
    assert.match(text, /"error":|\\u0022error/);
    assert.doesNotMatch(text, /An error occurred invoking/, 'the running server lost its assemblies');
    const exited = new Promise(resolve => mcp.on('exit', resolve));
    mcp.stdin.end();
    assert.equal(await exited, 0);
    await expectUpdated(it);
    return `beside it while mcp ran: ${during.join(', ') || 'nothing'}\nmcp answered: ${text.slice(0, 200)}`;
  },

  async 'hooks keep working and are not rewritten'() {
    const it = install();
    const harness = path.join(it.dir, 'harness');
    fs.mkdirSync(harness);
    const hooked = await run(it.bin, ['install-hooks', '--yes', '--harness-home', harness]);
    assert.equal(hooked.code, 0, hooked.output);
    const settings = path.join(harness, 'settings.json');
    const before = fs.readFileSync(settings, 'utf8');
    const { code, output } = await run(it.bin, ['update']);
    assert.equal(code, 0, output);
    assert.equal(fs.readFileSync(settings, 'utf8'), before);
    const command = JSON.parse(before).hooks.SessionStart?.[0].hooks[0].command ?? Object.values(JSON.parse(before).hooks)[0][0].hooks[0].command;
    const hook = spawn(command, { shell: true, env: environment(it.dir), stdio: ['pipe', 'pipe', 'pipe'] });
    hook.stdin.end('{}');
    assert.equal(await new Promise(resolve => hook.on('close', resolve)), 0);
    const again = await run(it.bin, ['install-hooks', '--yes', '--harness-home', harness]);
    assert.equal(again.code, 0, again.output);
    assert.equal(fs.readFileSync(settings, 'utf8'), before, 'the new version would write other hooks');
    return `${command} exits 0 after the update; settings.json is the same`;
  },

  async 'the edge track'() {
    // The server's only new binary says 1.1.0, so edge is checked without installing it.
    const it = install();
    const plain = await run(it.bin, ['update', '--check']);
    assert.match(plain.output, /protostar 1\.1\.0 is available \(you have 1\.0\.0\)/);
    const edge = await run(it.bin, ['update', '--check', '--channel', 'edge']);
    assert.match(edge.output, /protostar 1\.1\.1-alpha\.0\.2 is available on edge \(you have 1\.0\.0\)/);
    assert.match(edge.output, /protostar update --channel edge/);
    mode.stable = '0.9.0';
    const back = await run(it.bin, ['update', '--check']);
    assert.match(back.output, /You have the latest \(1\.0\.0\)\. The newest stable release is 0\.9\.0\./);
    assert.equal(back.code, 0, back.output);
    const chosen = await run(it.bin, ['update', '--check', '--channel', 'stable']);
    assert.match(chosen.output, /protostar 0\.9\.0 is available on stable \(you have 1\.0\.0\)/);
    return [edge, back, chosen].map(r => r.output).join('\n');
  },

  async 'the notice: silent in a pipe, once a day on a terminal, never slower'() {
    const it = install();
    const env = environment(it.dir, { PROTOSTAR_TOKEN: 'protostar_pat_check', TERM: 'xterm-256color' });
    const args = ['sync', '--registry', address(), '--harness-home', path.join(it.dir, 'harness')];
    fs.mkdirSync(path.join(it.dir, 'harness'));
    const lookups = async work => { const before = gh.lookups; const result = await work(); return { ...result, lookups: gh.lookups - before }; };

    const piped = await lookups(() => run(it.bin, args, { env }));
    assert.equal(piped.lookups, 0);
    assert.doesNotMatch(piped.output, /is available/);
    if (process.platform !== 'linux') return 'silent in a pipe; the rest needs script(1) from Linux';

    const onTerminal = (more = {}, command = args) =>
      lookups(() => run('script', ['-qec', [it.bin, ...command].map(a => `'${a}'`).join(' '), '/dev/null'], { env: { ...env, ...more }, dir: it.dir }));
    const record = path.join(it.dir, 'config', 'update-check.json');
    const line = /protostar 1\.1\.0 is available, this is 1\.0\.0\./;

    for (const more of [{ PROTOSTAR_NO_UPDATE_CHECK: '1' }, { CI: 'true' }]) assert.equal((await onTerminal(more)).lookups, 0);
    assert.equal((await onTerminal({}, ['search', 'x', '--json', '--registry', address()])).lookups, 0);
    assert.equal((await onTerminal({}, ['--version'])).lookups, 0);

    const first = await onTerminal();
    const second = await onTerminal();
    assert.equal(first.lookups, 1, first.output);
    assert.equal(second.lookups, 0);
    assert.doesNotMatch(second.output, line);

    // A GitHub that does not answer in time: not waited for, and not asked again the same day. The version already
    // known is still shown.
    const yesterday = () => fs.writeFileSync(record, JSON.stringify({ ...JSON.parse(fs.readFileSync(record, 'utf8')), newest: NEW, checkedAt: new Date(Date.now() - 25 * 3600_000) }));
    yesterday();
    mode.lookupDelay = 10_000;
    const started = Date.now();
    const slow = await onTerminal();
    const took = Date.now() - started;
    assert.ok(took < 8_000, `took ${took} ms`);
    assert.match(slow.output, line);
    assert.equal((await onTerminal()).lookups, 0);

    mode = { ...honest(), status: 403 };
    fs.rmSync(record);
    const limited = await onTerminal();
    assert.doesNotMatch(limited.output, line);
    assert.doesNotMatch(limited.output, /GitHub/);
    return `with a GitHub that takes 10 s, the command took ${took} ms\n${slow.output}`;
  },

  async 'only a generic user agent reaches GitHub'() {
    assert.deepEqual([...gh.agents], ['protostar-cli']);
    assert.equal(gh.auth, 0);
    return `${gh.lookups} lookups, ${gh.downloads} downloads`;
  },

  async offline() {
    server.close();
    server.closeAllConnections();
    return expectFailure(/Could not reach GitHub/);
  },
};

async function expectFailure(message) {
  const it = install();
  const { code, output } = await run(it.bin, ['update']);
  assert.equal(code, 1, output);
  const unwrapped = output.replace(/\s+/g, ' ');
  assert.match(unwrapped, message);
  assert.match(unwrapped, /protostar 1\.0\.0 is still installed/);
  await expectUntouched(it);
  return output;
}

async function waitFor(condition) {
  for (let i = 0; i < 600; i++) {
    if (condition()) return;
    await sleep(50);
  }
  throw new Error('waited 30 seconds for nothing');
}

const address = () => `http://127.0.0.1:${server.address().port}`;

await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const origin = address();
let failed = 0;
try {
  // The newer binary gets a release of its own in its changelog, as a release build has, so `update` has notes to print.
  const changelog = path.join(work, 'CHANGELOG-new.md');
  fs.writeFileSync(changelog, `# Changelog\n\n## [${NEW}](https://example.invalid) (2027-01-01)\n\n\n### Features\n\n` +
    `* **cli:** a change only ${NEW} has ([#1](https://example.invalid)) ([abcdef0](https://example.invalid))\n\n`);
  for (const v of [OLD, NEW]) {
    const out = path.join(work, `publish-${v}`);
    console.log(`Publishing ${v} for ${platform} ...`);
    execFileSync('dotnet', [
      'publish', path.join(root, 'src', 'Protostar.Cli', 'Protostar.Cli.csproj'), '-c', 'Release', '-r', platform, '--self-contained', 'true',
      '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true', '-p:ReleaseBuild=true',
      `-p:MinVerVersionOverride=${v}`, `-p:UpdateTestServer=${origin}`, '-o', out, ...(v === NEW ? [`-p:ChangelogFile=${changelog}`] : []),
    ], { stdio: ['ignore', 'ignore', 'inherit'] });
    files[v] = path.join(out, `protostar${exe}`);
  }

  for (const [name, scenario] of Object.entries(scenarios)) {
    mode = honest();
    try {
      const said = await scenario();
      console.log(`ok    ${name}\n${said.replace(/^/gm, '        ')}`);
    } catch (error) {
      failed++;
      console.log(`FAIL  ${name}\n${String(error.stack ?? error).replace(/^/gm, '        ')}`);
    }
  }
} finally {
  server.close();
  server.closeAllConnections();
  fs.rmSync(work, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}
console.log(failed ? `${failed} failed` : 'All passed');
process.exit(failed ? 1 : 0);

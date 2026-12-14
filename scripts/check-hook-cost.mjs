#!/usr/bin/env node
// Holds ADR 0006's hook cost budget ("The hook cost budget"): what telemetry adds to a hook, off, on with a collector
// that answers, and on with one that never answers. Run by CI on ubuntu, or by hand on Linux:
//
//   node scripts/check-hook-cost.mjs                    publish as edge.yml does, then measure
//   node scripts/check-hook-cost.mjs --binary <path>    measure a binary already published
//   node scripts/check-hook-cost.mjs --runs 30          runs per invocation (default 30)
//   node scripts/check-hook-cost.mjs --no-namespace     use the host's network even where unshare -rn is allowed
//   node scripts/check-hook-cost.mjs --baseline-ref origin/main   also publish the merge base with that ref (CI does)
//   node scripts/check-hook-cost.mjs --baseline <path>  also measure a binary already published from the base
//
// Each invocation is run once to warm up, then the runs are interleaved: every round runs each invocation once, in an
// order rotated each round, so load that drifts during the check falls on all of them alike. Wall time includes
// process start. The budget compares against `--version` and the off hook from the same run, so the runner's speed
// mostly cancels out. Fails (exit 1) when a budget is missed, and prints the table either way.
//
// The base: comparing against `--version` from the same binary cannot see a change that slows every command alike,
// such as building the providers when no endpoint is set (both get slower, the difference does not move). So when a
// base is given, its off `--version` and ignored hook are measured in the same rounds, and neither may be more than
// BUDGET.offAgainstBase slower than the base's: off costs nothing (ADR 0006), and the allowance is noise.
//
// Isolation: when `unshare -rn` is allowed, the measurements run in a network namespace of their own with only a
// loopback, so the only thing a run can reach is this script's receivers. Where it is not (some hosted runners), the
// runs have the host's network and every address protostar could reach is pinned: the registry is unroutable and the
// OTLP endpoint is one of this script's receivers or the black-holed address. The table says which was used.
//
// Black holes: a collector that never answers is measured two ways. "silent" is a local listener that accepts the
// connection and never answers a request (a hung collector). "unroutable" is 10.255.255.1, whose connection attempt is
// never answered at all (a host that is gone, or a firewall that drops). Inside the namespace it is routed to the
// loopback, which drops packets for an address it does not have. It is used only when a probe shows it really
// black-holes: a refused or unreachable address fails fast and would hide a deadline bug.
//
// Everything happens in a temp folder with its own HOME and PROTOSTAR_CONFIG_DIR. Telemetry goes nowhere but the
// script's own receivers and the black-holed address.
import { execFileSync, spawn, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import http from 'node:http';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const BUDGET = { off: 100, on: 300, blackHole: 450, offAgainstBase: 50 };
const BLACK_HOLE = '10.255.255.1';

const args = process.argv.slice(2);
const option = name => {
  const at = args.indexOf(name);
  return at >= 0 ? args[at + 1] : undefined;
};
const runs = Number(option('--runs') ?? 30);
const inside = args.includes('--inside');
const script = fileURLToPath(import.meta.url);
const root = path.dirname(path.dirname(script));

if (process.platform === 'win32') {
  console.error('check-hook-cost runs on Linux (ADR 0006 measures the budget on the ubuntu runner).');
  process.exit(2);
}

if (!inside) {
  const binary = option('--binary') ? path.resolve(option('--binary')) : publish(root);
  const baseline = option('--baseline') ? path.resolve(option('--baseline'))
    : option('--baseline-ref') ? publishBase(option('--baseline-ref')) : undefined;
  if (baseline) args.push('--baseline', baseline);
  if (!args.includes('--no-namespace') && canIsolate()) {
    // Re-run this script in a network namespace of its own, with its loopback up, to measure.
    const result = spawnSync('unshare', ['-rn', 'sh', '-c', 'ip link set lo up && ip route add 10.255.255.0/24 dev lo && exec "$0" "$@"',
      process.execPath, script, '--inside', '--binary', binary, ...(baseline ? ['--baseline', baseline] : []),
      '--runs', String(runs), '--isolation', 'network namespace (unshare -rn)'],
      { stdio: 'inherit' });
    process.exit(result.status ?? 1);
  }
  args.push('--binary', binary, '--isolation', 'none: host network, unroutable registry, endpoints pinned');
}

await measure(option('--binary'), option('--baseline'), option('--isolation'));

// The merge base of HEAD and ref, published from a detached worktree of it, which is removed again.
function publishBase(ref) {
  const commit = execFileSync('git', ['merge-base', 'HEAD', ref], { cwd: root, encoding: 'utf8' }).trim();
  const tree = fs.mkdtempSync(path.join(os.tmpdir(), 'protostar-hook-cost-base-'));
  console.log(`Base: ${ref}, merge base ${commit.slice(0, 7)}`);
  execFileSync('git', ['worktree', 'add', '--detach', tree, commit], { cwd: root, stdio: 'ignore' });
  try {
    return publish(tree);
  } finally {
    execFileSync('git', ['worktree', 'remove', '--force', tree], { cwd: root, stdio: 'ignore' });
  }
}

function publish(from) {
  const platform = `${{ darwin: 'osx' }[process.platform] ?? 'linux'}-${process.arch}`;
  const out = fs.mkdtempSync(path.join(os.tmpdir(), 'protostar-hook-cost-publish-'));
  console.log(`Publishing ${platform}, self-contained, single file, compressed (as edge.yml does) to ${out}`);
  execFileSync('dotnet', ['publish', path.join(from, 'src/Protostar.Cli/Protostar.Cli.csproj'),
    '-c', 'Release', '-r', platform, '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true', '-p:ReleaseBuild=true',
    '-o', out, '--nologo', '-v', 'quiet'], { stdio: 'inherit' });
  return path.join(out, 'protostar');
}

function canIsolate() {
  if (process.platform !== 'linux') return false;
  const probe = spawnSync('unshare', ['-rn', 'sh', '-c', 'ip link set lo up'], { stdio: 'ignore' });
  return probe.status === 0;
}

async function measure(binary, baseline, isolation) {
  const work = fs.mkdtempSync(path.join(os.tmpdir(), 'protostar-hook-cost-'));
  const home = path.join(work, 'home');
  fs.mkdirSync(home);

  const answering = await answeringReceiver();
  const silent = await silentReceiver();
  const unroutable = await blackHoles(BLACK_HOLE, 4318) ? `http://${BLACK_HOLE}:4318` : null;

  const base = environment(home);
  const hook = ['capture', '--hook', 'UserPromptSubmit'];
  const invocations = [
    { name: 'off: --version', args: ['--version'], env: base },
    { name: 'off: capture UserPromptSubmit (ignored)', args: hook, env: base },
    { name: 'on, answering: capture UserPromptSubmit', args: hook, env: { ...base, OTEL_EXPORTER_OTLP_ENDPOINT: answering.url } },
    { name: 'black hole, silent: capture UserPromptSubmit', args: hook, env: { ...base, OTEL_EXPORTER_OTLP_ENDPOINT: silent.url }, blackHole: true },
  ];
  if (unroutable)
    invocations.push({ name: `black hole, unroutable: capture UserPromptSubmit`, args: hook, env: { ...base, OTEL_EXPORTER_OTLP_ENDPOINT: unroutable }, blackHole: true });
  for (const invocation of invocations) invocation.binary = binary;
  const based = baseline ? [
    { name: 'base, off: --version', args: ['--version'], env: base, binary: baseline },
    { name: 'base, off: capture UserPromptSubmit (ignored)', args: hook, env: base, binary: baseline },
  ] : [];
  invocations.push(...based);

  for (const invocation of invocations) {
    invocation.times = [];
    await run(invocation);
  }
  const tracesBefore = answering.traces;
  const connectedBefore = silent.connections;

  for (let round = 0; round < runs; round++) {
    for (let i = 0; i < invocations.length; i++) {
      const invocation = invocations[(i + round) % invocations.length];
      invocation.times.push(await run(invocation));
    }
  }

  answering.server.close();
  silent.close();
  fs.rmSync(work, { recursive: true, force: true });

  const stat = invocation => {
    const sorted = [...invocation.times].sort((a, b) => a - b);
    const at = q => sorted[Math.min(sorted.length - 1, Math.ceil(q * sorted.length) - 1)];
    return { p50: at(0.5), p90: at(0.9), max: sorted.at(-1) };
  };
  const stats = new Map(invocations.map(invocation => [invocation, stat(invocation)]));
  const [version, off, on] = invocations.map(invocation => stats.get(invocation));
  const blackHoleMax = Math.max(...invocations.filter(i => i.blackHole).map(i => stats.get(i).max));

  const checks = [
    { name: 'Off: ignored hook p50 minus --version p50', value: off.p50 - version.p50, limit: BUDGET.off },
    { name: 'On, receiver answering: hook p50 minus the off hook p50', value: on.p50 - off.p50, limit: BUDGET.on },
    { name: 'On, receiver black-holed: any black-holed hook max minus the off hook p50', value: blackHoleMax - off.p50, limit: BUDGET.blackHole },
  ];
  if (based.length)
    checks.push(
      { name: "Off, against the base: --version p50 minus the base's", value: version.p50 - stats.get(based[0]).p50, limit: BUDGET.offAgainstBase },
      { name: "Off, against the base: ignored hook p50 minus the base's", value: off.p50 - stats.get(based[1]).p50, limit: BUDGET.offAgainstBase });
  const problems = [];
  // A receiver that heard nothing means telemetry never turned on, and the numbers measure nothing.
  // The hook's span may miss its deadline now and then on a slow runner, which ADR 0006 allows; most must arrive.
  const delivered = answering.traces - tracesBefore;
  if (delivered < runs / 2) problems.push(`the answering receiver got the hook's spans from ${delivered} of ${runs} runs`);
  if (silent.connections - connectedBefore < runs) problems.push(`the silent receiver got ${silent.connections - connectedBefore} connections in ${runs} runs`);
  const failed = [...invocations].filter(i => i.failure).map(i => `${i.name}: ${i.failure}`);
  problems.push(...failed);

  const ms = value => `${Math.round(value)} ms`;
  const lines = [
    `### Hook cost (ADR 0006), ${runs} runs each, interleaved, after one warm-up`,
    '',
    `Isolation: ${isolation}. Black hole: silent local listener${unroutable ? `, and ${BLACK_HOLE} (probed: it black-holes)` : `; ${BLACK_HOLE} not used (probed: it does not black-hole here)`}. Base: ${baseline ? "measured in the same rounds" : "none given, so the base row is skipped"}. Spans delivered to the answering receiver: ${delivered} of ${runs} runs. Load average: ${os.loadavg().map(l => l.toFixed(2)).join(', ')} on ${os.cpus().length} CPUs.`,
    '',
    '| Invocation | p50 | p90 | max |',
    '|---|---|---|---|',
    ...invocations.map(i => `| ${i.name} | ${ms(stats.get(i).p50)} | ${ms(stats.get(i).p90)} | ${ms(stats.get(i).max)} |`),
    '',
    '| Budget | Measured | Limit | |',
    '|---|---|---|---|',
    ...checks.map(c => `| ${c.name} | ${ms(c.value)} | ${ms(c.limit)} | ${c.value <= c.limit ? 'met' : '**missed**'} |`),
    ...(problems.length ? ['', '**Not a valid measurement:**', ...problems.map(p => `- ${p}`)] : []),
    '',
  ];
  const text = lines.join('\n');
  console.log(text);
  if (process.env.GITHUB_STEP_SUMMARY) fs.appendFileSync(process.env.GITHUB_STEP_SUMMARY, text + '\n');

  const missed = checks.filter(c => c.value > c.limit);
  if (missed.length || problems.length) {
    console.error(`check-hook-cost: ${missed.length ? `missed ${missed.map(c => c.name).join('; ')}` : ''}${missed.length && problems.length ? '; ' : ''}${problems.join('; ')}`);
    process.exit(1);
  }
  console.log('check-hook-cost: every budget met.');
}

// The environment of every run: a temp HOME and config folder, nothing protostar or OpenTelemetry from the caller's
// environment, and a registry nothing can reach (an ignored hook never contacts it; this pins it if one did).
function environment(home) {
  const env = { ...process.env };
  for (const name of Object.keys(env))
    if (/^(PROTOSTAR_|OTEL_|TRACEPARENT$|TRACESTATE$|CLAUDE_|GITHUB_|CI$|NO_COLOR$)/.test(name)) delete env[name];
  return {
    ...env,
    HOME: home,
    USERPROFILE: home,
    PROTOSTAR_CONFIG_DIR: path.join(home, 'config'),
    PROTOSTAR_CLAUDE: path.join(home, 'none'),
    PROTOSTAR_REGISTRY_URL: `http://${BLACK_HOLE}:9`,
  };
}

// One run, timed from spawn until the process has exited and closed its output: what a harness waits for.
function run(invocation) {
  return new Promise(resolve => {
    const started = process.hrtime.bigint();
    const child = spawn(invocation.binary, invocation.args, { env: invocation.env, stdio: ['pipe', 'pipe', 'pipe'] });
    let output = '';
    child.stdout.on('data', chunk => { output += chunk; });
    child.stderr.on('data', chunk => { output += chunk; });
    child.on('error', error => { invocation.failure ??= error.message; resolve(0); });
    child.on('close', code => {
      const elapsed = Number(process.hrtime.bigint() - started) / 1e6;
      if (code !== 0) invocation.failure ??= `exit ${code}: ${output.trim().slice(0, 300)}`;
      resolve(elapsed);
    });
    child.stdin.end(invocation.args[0] === 'capture' ? '{}' : '');
  });
}

// An OTLP receiver that answers every request 200, as a collector would. It counts the trace exports that carried
// something (protostar also asks with an empty one at start-up, to learn whether the collector is there).
function answeringReceiver() {
  const receiver = { traces: 0 };
  receiver.server = http.createServer((req, res) => {
    let bytes = 0;
    req.on('data', chunk => { bytes += chunk.length; });
    req.on('end', () => {
      if (req.url.endsWith('/v1/traces') && bytes > 0) receiver.traces++;
      res.writeHead(200, { 'content-type': 'application/x-protobuf' }).end();
    });
  });
  return new Promise(resolve => receiver.server.listen(0, '127.0.0.1', () => {
    receiver.url = `http://127.0.0.1:${receiver.server.address().port}`;
    resolve(receiver);
  }));
}

// A collector that never answers: the connection is accepted (the kernel completes the handshake) and nothing is ever
// sent back, so the exporter waits until its own deadline.
function silentReceiver() {
  const sockets = new Set();
  const receiver = { connections: 0 };
  const server = net.createServer(socket => {
    receiver.connections++;
    sockets.add(socket);
    socket.on('data', () => {});
    socket.on('error', () => {});
    socket.on('close', () => sockets.delete(socket));
  });
  receiver.close = () => {
    for (const socket of sockets) socket.destroy();
    server.close();
  };
  return new Promise(resolve => server.listen(0, '127.0.0.1', () => {
    receiver.url = `http://127.0.0.1:${server.address().port}`;
    resolve(receiver);
  }));
}

// Whether a connection to host:port neither succeeds nor fails within a second and a half: a real black hole.
function blackHoles(host, port) {
  return new Promise(resolve => {
    const socket = net.connect({ host, port });
    const timer = setTimeout(() => { socket.destroy(); resolve(true); }, 1500);
    const settle = () => { clearTimeout(timer); socket.destroy(); resolve(false); };
    socket.on('connect', settle);
    socket.on('error', settle);
  });
}

#!/usr/bin/env node
// TEMPORARY (cli#302, removed before the final push): how often a hook delivers its span within its 300 ms deadline,
// and how long its flush takes, for several binaries measured in the same interleaved rounds.
//
//   node scripts/diag-hook-flush.mjs --binary base=<path> --binary head=<path> [--runs 30]
//
// Each run is `capture --hook UserPromptSubmit` with a temp HOME and an OTLP endpoint at a local receiver that answers
// 200. Per run: wall time, when the probe (the empty export) arrived, whether the span arrived, and the flush: the
// span's arrival minus the root span's end time read from the export (both on this machine's clock). Run unloaded,
// then with a busy loop on every CPU (as a loaded test runner).
import { spawn, fork } from 'node:child_process';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';

if (process.argv[2] === '--burn') { for (;;) { /* spin */ } }

const args = process.argv.slice(2);
const binaries = [];
for (let i = 0; i < args.length; i++) if (args[i] === '--binary') { const [name, file] = args[++i].split(/=(.*)/s); binaries.push({ name, file }); }
const runs = Number(args[args.indexOf('--runs') + 1] || 30) || 30;

// Each run sends to its own path, /r<id>/v1/traces, so runs at the same time are told apart.
const requests = new Map();
let nextId = 0;
const server = http.createServer((req, res) => {
  const chunks = [];
  req.on('data', c => chunks.push(c));
  req.on('end', () => {
    const id = Number(/^\/r(\d+)\//.exec(req.url)?.[1]);
    requests.get(id)?.push({ at: Date.now(), path: req.url, body: Buffer.concat(chunks) });
    res.writeHead(200, { 'content-type': 'application/x-protobuf' }).end();
  });
});
await new Promise(r => server.listen(0, '127.0.0.1', r));
const url = `http://127.0.0.1:${server.address().port}`;

const home = fs.mkdtempSync(path.join(os.tmpdir(), 'protostar-diag-'));
const env = { ...process.env };
for (const name of Object.keys(env)) if (/^(PROTOSTAR_|OTEL_|TRACEPARENT$|TRACESTATE$|CLAUDE_)/.test(name)) delete env[name];
Object.assign(env, { HOME: home, USERPROFILE: home, PROTOSTAR_CONFIG_DIR: path.join(home, 'config'), PROTOSTAR_CLAUDE: path.join(home, 'none'),
  PROTOSTAR_REGISTRY_URL: 'http://10.255.255.1:9' });

// The root span's end time (unix ms) in an ExportTraceServiceRequest: resource_spans(1) > scope_spans(2) > spans(2) > end_time_unix_nano(8).
function endTimes(buffer) {
  const ends = [];
  const walk = (buf, depth) => {
    let at = 0;
    const varint = () => { let v = 0n, s = 0n; for (;;) { const b = buf[at++]; v |= BigInt(b & 0x7f) << s; s += 7n; if (!(b & 0x80)) return v; } };
    while (at < buf.length) {
      const key = Number(varint()); const field = key >> 3; const type = key & 7;
      if (type === 0) varint();
      else if (type === 1) { if (depth === 3 && field === 8) ends.push(Number(buf.readBigUInt64LE(at) / 1000000n)); at += 8; }
      else if (type === 5) at += 4;
      else if (type === 2) {
        const length = Number(varint()); const inner = buf.subarray(at, at + length); at += length;
        if ((depth === 0 && field === 1) || (depth === 1 && field === 2) || (depth === 2 && field === 2)) walk(inner, depth + 1);
      } else return;
    }
  };
  walk(buffer, 0);
  return ends;
}

function run(binary) {
  return new Promise(resolve => {
    const id = nextId++;
    const mine = [];
    requests.set(id, mine);
    const started = Date.now();
    const child = spawn(binary.file, ['capture', '--hook', 'UserPromptSubmit'], { env: { ...env, PROTOSTAR_DIAG_302: '1', OTEL_EXPORTER_OTLP_ENDPOINT: `${url}/r${id}` }, stdio: ['pipe', 'ignore', 'pipe'] });
    let stderr = '';
    child.stderr.on('data', c => { stderr += c; });
    child.on('close', () => {
      const exited = Date.now();
      const requests = mine;
      const probe = requests.find(r => r.path.endsWith('/v1/traces') && r.body.length === 0);
      const span = requests.find(r => r.path.endsWith('/v1/traces') && r.body.length > 0);
      const end = span ? Math.max(...endTimes(span.body)) : undefined;
      const marks = {};
      for (const line of stderr.split(/\r?\n/)) { const m = /^diag302 (\S+) (\d+)/.exec(line); if (m && !(m[1] in marks)) marks[m[1]] = Number(m[2]); }
      resolve({ marks, wall: exited - started, probe: probe ? probe.at - started : undefined, delivered: !!span,
        flush: span && Number.isFinite(end) ? span.at - end : undefined, spanAt: span ? span.at - started : undefined });
    });
    child.stdin.on('error', () => {});
    child.stdin.end('{}');
  });
}

const stat = values => {
  const s = values.filter(v => v !== undefined).sort((a, b) => a - b);
  if (!s.length) return 'n/a';
  const at = q => s[Math.min(s.length - 1, Math.ceil(q * s.length) - 1)];
  return `${at(0.5)} / ${at(0.9)} / ${s.at(-1)}`;
};

const stat0 = (r, label) => { const s = r.map(x => x.marks[label]).filter(v => v !== undefined).sort((a, b) => a - b); return s[Math.floor(s.length / 2)] ?? 1e9; };
const lines = [`### Hook flush diagnostic (cli#302), ${runs} runs each, interleaved, ${os.cpus().length} CPUs, ${process.platform}`, ''];
// unloaded: one hook at a time. concurrent: each round starts every binary twice at once (hooks beside each other, as
// in a test suite). half / fully loaded: one hook at a time beside a busy loop on half / every CPU.
const cpus = os.cpus().length;
const conditions = [
  { name: 'unloaded', burners: 0, copies: 0 },
  { name: 'concurrent (every binary twice at once each round)', burners: 0, copies: 2 },
  { name: `half loaded (busy loop on ${Math.ceil(cpus / 2)} of ${cpus} CPUs)`, burners: Math.ceil(cpus / 2), copies: 0 },
  { name: `fully loaded (busy loop on every CPU)`, burners: cpus, copies: 0 },
];
for (const condition of conditions) {
  const load = condition.name;
  const burners = Array.from({ length: condition.burners }, () => fork(process.argv[1], ['--burn'], { stdio: 'ignore' }));
  if (burners.length) await new Promise(r => setTimeout(r, 1000));
  const results = new Map(binaries.map(b => [b, []]));
  for (const b of binaries) await run(b);
  for (let round = 0; round < runs; round++) {
    if (condition.copies) {
      const started = binaries.flatMap(b => Array.from({ length: condition.copies }, () => run(b).then(r => results.get(b).push(r))));
      await Promise.all(started);
      continue;
    }
    for (let i = 0; i < binaries.length; i++) { const b = binaries[(i + round) % binaries.length]; results.get(b).push(await run(b)); }
  }
  for (const burner of burners) burner.kill();
  lines.push(`**${load}** (p50 / p90 / max, ms; times from spawn)`, '',
    '| Binary | Delivered | Wall | Probe answered | Span arrived | Flush (span end to arrival) |', '|---|---|---|---|---|---|',
    ...binaries.map(b => { const r = results.get(b); return `| ${b.name} | ${r.filter(x => x.delivered).length} of ${r.length} | ${stat(r.map(x => x.wall))} | ${stat(r.map(x => x.probe))} | ${stat(r.map(x => x.spanAt))} | ${stat(r.map(x => x.flush))} |`; }), '');
  for (const b of binaries) {
    const r = results.get(b);
    const labels = [...new Set(r.flatMap(x => Object.keys(x.marks)))];
    if (!labels.length) continue;
    labels.sort((x, y) => stat0(r, x) - stat0(r, y));
    lines.push(`Timeline, ${b.name} (ms since process start, p50 / p90 / max, runs that reached it):`, '', '| Mark | Time | Runs |', '|---|---|---|',
      ...labels.map(l => `| ${l} | ${stat(r.map(x => x.marks[l]))} | ${r.filter(x => l in x.marks).length} |`), '');
  }
}
server.close();
fs.rmSync(home, { recursive: true, force: true });
const text = lines.join('\n');
console.log(text);
if (process.env.GITHUB_STEP_SUMMARY) fs.appendFileSync(process.env.GITHUB_STEP_SUMMARY, text + '\n');

# 0009. A backup fills the uplink, several chunks at once

- **Status:** accepted 2026-12-24
- **Date:** 2026-12-24
- **Issue:** protostar-cli#418

## Context

The owner's first full backup to the hosted registry, 2,747 transcripts and 24 GB, estimated about two hours and was
stopped. The registry's own telemetry showed why: it spent about 108 ms on each chunk, while the CLI waited about 2.6 s for
each. `SessionSyncService` sent one transcript at a time and one chunk at a time, each at most 8 MiB before compression, so
the uplink sat idle while every request waited for its answer. The owner asked for a faster way, "like a direct S3 bucket
upload", and then: "We need to make sure we are running at maximum upload speed for the given upload rate the user has."

## Decision

**Several chunks in flight, of different transcripts, as many as make the backup faster.** A backup a person starts
(`sessions push`, setup's backup) has a worker per transcript up to a ceiling; each worker sends its transcript's chunks in
order, so one transcript's chunks are never reordered. `UploadPacer` decides how many chunks are in flight at once:

- It starts at 2 and measures rounds: once the uploads let in before a round have finished, the bytes sent (compressed)
  by the next few, over their time, smoothed over the rounds at each number in flight, since one round's rate swings by
  a tenth or more. While one more in flight is at least 5% faster than one fewer, it adds one. When one more adds less,
  the uplink is full and it stops growing, keeping that last one: on a full uplink it costs a little waiting, and one
  too few leaves the uplink idle. Every few rounds it tries one more again, and takes it back if it gains nothing.
- When uploads at the same number in flight take half again as long as they did and the rate has fallen to three
  quarters, something else shares the uplink: it takes a quarter off. A `429` or `503` from the registry, even one a
  retry got past, halves the number at once. A chunk the registry still refuses after `RegistryRetry`'s attempts is sent
  again after a pause, not failed.
- Uploads start no closer together than an upload's usual time over the number in flight. Uploads that start together
  finish together and then all wait for their answers together, which leaves the uplink idle each time; spread out, one
  is always sending. Without this, a simulated 5 MB/s uplink with a 300 ms wait reached 84% at 2 in flight; with it, 98%.
- The ceiling is 8 (`--max-uploads`, 1 to 8), under the hosted registry's reserved concurrency of 10, which hooks and
  `protostar mcp` share. `--uploads N` fixes the number instead, for diagnosing.

**Fuller chunks.** A chunk is read up to 16 MiB, the most the registry takes (`Transcript.MaxChunkBytes`), then cut to the
served `transcriptChunkBytes` as sent. The last chunk's compression ratio says where to cut, and the bytes compressed to
measure are the bytes sent, so a chunk is compressed once rather than up to three times.

**Hooks do not change.** A hook's push, and the retries it makes, send one chunk at a time with no pacer, as before.

**The run connects once.** The workers share one connection, made by the first that needs it while the others wait, so a
stored sign-in is refreshed at most once (cli#415).

The progress line says how fast it is sending (`sending 4.8 MB/s`, compressed, over the last ten seconds), and the time
left stays the average rate since the first bytes moved.

### Not direct to S3

Presigned uploads to the registry's bucket cannot beat the owner's uplink either, which this already fills. They need
new endpoints, the registry reading each chunk back from S3 to check its hash, cut lines and index it, ownership checks
on every key (registry ADR 0016) and cleanup of abandoned uploads. Revisit only if a backup still leaves the uplink
mostly idle after this.

## Consequences

- A backup holds up to 8 chunks in memory at once, about 8 times 16 MiB read plus what they compress to, at most.
- A slow uplink now carries several requests at once, so each takes longer. The pacer holds at the number that adds
  speed, which on a slow uplink is 1 or 2, so each request still has the whole uplink's time to finish in.
- The hosted registry sees up to 8 of one machine's chunk uploads at once, and fewer as soon as it refuses one.
- What a backup costs in ingress is unchanged: the same bytes are sent, compressed as before, in fewer, larger requests.

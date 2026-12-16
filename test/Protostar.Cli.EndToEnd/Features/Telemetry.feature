Feature: One trace from a CLI command through the registry to the database, failures findable, no content
  As a developer who sends protostar's telemetry to a collector
  I want each command to arrive as one trace, from the CLI's root span through its HTTP request and the registry's
  endpoint and service to the database and the object store, with failures marked at both ends
  So that I can see where a slow or failing command spent its time, without the collector ever holding my work

  CLI ADR 0006, "Proving it". The CLI is the binary built from this checkout, run as a user runs it with a temp home,
  config folder and harness. The registry is the image pinned in registry-image.txt, in Development with the dev
  sign-in, over its own Postgres and RustFS. Both programs export OTLP/HTTP to one real OpenTelemetry Collector, which
  writes OTLP JSON to a file that each scenario reads, bounded, until what it expects is there. A scenario finds its
  command's trace by the CLI process's id on the root span. The two programs keep separate clocks, so across the
  process boundary only parents and order are asserted, never that a child's time lies inside its parent's.

  Scenario: A command is one trace, from the CLI's root span through the registry's service to the database
    Given telemetry is on
    And I am signed in with the dev sign-in
    And a skill "e2e-traced" on this machine
    When I run "skills push {skill} --harness-home {harness}"
    Then the command exits 0
    And its trace holds the root "protostar skills push" with "process.exit.code" "0"
    And the root has a Client span "POST" with "server.address" "localhost" for "/v1/skills"
    And the registry's Server span "POST /v1/skills/" is the child of that Client span, from the service "protostar-registry"
    And "SkillPushService.Push" is the child of that Server span, with:
      | attribute               | value   |
      | protostar.resource.kind | skill   |
      | protostar.resource.name | {skill} |
      | protostar.outcome       | created |
    And "SkillPushService.Push" has Client spans of the "Npgsql" source under it
    And every child starts and ends within its parent's time on the same side of the process boundary
    And every span of the trace has status Unset

  Scenario: A hook's push joins the hook's trace, from another process
    Given telemetry is on
    And I am signed in with the dev sign-in
    And a session transcript on this machine
    When the Stop hook fires for the transcript
    Then the command exits 0
    And its trace holds the root "protostar capture" with "protostar.hook.event" "Stop"
    And the trace holds "protostar sessions push" as the child of the hook's root, from another process
    And the registry's Server span "POST /v1/transcripts/{harness}/{key}/content" is in the trace under the push's Client span
    And "TranscriptService.Append" is the child of that Server span, with:
      | attribute         | value |
      | protostar.outcome | ok    |

  Scenario: No content, search text, token or local path leaves either program
    Given telemetry is on
    And I am signed in with the dev sign-in
    And a canary made for this run
    And a skill "e2e-canary" whose body holds the canary
    And a session transcript holding the canary
    And a memory file holding the canary
    When I run "skills push {skill} --harness-home {harness}"
    And I run "sessions push --harness-home {harness}"
    And I run "memories push --harness-home {harness}"
    And I run "search {canary}"
    Then every one of those commands exited 0 and left its trace at the collector, with the registry's spans in it
    And the search found the session
    And no exported value from either program holds the canary
    And no exported value from either program holds the access or refresh token
    And no value the CLI exported holds this machine's temp folder

  Scenario: Signed in with no endpoint of its own, a command's trace goes through the registry's relay
    Given no telemetry endpoint is configured
    And I am signed in with the dev sign-in
    And a skill "e2e-relayed" on this machine
    When I run "skills push {skill} --harness-home {harness}"
    Then the command exits 0
    And its trace holds the root "protostar skills push" with "process.exit.code" "0"
    And the root arrived through the registry's relay, stamped with the signed-in user
    And the root has a Client span "POST" with "server.address" "localhost" for "/v1/skills"
    And the registry's Server span "POST /v1/skills/" is the child of that Client span, from the service "protostar-registry"
    And no exported value from either program holds the access or refresh token

  Scenario: Turned off, the CLI sends nothing, even through the relay, and the registry's span has no parent
    Given telemetry is turned off with protostar telemetry off
    And I am signed in with the dev sign-in
    And a skill "e2e-untraced" on this machine
    When I run "skills push {skill} --harness-home {harness}"
    Then the command exits 0
    And the registry's "SkillPushService.Push" for the skill arrived, under a Server span "POST /v1/skills/" that has no parent
    And the collector holds nothing from the CLI process

  # Last, because it stops the object store; it starts it again afterwards whatever the result.
  # The push a hook starts (sessions push --session) exits 0 whatever happened, so a harness session is never failed
  # over a backup, and prints nothing; the failure is on its root span and in a warning log record (cli#296).
  @object-store-stopped
  Scenario: A failure is findable from either end
    Given telemetry is on
    And I am signed in with the dev sign-in
    And a session transcript on this machine
    And the object store is stopped
    When I run "sessions push --session {transcript} --harness-home {harness}"
    Then the command exits 0 and prints nothing
    And its trace holds the root "protostar sessions push" with status Error, an "error.type" and "process.exit.code" "0"
    And the root has a Client span "POST" with status Error and "http.response.status_code" "500"
    And the registry's Server span "POST /v1/transcripts/{harness}/{key}/content" is the child of that Client span, with status Error
    And "TranscriptService.Append" is the child of that Server span, with status Error and an "error.type"
    And "S3.PutObject" is the child of "TranscriptService.Append", with status Error and an "error.type"
    And "S3.PutObject" has one "exception" event with a type and a stack trace and no message
    And a registry Error log record carries the trace's id and the Server span's id
    And a CLI Warn log record carries the trace's id and says "session not"

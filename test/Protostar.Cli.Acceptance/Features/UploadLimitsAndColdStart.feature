Feature: Requests sized to the registry's upload limits, and a registry that is waking up
  As a developer whose registry runs on AWS Lambda over a database that pauses when idle
  I want protostar to size what it sends by the limits the registry serves, and to wait for the registry to wake up
  So that a backup is neither refused at the front door nor given up on because the registry was asleep

  # cli#385, registry#254 (the limits /v1/meta serves) and registry ADR 0015 (the cold start). A limit the registry leaves
  # out is its old bound; the unit tests cover that, how a chunk is cut, and the retry itself (RegistryWakeUpTests).

  Scenario: Transcript chunks are cut to the limit the registry serves, measured as sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":20000}'
    And the registry takes session backups
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" of 100 KB of random lines in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the registry was asked for "POST /v1/transcripts/claude-code/7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d/content" more than 3 times
    And every "POST /v1/transcripts/claude-code/7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d/content" request had a body of at most 20000 bytes

  Scenario: A line too large for the registry on its own is refused, and not sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":500}'
    And the registry takes session backups
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" of 10 KB of random lines in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the output contains "is too large for this registry"
    And the registry was not asked for "POST /v1/transcripts/claude-code/7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d/content"

  Scenario: A configuration over the registry's limit is refused, with why, before it is sent
    Given a fake claude-code harness
    And a registry that takes the access token, where nothing is backed up yet
    And the registry serves the limits '{"configurationRequestBytes":100}'
    And the registry answers "GET /v1/snapshots " with '{"snapshots":[]}'
    And PROTOSTAR_TOKEN is "protostar_pat_laptop"
    When I run protostar with "configs push --registry {registry} --harness-home {harnessHome}"
    Then the exit code is not 0
    And the output contains "more than this registry takes in one request"
    And the registry was not asked for "POST /v1/snapshots "

  Scenario: A registry that answers its first request with 503 is asked again, and the command goes on
    Given a fake claude-code harness
    And I am signed in to a registry that reports version "0.1.0-alpha.0" and lists every 0.14.0 capability
    And the registry answers "GET /v1/transcripts?" with status 200 and '[]'
    And the registry is waking up, and answers its first request with status 503
    When I run protostar with "sessions list --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the registry was asked for "GET /v1/meta " 2 times

  Scenario: status waits longer for a registry that did not answer its quick probe, and finds the sign-in good
    Given a fake claude-code harness
    And a registry that takes the access token, where nothing is backed up yet
    And PROTOSTAR_TOKEN is "protostar_pat_laptop"
    And the registry is waking up, and answers its first request after 5 seconds
    When I run protostar with "status --registry {registry} --harness-home {harnessHome}"
    Then the output does not contain "did not answer"
    And the output contains "priya"

  Scenario: protostar mcp forwards to a registry that answered its first request with 503
    Given I am signed in to a registry that serves the MCP tools "search", with a token for its MCP endpoint
    And the registry is waking up, and answers its first request with status 503
    When an MCP client starts protostar with "mcp --registry {registry}"
    Then the server offers exactly the registry's tools "search"
    And the registry was asked for "GET /v1/meta " 2 times

  # A harness gives an MCP server 30 s to start by default (Claude Code's MCP_TIMEOUT, https://code.claude.com/docs/en/env-vars),
  # and a registry resuming its database can take longer. protostar mcp starts within 10 s whatever the registry does.
  Scenario: protostar mcp answers initialize at once while the registry wakes, and forwards once it has
    Given I am signed in to a registry that serves the MCP tools "search,create_memory", with a token for its MCP endpoint
    And the registry is waking up, and answers its first request after 25 seconds
    When an MCP client starts protostar with "mcp --registry {registry}"
    Then the server answered initialize within 15 seconds
    And the server offers exactly the tools "search,list_sessions,get_session,get_session_skills,get_session_agents,get_memory,get_agent" for now
    When the client calls "search" with project "web"
    Then the registry got "search" with project "web"
    And the server said its tool list changed, and lists the registry's tools "search,create_memory"
    And the server is still running, and wrote nothing but JSON-RPC to standard output

  # cli#412: a registry on AWS Lambda answers 429 past its reserved concurrency, and a sync sends its uploads in a burst. Each
  # throttled request that is safe to repeat is sent again, with backoff, so the sync completes. The unit tests cover the
  # backoff, Retry-After, the limit and which requests are safe to send again (RegistryRetryTests).
  Scenario: A sync whose requests the registry throttles sends them again, and completes
    Given a fake claude-code harness
    And a registry that takes the access token, where nothing is backed up yet
    And the registry takes a sync, holding nothing yet
    And a global skill named "notes" in the harness
    And a memory file "deploy.md" in the harness that no transcript accounts for
    And the registry throttles the first 1 "GET /v1/skills" requests
    And the registry throttles the first 1 "POST /v1/projects/resolve " requests
    And the registry throttles the first 2 "POST /v1/skills " requests
    And the registry throttles the first 2 "POST /v1/memory " requests
    And the registry throttles the first 1 "POST /v1/snapshots " requests
    And PROTOSTAR_TOKEN is "protostar_pat_laptop"
    When I run protostar with "sync --yes --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the output does not contain "429"
    And the registry was asked for "GET /v1/skills?includeProjects=true" 2 times
    And the registry was asked for "POST /v1/projects/resolve " 3 times
    And the registry was asked for "POST /v1/skills " 3 times
    And the registry was asked for "POST /v1/memory " 3 times
    And the registry was asked for "POST /v1/snapshots " 2 times

  Scenario: A session backup whose uploads the registry throttles sends them again, and completes
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry takes session backups
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" in the harness
    And the registry throttles the first 1 "PUT /v1/transcripts/" requests
    And the registry throttles the first 2 "POST /v1/transcripts/" requests
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the output does not contain "returned 429"
    And the registry was asked for "PUT /v1/transcripts/claude-code/7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d " 2 times
    And the registry was asked for "POST /v1/transcripts/claude-code/7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d/content" 3 times

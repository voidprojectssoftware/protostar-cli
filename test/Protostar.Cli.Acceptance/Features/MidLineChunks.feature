Feature: A line larger than one request is backed up
  As a developer whose sessions hold tool results of many megabytes on one line
  I want protostar to cut a transcript wherever the registry's request limit falls, in the middle of a line if need be
  So that every transcript backs up fully, however long its lines

  # registry#343 and registry ADR 0024. A registry that lists mid-line-chunks takes a chunk that ends in the middle of a line;
  # one that does not refuses it, as every older registry does, and protostar keeps cutting at newlines for it. The stub keeps
  # every byte appended, and refuses a chunk ending mid-line unless its /v1/meta lists the capability. The hosted registry
  # takes 4,000,000 bytes a request as sent. How a chunk is cut is in the unit tests (UploadLimitTests).

  Scenario: A 20 MB line goes in pieces to a registry that takes chunks ending mid-line, and arrives byte for byte
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions,mid-line-chunks"
    And the registry serves the limits '{"transcriptChunkBytes":4000000}'
    And the registry keeps session backups
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" with a line of 20000000 bytes of random base64 in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the registry holds the transcript byte for byte
    And more than 2 uploads ended in the middle of a line
    And every "POST /v1/transcripts/claude-code/7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d/content" request had a body of at most 4000000 bytes

  Scenario: A push stopped in the middle of a long line carries on from what the registry holds, and finishes
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions,mid-line-chunks"
    And the registry serves the limits '{"transcriptChunkBytes":4000000}'
    And the registry keeps session backups, but loses its answer to upload 3
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" with a line of 20000000 bytes of random base64 in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is not 0
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the registry holds the transcript byte for byte
    And the next push carried on from the registry's length in the middle of the line, sending nothing twice

  Scenario: A registry without the capability still gets whole lines, and a line too large for one request is refused
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":4000000}'
    And the registry keeps session backups
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" with a line of 6000000 bytes of random base64 in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is not 0
    And the output contains "A line at byte 46 is too large for this registry, which takes at most 3.8 MB in one request, compressed."
    And the registry holds the transcript only up to its long line
    And no upload ended in the middle of a line

  Scenario: A registry without the capability refuses a 20 MB line as longer than any chunk, as before
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":4000000}'
    And the registry keeps session backups
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" with a line of 20000000 bytes of random base64 in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is not 0
    And the output contains "A line at byte 46 is longer than 16 MiB."
    And the registry holds the transcript only up to its long line
    And no upload ended in the middle of a line

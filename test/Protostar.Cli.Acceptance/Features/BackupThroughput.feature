Feature: A backup fills the uplink without crowding the registry
  As a developer backing up a long history of sessions over a home connection
  I want protostar to send several transcripts at once, as many as make it faster
  So that a first backup takes as long as my uplink needs, not hours of waiting on one request at a time

  # cli#418 and ADR 0009. The stub shares one token bucket among every upload's body (the uplink), and answers each upload
  # a while after its body arrived (the round trip and the registry's work). The pacer itself is proven in UploadPacerTests.

  Scenario: A backup sends several transcripts at once, never more than --max-uploads
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":200000}'
    And the registry takes session backups over a 4 MB/s uplink, answering each upload 300 ms after it arrives
    And 6 session transcripts of 1500 KB each in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry} --max-uploads 3"
    Then the exit code is 0
    And the registry received more than 1 and at most 3 uploads at once

  Scenario: A pinned number of uploads is kept to
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":200000}'
    And the registry takes session backups over a 4 MB/s uplink, answering each upload 300 ms after it arrives
    And 4 session transcripts of 1000 KB each in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry} --uploads 1"
    Then the exit code is 0
    And the registry received more than 0 and at most 1 uploads at once

  Scenario: A registry that refuses past its ceiling is retried, and the backup finishes
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":200000}'
    And the registry takes session backups over a 50 MB/s uplink, answering each upload 500 ms after it arrives
    And the registry runs at most 1 uploads at once and answers 429 past that
    And 4 session transcripts of 1000 KB each in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the registry answered 429 to some uploads, and the backup still finished

  # The proof the owner asked for: run with PROTOSTAR_BENCHMARK=1, and PROTOSTAR_BIN set to another build to compare.
  @benchmark
  Scenario Outline: Benchmark: a backup over a slow uplink with a wait on each upload
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":4000000}'
    And the registry takes session backups over a <uplink> MB/s uplink, answering each upload <wait> ms after it arrives
    And 40 session transcripts of 10000 KB each in the harness
    When I run protostar with "<command> --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the uploads arrived at <percent>% or more of the uplink's <uplink> MB/s

    Examples:
      | uplink | wait | command                   | percent |
      | 5      | 300  | sessions push             | 90      |
      | 5      | 1000 | sessions push             | 90      |
      | 5      | 300  | sessions push --uploads 1 | 0       |
      | 5      | 1000 | sessions push --uploads 1 | 0       |
      | 5.01   | 0    | sessions push --uploads 1 | 0       |
      | 1000.1 | 300  | sessions push --uploads 1 | 0       |

  @benchmark
  Scenario: Benchmark: a registry that runs at most 3 uploads at once
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "sessions"
    And the registry serves the limits '{"transcriptChunkBytes":4000000}'
    And the registry takes session backups over a 50 MB/s uplink, answering each upload 1000 ms after it arrives
    And the registry runs at most 3 uploads at once and answers 429 past that
    And 40 session transcripts of 10000 KB each in the harness
    When I run protostar with "sessions push --harness-home {harnessHome} --registry {registry}"
    Then the registry answered 429 to some uploads, and the backup still finished

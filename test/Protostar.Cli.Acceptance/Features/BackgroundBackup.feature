Feature: Sessions back up in the background while I work
  As a developer
  I want the session hooks to hand the upload to a background process
  So that my harness is never kept waiting for a backup

  Scenario: The Stop hook returns while its background push is still waiting on the registry
    Given I am signed in to a registry that accepts connections but never answers
    And a session transcript on disk
    When the Stop hook fires for the transcript
    Then the hook exits 0 within 10 seconds
    And the hook says "backing up the session in the background"
    And a background push is connected to the registry after the hook has exited
    When the registry drops the connection
    Then the background push logs "the registry could not be reached"

  Scenario: A hook with no registry in its environment uses the registry saved at sign-in
    Given I am signed in to a registry that accepts connections but never answers
    And that registry is my saved default and not in the environment
    And a session transcript on disk
    When the Stop hook fires for the transcript
    Then the hook exits 0 within 10 seconds
    And the hook says "backing up the session in the background"
    And a background push is connected to the registry after the hook has exited
    When the registry drops the connection
    Then the background push logs "the registry could not be reached"

  Scenario: protostar status shows that the background backup failed and why
    Given I am signed in to a registry that accepts connections but never answers
    And a session transcript on disk
    When the Stop hook fires for the transcript
    Then the hook exits 0 within 10 seconds
    And the hook says "backing up the session in the background"
    And a background push is connected to the registry after the hook has exited
    When the registry drops the connection
    Then the background push logs "the registry could not be reached"
    And protostar status --offline exits 1 and says "Session backups are failing: the registry could not be reached"
    And protostar status --offline --json reports the problem "sessionsFailing"

  Scenario: SessionEnd backs up a changed setup in the background, and its failure goes to the log
    Given I am signed in to a registry that accepts connections but never answers
    And a Claude Code setup on disk
    When the SessionEnd hook fires
    Then the hook exits 0 within 10 seconds
    And the hook says "backing up this machine's changed setup in the background"
    And a background push is connected to the registry after the hook has exited
    When the registry drops the connection
    Then the background push logs "setup not backed up"
    And protostar status --offline --json reports the problem "configurationFailing"

  Scenario: SessionEnd sends nothing when the setup is as it was last backed up
    Given I am signed in to a registry that accepts connections but never answers
    And a Claude Code setup on disk
    And the setup was last backed up as it is
    When the SessionEnd hook fires
    Then the hook exits 0 within 10 seconds
    And the hook says "nothing to do"
    And no connection reaches the registry

  Scenario: A Stop hook and the push it starts are one trace
    Given an OTLP receiver
    And the telemetry variable TRACEPARENT is "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"
    And I am signed in to a registry that accepts connections but never answers
    And a session transcript on disk
    When the Stop hook fires for the transcript
    Then the hook exits 0 within 10 seconds
    And a background push is connected to the registry after the hook has exited
    When the registry drops the connection
    Then the receiver got "protostar sessions push" as children of the hook's span in trace "0af7651916cd43dd8448eb211c80319c" from span "b7ad6b7169203331"

  Scenario: Both pushes a SessionEnd starts join its trace
    Given an OTLP receiver
    And the telemetry variable TRACEPARENT is "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"
    And I am signed in to a registry that accepts connections but never answers
    And a Claude Code setup on disk
    And a session transcript on disk
    When the SessionEnd hook fires for the transcript
    Then the hook exits 0 within 10 seconds
    And a background push is connected to the registry after the hook has exited
    When the registry drops the connection
    Then the receiver got "protostar sessions push, protostar configs push" as children of the hook's span in trace "0af7651916cd43dd8448eb211c80319c" from span "b7ad6b7169203331"

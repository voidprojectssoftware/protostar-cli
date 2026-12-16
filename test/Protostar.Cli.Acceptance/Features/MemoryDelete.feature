Feature: Delete a memory file from the registry
  As a developer who keeps agent memory on several machines
  I want to delete a note for every machine, and erase every version of one that holds a secret
  So that no machine brings it back, and a secret does not stay in the registry

  Scenario: Not signed in, nothing is deleted
    When I run protostar with "memories delete notes.md --yes --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And the output contains "Not deleted"

  Scenario: The help says what is kept and how to erase it
    When I run protostar with "memories delete --help"
    Then the exit code is 0
    And the output contains "--all-versions"
    And the output contains "--yes"

Feature: Delete a memory file from the registry
  As a developer who keeps agent memory on several machines
  I want to delete a note for every machine, and erase every version of one that holds a secret
  So that no machine brings it back, and a secret does not stay in the registry

  Scenario: A registry that cannot delete memory is refused before anything is asked or deleted
    Given I am signed in to a registry whose capabilities are "memory,memory-content,memory-write"
    When I run protostar with "memories delete notes.md --all-versions --yes --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for deleting memory"
    And the registry was asked only for its capabilities

  Scenario: Not signed in, nothing is deleted
    When I run protostar with "memories delete notes.md --yes --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And the output contains "Not deleted"

  Scenario: The help says what is kept and how to erase it
    When I run protostar with "memories delete --help"
    Then the exit code is 0
    And the output contains "--all-versions"
    And the output contains "--yes"

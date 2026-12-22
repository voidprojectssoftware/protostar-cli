Feature: The first account on a new registry administers it from protostar, and no one else does
  As the person who set up a registry and connected to it first
  I want protostar to tell me I am its administrator, and to let me invite people and see who joined
  So that I run the registry from the CLI, while everyone after me is refused the right to

  cli#402, registry ADR 0020 and ADR 0021. The registry is the image the run uses, in Development with the dev sign-in, so the
  first account made on it is dev's, whichever scenario signs in first, and dev is its administrator. Each machine is a new
  home and config folder; a second account is the dev user "bob". A registry from before the administration API (the image
  pinned in registry-image.txt until it is bumped past registry#323) has nothing to show here, and the scenario is skipped.

  Scenario: The first account is told it administers the registry and administers it; the second is not, and is refused
    Given the registry has the administration API
    When I sign in with the dev sign-in
    Then the sign-in says "You are this registry's administrator."
    When I sign in as the administrator with the dev sign-in
    Then the sign-in exits 0
    When I run protostar with "registry invites create"
    Then it exits 0
    And its standard output is a link to "/join#"
    When I run protostar with "registry accounts list --json"
    Then it exits 0
    And the accounts listed include "dev" as an administrator
    And the administrator's sign-in is stored apart from the everyday one
    When another machine signs in as the dev user "bob"
    Then the sign-in exits 0
    And the sign-in does not say "administrator"
    When that machine signs in as the administrator
    Then the sign-in exits 1
    And the sign-in says "is not an administrator"
    When that machine runs protostar with "registry invites list --json"
    Then it exits 1
    And its standard output is the JSON error "admin_sign_in_needed"
    When that machine runs protostar with "registry"
    Then it exits 0
    And its standard output says "You are not an administrator of this registry."

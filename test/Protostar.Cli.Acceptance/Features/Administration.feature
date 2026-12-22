Feature: Administer the registry from protostar
  As the administrator of a registry, which I am when I made its first account
  I want to see who I am on it, make and revoke invites, list its accounts, make others administrators and make recovery links
  So that I run my registry from the CLI I already use, without logging in to its server

  # cli#402, registry ADR 0021. Who am I asks with the everyday sign-in. Everything else is sent with the administrator's sign-in, a
  # second browser sign-in with the scope registry:admin, kept beside the everyday one; neither is ever sent where the other belongs.
  # The browser sign-in itself, and a real registry, are in the end-to-end test (test/Protostar.Cli.EndToEnd, Administration.feature).

  Scenario: Who am I says I administer the registry and what to do next, asking with the everyday sign-in
    Given I am signed in to a registry that can be administered from protostar
    And the registry answers "GET /v1/account " with '{"id":"6f0c3a52-2a3b-4a8e-9a43-3a1e0f6a1c11","name":"ada","gitHubLogin":"ada","isAdministrator":true,"joinedAt":"2026-12-22T10:15:00+00:00"}'
    When I run protostar with "registry --registry {registry}"
    Then the exit code is 0
    And the output contains "You are this registry's administrator."
    And the output contains "protostar registry invites create"
    And every "GET /v1/account " request carried the everyday sign-in

  Scenario: An invite's link is alone on standard output, and the administrator's sign-in made it
    Given I am signed in to a registry that can be administered from protostar, with an administrator's sign-in kept
    And the registry answers "POST /v1/invites " with status 201 and '{"id":"11112222-3333-4444-5555-666677778888","forAdministrator":false,"expiresAt":"2026-12-29T10:00:00+00:00","link":"https://registry.example/join#the-code"}'
    When I run protostar with "registry invites create --registry {registry}"
    Then the exit code is 0
    And standard output contains "https://registry.example/join#the-code"
    And standard output does not contain "Made an invite"
    And standard error contains "This is the only time its link is shown"
    And standard error contains "secret"
    And every "POST /v1/invites " request carried the administrator's sign-in

  Scenario: Accounts are listed as JSON with the administrator's sign-in, and ordinary commands never send it
    Given I am signed in to a registry that can be administered from protostar, with an administrator's sign-in kept
    And the registry answers "GET /v1/accounts " with '{"accounts":[{"id":"6f0c3a52-2a3b-4a8e-9a43-3a1e0f6a1c11","name":"ada","gitHubLogin":"ada","isAdministrator":true,"joinedAt":"2026-12-22T10:15:00+00:00"}]}'
    And the registry answers "GET /v1/transcripts?" with status 200 and '[]'
    And a fake claude-code harness
    When I run protostar with "sessions list --harness-home {harnessHome} --registry {registry}"
    And I run protostar with "registry accounts list --json --registry {registry}"
    Then standard output is a JSON array whose records have names "ada"
    And every "GET /v1/accounts " request carried the administrator's sign-in
    And every "GET /v1/transcripts" request carried the everyday sign-in
    And the administrator's sign-in was sent only to the administration API

  Scenario: An account that is not an administrator is told so
    Given I am signed in to a registry that can be administered from protostar, with an administrator's sign-in kept
    And the registry answers "GET /v1/invites " with status 403 and '{"type":"https://protostar.dev/problems/not-an-administrator","title":"Not an administrator.","status":403}'
    When I run protostar with "registry invites list --json --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "not_an_administrator"
    And standard error is empty

  Scenario: The last administrator cannot be removed
    Given I am signed in to a registry that can be administered from protostar, with an administrator's sign-in kept
    And the registry answers "GET /v1/accounts " with '{"accounts":[{"id":"6f0c3a52-2a3b-4a8e-9a43-3a1e0f6a1c11","name":"ada","gitHubLogin":"ada","isAdministrator":true,"joinedAt":"2026-12-22T10:15:00+00:00"}]}'
    And the registry answers "DELETE /v1/accounts/6f0c3a52-2a3b-4a8e-9a43-3a1e0f6a1c11/administrator " with status 409 and '{"type":"https://protostar.dev/problems/last-administrator","title":"The last administrator.","status":409}'
    When I run protostar with "registry admins remove ada --registry {registry}"
    Then the exit code is 1
    And the output contains "last administrator"
    And the output contains "protostar registry admins add NAME"

  Scenario: With no administrator's sign-in kept and no one to sign in, nothing is sent and it says how to sign in
    Given I am signed in to a registry that can be administered from protostar
    When I run protostar with "registry invites create --json --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "admin_sign_in_needed"
    And the registry was asked only for its capabilities

  Scenario: A registry without the administration API is too old for it, and nothing else is asked
    Given I am signed in to a registry whose capabilities are "access-tokens"
    When I run protostar with "registry accounts --registry {registry}"
    Then the exit code is 1
    And the output contains "This registry is too old for administering it from protostar. Update the registry."
    And the registry was asked only for its capabilities

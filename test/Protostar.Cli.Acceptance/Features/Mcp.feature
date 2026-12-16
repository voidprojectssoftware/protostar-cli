Feature: Agents reach my history through an MCP server
  As a coding agent working for a developer
  I want protostar's history and memory as MCP tools
  So that I can find and read past sessions and memory without parsing CLI output

  `protostar mcp` speaks MCP over stdio, so standard output carries the protocol and nothing else. Against a registry
  that lists mcp-endpoint it forwards to the registry's /mcp with this machine's sign-in, and resolves project "." to
  this folder's project (registry ADR 0007). Against an older registry it serves its own read-only tools, and a call it
  cannot answer is a tool error with the --json error codes, never a crash.

  Scenario: An agent lists the read-only tools, and a call while signed out is a tool error
    When an MCP client starts protostar with "mcp --registry https://not-signed-in.invalid"
    Then the server offers exactly the tools "search,list_sessions,get_session,get_session_skills,get_session_agents,get_memory,get_agent", each read-only
    When the client calls "search" for "migration"
    Then the call is a tool error with code "not_signed_in"
    When the client calls "get_agent" for "reviewer"
    Then the call is a tool error with code "not_signed_in"
    When the client calls "delete_session" for "7d3c9a52"
    Then the call is refused as an unknown tool
    And the server is still running, and wrote nothing but JSON-RPC to standard output

  Scenario: Each tool call is its own trace, with its registry requests in it
    Given an OTLP receiver
    And I am signed in to a registry whose capabilities are "search,agent-search"
    When an MCP client starts protostar with "mcp --registry {registry}"
    And the client calls "search" for "migration"
    And the client calls "search" for "deploy"
    And the client ends the session
    Then the server exited 0, having written nothing but JSON-RPC to standard output
    And the receiver got 2 "tools/call search" spans, each the root of its own trace, with the registry requests of that call under it

  Scenario: Against a registry with an MCP endpoint, the registry's tools are served, with this machine's sign-in
    Given I am signed in to a registry that serves the MCP tools "search,create_memory,delete_memory", with a token for its MCP endpoint
    When an MCP client starts protostar with "mcp --registry {registry}"
    Then the server offers exactly the registry's tools "search,create_memory,delete_memory"
    When the client calls "delete_memory" with project "." and confirm "notes/deploy.md"
    Then the registry got "delete_memory" with project set to this folder's project id and confirm "notes/deploy.md"
    When the client calls "search" with project "web"
    Then the registry got "search" with project "web"
    And every request to the MCP endpoint carried the MCP token, never the API token
    And no request named a machine
    And the server is still running, and wrote nothing but JSON-RPC to standard output

  # protostar-cli#359, registry#206: a registry that lists mcp-machine takes the machine a request to /mcp names in
  # Protostar-Machine, and writes as it. The machine registers first, since one the registry does not know is refused.
  Scenario: Against a registry that lists mcp-machine, every request to its MCP endpoint names this machine
    Given I am signed in to a registry that serves the MCP tools "search,create_memory" and lists mcp-machine, with a token for its MCP endpoint
    When an MCP client starts protostar with "mcp --registry {registry}"
    Then the server offers exactly the registry's tools "search,create_memory"
    When the client calls "create_memory" with project "web"
    Then the registry got "create_memory" with project "web"
    And every request to the MCP endpoint named this machine, registered first
    And every request to the MCP endpoint carried the MCP token, never the API token
    And the server is still running, and wrote nothing but JSON-RPC to standard output

  Scenario: A browser sign-in from before the MCP token runs the local tools and says why
    Given I am signed in to a registry whose capabilities are "mcp-endpoint,search"
    When an MCP client starts protostar with "mcp --registry {registry}"
    Then the server offers exactly the tools "search,list_sessions,get_session,get_session_skills,get_session_agents,get_memory,get_agent", each read-only
    And the server's instructions say why it cannot use the registry's MCP endpoint
    And the registry was not asked for "POST /mcp"

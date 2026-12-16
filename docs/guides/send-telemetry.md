---
sidebar_position: 5
title: Send telemetry to your collector
---

# Send telemetry to your collector

protostar can send a trace of every command, hook and background backup to an OpenTelemetry collector, so you can see
where a slow or failing backup spent its time, down into the registry. What is sent, and what never is, is in
[Configuration](../reference/configuration.md#telemetry).

## Through your registry, with nothing to set up

Signed in to a registry that relays telemetry (registry v0.16.0 or later, run with a collector of its own), protostar
sends its traces and logs through the registry, using the sign-in you already have. Nothing to configure, and no
collector has to be reachable from your laptop or container:

```console
$ protostar telemetry
Telemetry  on
Endpoint   https://registry.example/v1/telemetry (from the relay of https://registry.example, the registry you are signed in to)
```

An endpoint of your own (below) wins over the relay. Without either, nothing is sent.

## Save an endpoint

Hooks run with your harness's environment, not your shell's, so an `OTEL_EXPORTER_OTLP_ENDPOINT` exported in your
shell does not reach them. Save the endpoint instead, once per machine:

```console
$ protostar telemetry endpoint http://localhost:4318
Saved: hooks and commands send telemetry to http://localhost:4318. (~/.protostar/config.json)
```

Use the collector's OTLP/HTTP address, usually port 4318. Only an absolute `http` or `https` URL is accepted; anything
else is refused and nothing is saved.

If the collector needs a key, add it as a header. Repeat `--header` for more than one:

```console
$ protostar telemetry endpoint https://otel.example.com --header x-api-key=...
```

The value is kept in `config.json`, which only you can read, and is never printed: `protostar telemetry` shows header
names only. On a shared machine, edit the file instead of typing the key, so it stays out of your shell's history.

## Check it

```console
$ protostar telemetry test
Accepted: the collector at http://localhost:4318 (http/protobuf, from telemetry.endpoint in ~/.protostar/config.json) took a test span in 63 ms.
```

It gives up after 5 seconds and exits `1` when the collector refused the span or did not answer. Look for a span named
`Telemetry.Test` from the service `protostar` in your trace viewer.

`protostar telemetry` explains where telemetry goes and why, and `protostar status` has a one-line summary. They say
when something else wins over what you saved:

- **`OTEL_EXPORTER_OTLP_ENDPOINT` in your shell** sends that shell's commands there instead. Hooks still use what you
  saved, unless your harness sets the variable too.
- **`OTEL_SDK_DISABLED=true`** turns telemetry off everywhere it is set.

## Stop sending

To send nothing from this machine, whatever is configured, the relay included:

```console
$ protostar telemetry off
Telemetry is off: no command or hook on this machine sends any, whatever endpoint or relay is configured. (~/.protostar/config.json)
```

`protostar telemetry on` undoes it. To stop sending to your own collector only (and go back to the registry's relay,
where there is one):

```console
$ protostar telemetry endpoint --clear
Removed the telemetry endpoint and its headers. (~/.protostar/config.json)
```

# Agent guidance

This file must be kept up to date. When a rule here stops matching reality, or a new rule emerges from
work in this repository, update this file as part of that change rather than leaving it to drift.

This repository is a **Macro Deck 3 out-of-process plugin** that controls OpenRGB lighting: profiles,
colours, effect modes, brightness, alerts and album art sync. The user-facing guide is
[README.md](README.md); this file is the rule set for changing the code.

## Orientation

```
src/ItaiMarom.OpenRgbPlugin/
  Program.cs                 builder chain - a few lines and RunAsync
  Composition.cs             DI wiring for the connection, lighting and ambient services
  manifest.json              identity, icon, per-platform entrypoints
  macrodeck-build.json       one publish target per declared entrypoint
  PluginIntegration.cs       lifecycle, actions, variables, events, issues, setup flow
  Protocol/                  the OpenRGB SDK wire format and the TCP client
  Connection/                per-server connections, reconnect loop, device cache
  Lighting/                  LED windows, snapshots, fades, the write path
  Ambient/                   album art sync against the host's music player API
  Actions/                   the ten actions and their dynamic pickers
  Icons/                     the PNG swatch renderer
  ConfigFlow/                the server setup flow
  Localization/Strings.resx  every user-facing string
  Assets/icon.svg            the icon the manifest declares
tests/ItaiMarom.OpenRgbPlugin.Tests/
  FakeOpenRgbServer.cs       an in-process SDK server the tests talk to over TCP
  ProtocolTests.cs           the parser against hand-written bytes
  ClientTests.cs             framing, writes, profiles, rescan
  LightingTests.cs           direct mode, blackout and restore, zones, brightness
  AmbientTests.cs            album art colour applied and followed
  PluginIntegrationTests.cs  the plugin through the test harness
```

## Store gate

A plugin is published through the Macro Deck Store, and the Creator Portal refuses a build that breaks
its policy. The policy changes over time, so never rely on a copy, on memory or on an earlier fetch in
the same session. **Fetch every document below again before you start a change and again before you call
it done.** If one cannot be fetched, say so and stop rather than assuming it still says what it said last
time.

| What | Where |
| --- | --- |
| Creator Guidelines (Markdown) | <https://api.macro-deck.app/api/v1/public/creator-guidelines> |
| Blocked packages (JSON) | <https://api.macro-deck.app/api/v1/public/dependency-policy/blocked-packages> |
| Minimum SDK version and allowed Macro Deck packages (JSON) | <https://api.macro-deck.app/api/v1/public/dependency-policy/sdk> |

A change is not done until all six hold:

1. The plugin follows the Creator Guidelines, in full.
2. No blocked package is in the dependency graph (`dotnet list package --include-transitive`).
3. The Macro Deck SDK is at least `minimumSdkVersion`.
4. Every package whose id starts with `MacroDeck.` is in `allowedMacroDeckPackages`.
5. The manifest names its author, licence and repository. `publisher.name` must match the Creator
   Portal owner, `license` is an SPDX identifier and `repository` is the GitHub repository the plugin
   is released from.
6. `macrodeck-plugin test` passes on every platform in `entrypoints`, with no Required failure.

Report which version of the guidelines was checked (the `X-Creator-Guidelines-Version` header) and
whether each point holds.

## Dependencies

- The plugin uses **no third-party NuGet package**. The Macro Deck packages are pinned to one version in
  `Directory.Packages.props` (`MacroDeckSdkVersion`), and the CLI in CI and the README must be the same
  version.
- OpenRGB.NET was considered and rejected: its public surface cannot set device brightness or trigger a
  rescan, so `Protocol/` implements the SDK wire format directly. Do not add the package back as a
  shortcut; extend the client instead.
- OpenRGB itself is an external program, never bundled. When it is missing or its SDK server is off, the
  plugin degrades to an integration issue.

## The OpenRGB protocol rules

- The client negotiates **protocol 4**. Later versions add zone modes, display names and controller ids
  the plugin does not read, and their device descriptions do not parse the same way. Changing the
  version means changing `OpenRgbProtocol.ReadDeviceDescription` with it.
- A colour travels as four bytes in **red, green, blue, unused** order. `RgbColor` owns that layout;
  never write a colour through a raw struct.
- Every mutating payload starts with its own `uint` size, including that field. `BuildUpdateLeds`,
  `BuildUpdateZoneLeds` and `BuildUpdateMode` rely on it; a wrong size makes the server drop the packet
  silently.
- Requests are serialised behind one gate. Pushes (device list updated, active profile changed) arrive on
  the same socket between replies, so the reader loops until it sees the packet id it asked for and
  queues everything else. Events are raised from `FlushPushes`, never from inside a request: a handler
  that called back into the client would deadlock on the gate.
- Raw LED writes only show in **Direct mode**. `LightingService.EnsureDirectAsync` switches the device
  first; a device without that mode is skipped rather than written to and ignored.
- The server never pushes LED colours back, so `OpenRgbConnection.ApplyLocalColors` is the only fresh copy
  after a write. Anything that reads colours (icons, blackout detection, fades) depends on it.

## Identity and contracts

- Identity is `manifest.json` only. The integration carries no id, name or version.
- Action ids are persisted in every button and variable ids in every binding. **Never rename a shipped
  id** (`load-profile`, `toggle-lights`, `set-color`, `set-mode`, `flash-alert`, `rescan-devices`,
  `save-profile`, `cycle-profiles`, `start-ambient`, `stop-ambient`).
- Variable names are what users type (`openrgb_connected`, `openrgb_device_count`,
  `openrgb_active_profile`, `openrgb_lights_on`, `openrgb_brightness`, `openrgb_speed`,
  `openrgb_ambient_color`). The local ids behind them are separate on purpose, so a name can be
  corrected without breaking a binding.
- The `device` parameter stores `alias:index`, not a bare index, because an index means nothing once a
  second server is configured.

## Lifecycle

`InitializeAsync` runs after the session is established, again after a non-resume reconnect and on every
config change. It must be idempotent: `OpenRgbConnectionManager.ConfigureAsync` keeps a connection whose
endpoint did not change, and the event subscriptions are made once.
`context.MusicPlayers` only exists on a context, so `AmbientSyncService.Attach` is called there and
nowhere else.

## Async and concurrency

- Forward the cancellation token into everything you await.
- No blocking calls (`.Result`, `.Wait()`, `Thread.Sleep`) anywhere in SDK contract types.
- Invocations dispatch concurrently: `OpenRgbConnectionManager` and `DeviceStateCache` are shared, so
  their state is guarded (`Lock`, `ConcurrentDictionary`) and events are raised outside the lock.
- A failed connection is a state, not a crash: log it once per episode and keep the reconnect loop
  running.

## Localization and logging

- Every user-facing string is a key in `Localization/Strings.resx`, reached through the generated
  `Strings` class. Log and exception messages stay English literals.
- The manifest `languages` array is generated by `build`/`pack`; never hand-edit it.
- Log through Serilog (`ILogger`) with short messages. Never log credentials or full payloads.

## Verifying a change

Run, in this order:

```bash
dotnet build -c Release -warnaserror
dotnet test -c Release
macrodeck-plugin test --project src/ItaiMarom.OpenRgbPlugin
```

Before packing a release:

```bash
macrodeck-plugin build --source src/ItaiMarom.OpenRgbPlugin --output ./artifacts
macrodeck-plugin inspect --artifact ./artifacts/com.itaimarom.openrgb-<version>.macroDeckPlugin
macrodeck-plugin validate --level publication --artifact ./artifacts/com.itaimarom.openrgb-<version>.macroDeckPlugin
```

The tests need no OpenRGB installation: `FakeOpenRgbServer` is a real TCP listener that speaks the same
wire format. Do not claim a real OpenRGB session was verified unless it was.

## Workflow

- Work on a branch, not directly on `main`: `feature/`, `fix/`, `refactor/`, `chore/`, `docs/` or `ci/`,
  with a short kebab-case description.
- Keep changes focused; no unrelated reformatting.
- Do not push, tag or create a GitHub release unless asked.
- Do not add AI attribution or co-author trailers.
- Update `README.md` when behaviour, setup or the feature list changes. Update this file when a rule stops
  being true.

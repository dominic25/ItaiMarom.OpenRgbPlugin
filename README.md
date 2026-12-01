<img width="1920" height="1080" alt="OpenRGB Plugin for Macro Deck 3" src="store/01-hero.png">

# OpenRGB Plugin for Macro Deck

Control your OpenRGB lighting from a Macro Deck deck: load profiles, paint colours, switch effect
modes, dim everything, flash an alert, and follow the colour of the track that is playing.

The plugin talks to OpenRGB over its own SDK server (TCP port 6742), so anything OpenRGB can drive -
motherboard headers, fans, GPU, keyboard, mouse, strips - is reachable from a button.

<a href="https://macro-deck.app/store/com.itaimarom.openrgb">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://assets.macro-deck.app/branding/Open%20in%20the%20Macro%20Deck%20Store%20Badge%20Dark.png">
    <img alt="Open in the Macro Deck Store" src="https://assets.macro-deck.app/branding/Open%20in%20the%20Macro%20Deck%20Store%20Badge%20Light.png" height="56">
  </picture>
</a>

## Screenshots

These are captures from Macro Deck 3 with the plugin installed, composed into Store slides. The deck
behind them drives two devices on the machine that built the plugin: a PNY RTX 4080 and an MSI Z790
board with 49 addressable LEDs.

| | |
| --- | --- |
| ![Colour, profile and mode tiles, with the effects row underneath](store/02-colours.png) | ![Effects tiles, and the effects-off profile that stops every page](store/03-effects.png) |
| ![A lights toggle, a brightness Slider widget and an alert tile](store/04-sliders.png) | ![The 5 by 3 page at a glance](store/01-hero.png) |


## Requirements

- Macro Deck 3 (3.0.0 or newer) with the desktop app.
- OpenRGB running on this machine or on the LAN, with **SDK Server** enabled: in OpenRGB open
  `SDK Server` and press `Start Server`, and leave `Server` running while Macro Deck runs.
- No separate OpenRGB plugin, bridge or helper process is needed.

If OpenRGB is not reachable, the integration page shows an issue card that says so; the deck keeps
working, and the connection is retried with backoff.

## Setup

1. Install the plugin from the Store (or from the `.macroDeckPlugin` file).
2. Open the integration's setup flow, and fill in one step per OpenRGB server:
   - **Name** - how the server is called in actions (`local` for this machine).
   - **Host** - `127.0.0.1` for this PC, or the LAN address of another machine.
   - **Port** - `6742` unless you changed it in OpenRGB.
   - **Connect automatically** - keep the connection open and reconnect when OpenRGB restarts.
3. The flow verifies the connection before it saves, so a wrong address fails on the spot instead of
   turning into a broken button later.

Add the same flow again for every additional OpenRGB instance; actions let you pick which server they
apply to.

## Actions

| Action | What it does |
| --- | --- |
| **Load OpenRGB profile** | Loads a saved `.orp` profile. The button can adopt it as a state provider and light up while that profile is the active one. |
| **Cycle OpenRGB profiles** | Loads the next profile of a chosen subset and wraps around; leave the list empty to cycle every profile on the server. |
| **Save OpenRGB profile** | Writes the current lighting state into a profile, existing or new. |
| **Toggle OpenRGB lights** | Blacks the target out and puts back what was there on the next press. The button shows the real state and a live colour swatch. |
| **Set OpenRGB color** | Paints one colour over all devices, one device, one zone or one segment, with an optional fade. |
| **Set OpenRGB mode** | Activates a hardware effect mode, with optional brightness, speed, direction and colour. |
| **Flash OpenRGB alert** | Pulses a colour a few times and restores the previous look; the deck stays usable while it runs. |
| **Rescan OpenRGB devices** | Asks OpenRGB to detect hardware that was plugged in after it started. |
| **Start album art sync** | Follows the dominant colour of the playing track's artwork, from whichever music player integration Macro Deck has configured. |
| **Stop album art sync** | Stops following the artwork and leaves the lights where they are. |
| **Stop OpenRGB effects** | Stops the OpenRGB Effects Plugin so the deck owns the LEDs. Give it an **Effects-off profile** and it switches to that profile, which stops every effect page - see below. |
| **Restart OpenRGB effects** | Loads back the profile that was showing before the effects were stopped. |
| **Save effects-off profile** | Saves the current lighting as *MacroDeck Effects Off* and clears every effect's `AutoStart`, so loading it later starts none of them. Run it again whenever you want to refresh that profile. |

Target parameters are shared: **Server**, **Scope** (all devices, one device, one zone, one segment) and
then the device, zone or segment picker, all filled from the live device list.

### Running effects win over colours

An effect in the OpenRGB Effects Plugin repaints its LEDs dozens of times a second, so a colour written by
the deck is overwritten before you see it. The plugin's SDK can only stop the *first* effect page of a
given effect type (`SetEffectState` matches by name and stops looking), and it has no "stop all" command
at all - the plugin's own toolbar button is the only global stop.

The way in is the profile system: the effects plugin stops all of its pages when a lighting profile
loads, then starts the ones the profile marks `AutoStart`. So a profile saved with every effect stopped
loads into a globally stopped state, with all pages, titles and device assignments intact.

**Save effects-off profile** builds exactly that profile for you: it saves the current state as
*MacroDeck Effects Off* and rewrites `AutoStart` to `false` on every effect in the file. After running it
once, give that profile to **Stop OpenRGB effects** (its *Effects-off profile* parameter) and that button
becomes a true global stop, with **Restart OpenRGB effects** putting your previous profile back.

When a colour still does not stick, the plugin says so: the button reports the device as
`Name (kept/total)` and an issue card names the devices an effect is repainting.


## Testing album art sync without a music player

The host owns the artwork: a plugin only ever reads the colour Macro Deck already extracted. Music players
can only come from an integration, so the way to test this on a machine with no desktop player is the
built-in **Web Now Playing** integration, whose source is a browser extension that talks to
`127.0.0.1:8698` over a WebSocket. `tools/fake-web-now-playing.py` is that extension, replaced by forty
lines of Python: it sends one player whose cover is a solid colour and rotates the colour every few
seconds, so the lights can be watched following it.

```powershell
python tools/fake-web-now-playing.py                # rotate a colour every 6 seconds
python tools/fake-web-now-playing.py --colour ff2d95 --seconds 5
```

Then press **Start album art sync**. The host publishes the extracted colour as
`music_player_webnowplaying_album_color`; a small off-by-one is expected, because the host averages the
cover rather than reading a pixel (`#ff9500` arrived as `#ff9501`).

## Variables

| Variable | Type | Writable | Meaning |
| --- | --- | --- | --- |
| `{{ vars.openrgb_connected }}` | Boolean | no | An OpenRGB server is connected. |
| `{{ vars.openrgb_device_count }}` | Number | no | Devices reported by the connected servers. |
| `{{ vars.openrgb_active_profile }}` | Text | no | The profile OpenRGB reports as loaded. |
| `{{ vars.openrgb_lights_on }}` | Boolean | yes | Whether any targeted LED is lit. Write `false` to black out, `true` to restore. |
| `{{ vars.openrgb_brightness }}` | Number 0-100 | yes | Hardware brightness of every device that scales it. Bind it to a slider. |
| `{{ vars.openrgb_speed }}` | Number 0-100 | yes | Effect speed of every device that has one. |
| `{{ vars.openrgb_ambient_color }}` | Text | no | The colour album art sync last applied, as `#rrggbb`. |

Writes are debounced, so dragging a slider does not flood the LED stream.

## Events

| Event | Payload | Fires when |
| --- | --- | --- |
| OpenRGB connected | `server` | A connection to a server was established. |
| OpenRGB disconnected | `server` | A server stopped answering. |
| OpenRGB devices changed | `devices` | OpenRGB reports a different device count. |
| OpenRGB profile loaded | `profile` | A profile became active through this plugin. |

## How it works

The plugin speaks the OpenRGB SDK protocol directly over TCP instead of taking a client library,
because the libraries available cannot set hardware brightness or request a rescan. It negotiates
protocol 4, keeps one connection per configured server, reconnects with exponential backoff, and caches
what it wrote so button icons and the blackout restore know the real colours.

Album art sync does not decode artwork itself: Macro Deck's music player integrations already report the
dominant colour of the current track, and the plugin follows that value.

## Limitations

- Brightness needs OpenRGB's SDK protocol 3 or newer; an older build shows an issue card. Effect speed
  and direction only work on modes that support them, and the sliders are applied to every device that
  does.
- Raw colours require a device to have a `Direct` mode. Devices without one can still load profiles and
  switch modes.
- The plugin does not launch OpenRGB for you; OpenRGB has to be running with its SDK server enabled.
- Segment targeting writes the whole device's LED frame with the segment replaced, which every device
  that supports direct mode handles, but it is one packet per change.
- A generated folder of devices and preset colours is **not** shipped. Macro Deck 3's plugin API has
  no folder-view provider (`IFolderViewProvider` is absent from `MacroDeck.Sdk` 3.0.5), so there is
  nothing to implement against; every device, zone and segment is instead offered by the action
  parameters themselves. Add it back when the SDK grows the interface.

## Building

The repository is a normal Macro Deck 3 plugin. The SDK, CLI and template facts live in the
[official documentation](https://docs.macro-deck.app).

```bash
dotnet build -c Release -warnaserror
dotnet test -c Release
macrodeck-plugin test --project src/ItaiMarom.OpenRgbPlugin
macrodeck-plugin build --source src/ItaiMarom.OpenRgbPlugin --output ./artifacts
```

The test suite needs no OpenRGB installation: `tests/ItaiMarom.OpenRgbPlugin.Tests/FakeOpenRgbServer.cs`
is a real TCP server that speaks the same protocol.

## License

Apache-2.0 - see [LICENSE](LICENSE). Macro Deck itself is licensed under Apache 2.0; OpenRGB is a
separate project by Adam Honse and contributors.

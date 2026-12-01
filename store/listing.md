# Store listing copy

Ready to paste into the Creator Portal.

## Name

OpenRGB Plugin

## Short description

Put your OpenRGB lighting on a Macro Deck deck: profiles, colours, hardware effects, brightness and
speed sliders, and lights that follow the music.

## Long description

OpenRGB Plugin adds OpenRGB to Macro Deck 3, so the lights on your PC are one tap away from the deck.

It speaks the OpenRGB SDK protocol itself over TCP, on the machine that runs Macro Deck, which means the
things OpenRGB's client libraries do not expose are here too: hardware brightness, effect speed, and a
device rescan for hardware you plugged in after OpenRGB started.

**Thirteen actions**

- Load, cycle and save lighting profiles. A profile button can light up while its profile is the active
  one.
- Set a colour over every device, one device, one zone or one segment, with an optional fade.
- Switch a hardware effect mode, with brightness, speed and direction.
- Toggle everything off and put back exactly what was there.
- Flash an alert colour a few times and restore the previous look, without blocking the deck.
- Rescan devices.
- Start and stop album art sync.
- Stop every effect page, restart them, and save the effects-off profile that makes the stop global.

**Variables for the rest of Macro Deck**

Seven variables, three of them writable: `openrgb_connected`, `openrgb_device_count`,
`openrgb_active_profile`, `openrgb_lights_on`, and the `openrgb_brightness` and `openrgb_speed` values
that Slider widgets can bind to. Writes are debounced, so dragging a slider does not flood the LED
stream. Four events report connections, disconnections, device changes and profile loads.

**Buttons that tell the truth**

A colour button carries a live swatch of what the LEDs are actually showing, and a lights button knows
whether anything is lit even if OpenRGB was changed somewhere else. Every write is read back: if a device
keeps fewer LEDs than asked for, the button reports it as *Name (kept/total)* instead of claiming success.

**Running effects, handled**

An effect in the OpenRGB Effects Plugin repaints its LEDs many times a second, so a colour written under
one is overwritten before anyone sees it. The effects plugin's SDK can only stop the first page per effect
type and has no stop-all command, so this plugin does what a human would: it stops what it can, then
switches to a profile saved with no effect running - the effects plugin stops every page when a lighting
profile loads. **Save effects-off profile** builds that profile for you.

**Ambient light from your music**

Album art sync follows the dominant colour of the track playing on the machine. Macro Deck's music player
integrations already report that colour, so nothing is decoded twice, and the ambient colour is published
as a variable that other widgets can read.

**Requirements**

- Macro Deck 3.0 or newer.
- OpenRGB running, with its SDK server started (`SDK Server` -> `Start Server`, port 6742 by default).
  OpenRGB can be on the same machine or on the LAN.
- Brightness needs OpenRGB's SDK protocol 3 or newer; an older build gets an issue card instead of a
  slider that does nothing.

**Network and privacy**

The plugin connects only to the OpenRGB servers you configure, on port 6742. It sends lighting commands
and receives device and effect lists; nothing else leaves the machine, and no account, cloud service or
telemetry is involved. The optional effects-off profile is a normal OpenRGB profile file.

## Screenshots

`01-hero.png`, `02-colours.png`, `03-effects.png`, `04-sliders.png` in this folder, in that order. Each one
is 1920x1080 and under the 1 MB upload limit.

## Tags

openrgb, rgb, lighting, led, lights, pc lighting, profiles, effects, brightness, ambient, music, motherboard,
fans, argb, keyboard, mouse

## Links

- Repository: https://github.com/dominic25/ItaiMarom.OpenRgbPlugin
- Support: https://github.com/dominic25/ItaiMarom.OpenRgbPlugin/issues
- Store: https://macro-deck.app/store/com.itaimarom.openrgb

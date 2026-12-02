using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Lighting;

/// <summary>What an operation did, so an action can report it truthfully.</summary>
public sealed record LightingOutcome(bool Succeeded, string? Error, string? Detail = null)
{
	public static LightingOutcome Ok(string? detail = null) => new(true, null, detail);

	public static LightingOutcome Failed(string error) => new(false, error);
}

/// <summary>
/// Every change the plugin makes to LEDs goes through here: resolving what an action targets, switching
/// the device to direct mode before painting, fading, and restoring what was there before.
/// </summary>
public sealed class LightingService(
	OpenRgbConnectionManager connections,
	DeviceStateCache snapshots,
	TransitionEngine transitions,
	EffectsService effects,
	ILogger logger)
{
	public const string DirectModeName = "Direct";

	private readonly ILogger _logger = logger.ForContext<LightingService>();

	/// <summary>
	/// The level the brightness variable holds. OpenRGB's SDK has no brightness packet: a mode can declare a
	/// brightness range, and only then is there a hardware value to set. Every other device - including the
	/// Direct mode this plugin paints through - is dimmed here, by scaling the colours the service writes.
	/// </summary>
	private int _brightness = 100;

	/// <summary>The colour the user last asked for, so a brightness change can repaint it at once.</summary>
	private RgbColor? _lastColor;

	/// <summary>Exposed so actions can resolve their own device parameters without another dependency.</summary>
	public OpenRgbConnectionManager Connections => connections;

	/// <summary>
	/// Devices whose LEDs did not keep the last colour written. An effect still running inside OpenRGB is
	/// the only thing that can do that, and the issue card explains it rather than failing silently.
	/// </summary>
	public IReadOnlyList<string> OverriddenDevices { get; private set; } = [];

	/// <summary>True when at least one LED the plugin can see is lit, which drives the lights variable.</summary>
	public bool AnyLightOn => connections.Connections
		.Where(connection => connection.IsConnected)
		.SelectMany(connection => connection.Devices)
		.Any(device => device.HasLitLed);

	public async Task<LightingOutcome> SetColorAsync(
		string? serverAlias,
		TargetScope scope,
		int deviceIndex,
		int zoneIndex,
		int segmentIndex,
		RgbColor color,
		TimeSpan fade,
		CancellationToken cancellationToken)
	{
		var windows = Resolve(serverAlias, scope, deviceIndex, zoneIndex, segmentIndex);

		if (windows.Count == 0)
		{
			return LightingOutcome.Failed("No matching OpenRGB device.");
		}

		// An effect running in OpenRGB repaints every LED it owns, so the write has to own them first.
		await effects.SuspendAsync(serverAlias, cancellationToken).ConfigureAwait(false);

		foreach (var window in windows)
		{
			await EnsureDirectAsync(window, cancellationToken).ConfigureAwait(false);
			await transitions.FadeAsync(window, window.CurrentColors(), color, fade, WriteAsync, cancellationToken)
				.ConfigureAwait(false);
		}

		_lastColor = color;
		OverriddenDevices = await VerifyAsync(windows, color, cancellationToken).ConfigureAwait(false);

		return OverriddenDevices.Count == 0
			? LightingOutcome.Ok(color.ToHex())
			: LightingOutcome.Ok($"{color.ToHex()} (overridden on {string.Join(", ", OverriddenDevices)})");
	}

	/// <summary>
	/// Turns the target off, or restores what it showed before the first blackout. Returns whether the
	/// lights are on afterwards, which is what the button state reports.
	/// </summary>
	public async Task<bool> ToggleLightsAsync(
		string? serverAlias,
		TargetScope scope,
		int deviceIndex,
		int zoneIndex,
		int segmentIndex,
		TimeSpan fade,
		CancellationToken cancellationToken)
	{
		var windows = Resolve(serverAlias, scope, deviceIndex, zoneIndex, segmentIndex);

		if (windows.Count == 0)
		{
			return false;
		}

		var lit = windows.SelectMany(window => window.CurrentColors()).Any(color => !color.IsBlack);

		if (lit)
		{
			await effects.SuspendAsync(serverAlias, cancellationToken).ConfigureAwait(false);
		}

		foreach (var window in windows)
		{
			var key = window.Key;

			if (lit)
			{
				snapshots.Remember(key, DeviceSnapshot.Take(window.Device));
				await EnsureDirectAsync(window, cancellationToken).ConfigureAwait(false);
				await transitions.FadeAsync(window, window.CurrentColors(), RgbColor.Black, fade, WriteAsync, cancellationToken)
					.ConfigureAwait(false);
			}
			else
			{
				if (snapshots.TryTake(key, out var snapshot))
				{
					await RestoreAsync(window, snapshot, cancellationToken).ConfigureAwait(false);

					// What was showing before the blackout may have been an effect; put it back too.
					await effects.ResumeAsync(serverAlias, cancellationToken).ConfigureAwait(false);
				}
				else
				{
					// Nothing to restore: turning "off" lights back on means a plain white, the one choice
					// that is visible on every device.
					await EnsureDirectAsync(window, cancellationToken).ConfigureAwait(false);
					await transitions.FadeAsync(window, window.CurrentColors(), new RgbColor(255, 255, 255), fade, WriteAsync, cancellationToken)
						.ConfigureAwait(false);
				}
			}
		}

		return !lit;
	}

	/// <summary>Pulses a colour over the target and puts the previous colours back afterwards.</summary>
	public async Task<LightingOutcome> FlashAsync(
		string? serverAlias,
		TargetScope scope,
		int deviceIndex,
		int zoneIndex,
		int segmentIndex,
		RgbColor color,
		TimeSpan duration,
		int pulseCount,
		CancellationToken cancellationToken)
	{
		var windows = Resolve(serverAlias, scope, deviceIndex, zoneIndex, segmentIndex);

		if (windows.Count == 0)
		{
			return LightingOutcome.Failed("No matching OpenRGB device.");
		}

		await effects.SuspendAsync(serverAlias, cancellationToken).ConfigureAwait(false);

		foreach (var window in windows.Where(window => window.Device.DirectMode is not null))
		{
			await EnsureDirectAsync(window, cancellationToken).ConfigureAwait(false);
			await transitions.PulseAsync(window, window.CurrentColors(), color, duration, pulseCount, WriteAsync, cancellationToken)
				.ConfigureAwait(false);
		}

		return LightingOutcome.Ok(color.ToHex());
	}

	public async Task<LightingOutcome> SetModeAsync(
		string? serverAlias,
		int deviceIndex,
		int modeIndex,
		int? brightnessPercent,
		int? speedPercent,
		int? direction,
		RgbColor? color,
		CancellationToken cancellationToken)
	{
		var connection = connections.Resolve(serverAlias);
		var device = connection?.FindDevice(deviceIndex);

		if (connection is null || device is null)
		{
			return LightingOutcome.Failed("The OpenRGB device is not available.");
		}

		if (modeIndex < 0 || modeIndex >= device.Modes.Count)
		{
			return LightingOutcome.Failed("The OpenRGB device does not have that mode.");
		}

		var mode = device.Modes[modeIndex];
		uint? brightness = brightnessPercent is { } level && mode.SupportsBrightness
			? Scale(level, mode.BrightnessMin, mode.BrightnessMax)
			: null;

		if (speedPercent is { } speed && mode.SupportsSpeed)
		{
			mode = mode with { Speed = Scale(speed, mode.SpeedMin, mode.SpeedMax) };
		}

		if (direction is { } value && mode.SupportsDirection)
		{
			mode = mode with { Direction = value };
		}

		if (color is { } chosen && mode.Colors.Count > 0)
		{
			mode = mode with { Colors = [.. mode.Colors.Select(_ => chosen)] };
		}

		try
		{
			await effects.SuspendAsync(serverAlias, cancellationToken).ConfigureAwait(false);

			await connection.Client.UpdateModeAsync(deviceIndex, modeIndex, mode, brightness, cancellationToken)
				.ConfigureAwait(false);
			connection.ApplyLocalMode(deviceIndex, modeIndex);
			return LightingOutcome.Ok(mode.Name);
		}
		catch (OpenRgbConnectionException exception)
		{
			return LightingOutcome.Failed(exception.Message);
		}
	}

	/// <summary>
	/// Applies a 0-100 brightness to every connected device. A mode that declares a brightness range takes
	/// the hardware value; anything else is dimmed by scaling the colours the service writes, because the
	/// SDK has no brightness packet and Direct mode ignores one.
	/// </summary>
	public async Task<LightingOutcome> SetBrightnessAsync(int percent, CancellationToken cancellationToken)
	{
		var previous = _brightness;
		_brightness = Math.Clamp(percent, 0, 100);

		var applied = 0;
		var native = 0;
		var scaled = false;

		foreach (var connection in connections.Connections.Where(connection => connection.IsConnected))
		{
			foreach (var device in connection.Devices)
			{
				if (device.ActiveMode is { SupportsBrightness: true } mode)
				{
					try
					{
						await connection.Client.UpdateModeAsync(
							device.Index,
							device.ActiveModeIndex,
							mode,
							Scale(_brightness, mode.BrightnessMin, mode.BrightnessMax),
							cancellationToken).ConfigureAwait(false);

						applied++;
						native++;
					}
					catch (OpenRgbConnectionException exception)
					{
						_logger.Debug("Brightness on {Device} failed: {Reason}", device.DisplayName, exception.Message);
					}
				}
				else if (device.DirectMode is not null)
				{
					// Nothing to send yet: the level applies to the colours written from now on.
					scaled = true;
				}
			}
		}

		// Repaint what is showing so the change is visible now rather than on the next colour press. With no
		// colour of our own to replay, the LEDs' current colours are scaled - unless an effect owns them, in
		// which case a write would only fight the animation.
		foreach (var window in Resolve(null, TargetScope.All, -1, -1, -1))
		{
			if (window.Device.ActiveMode is { SupportsBrightness: true } || window.Device.DirectMode is null)
			{
				continue;
			}

			// A colour of our own is absolute; without one the LEDs already carry the previous level, so it is
			// undone before WriteAsync applies the new one - otherwise every step of a drag would compound.
			IReadOnlyList<RgbColor> colours = _lastColor is { } last
				? [.. window.CurrentColors().Select(_ => last)]
				: await CurrentColoursIfIdleAsync(window, previous, cancellationToken).ConfigureAwait(false);

			if (colours.Count == 0)
			{
				continue;
			}

			try
			{
				await EnsureDirectAsync(window, cancellationToken).ConfigureAwait(false);
				await WriteAsync(window, colours, cancellationToken).ConfigureAwait(false);
				applied++;
			}
			catch (OpenRgbConnectionException exception)
			{
				_logger.Debug("Dimming {Device} failed: {Reason}", window.Device.DisplayName, exception.Message);
			}
		}

		if (applied == 0 && !scaled)
		{
			return LightingOutcome.Failed("No connected device can be dimmed.");
		}

		return LightingOutcome.Ok(native > 0 ? $"hardware {_brightness}" : $"scaled {_brightness}");
	}

	/// <summary>Applies a 0-100 speed to every device whose active mode has a speed range.</summary>
	public async Task<LightingOutcome> SetSpeedAsync(int percent, CancellationToken cancellationToken)
	{
		var applied = 0;

		foreach (var connection in connections.Connections.Where(connection => connection.IsConnected))
		{
			foreach (var device in connection.Devices)
			{
				if (device.ActiveMode is not { SupportsSpeed: true } mode)
				{
					continue;
				}

				try
				{
					await connection.Client.UpdateModeAsync(
						device.Index,
						device.ActiveModeIndex,
						mode with { Speed = Scale(percent, mode.SpeedMin, mode.SpeedMax) },
						null,
						cancellationToken).ConfigureAwait(false);

					applied++;
				}
				catch (OpenRgbConnectionException exception)
				{
					_logger.Debug("Speed on {Device} failed: {Reason}", device.DisplayName, exception.Message);
				}
			}
		}

		return applied == 0
			? LightingOutcome.Failed("No connected device has a speed range.")
			: LightingOutcome.Ok($"{applied}");
	}

	/// <summary>
	/// Turns the lights on or off across every connected device, and does nothing when they already are in
	/// that state: a variable write has to be idempotent, unlike a button press.
	/// </summary>
	public async Task<LightingOutcome> SetLightsAsync(bool on, TimeSpan fade, CancellationToken cancellationToken)
	{
		var lit = AnyLightOn;

		if (lit == on)
		{
			return LightingOutcome.Ok(on ? "already-on" : "already-off");
		}

		await ToggleLightsAsync(null, TargetScope.All, -1, -1, -1, fade, cancellationToken).ConfigureAwait(false);
		return LightingOutcome.Ok(on ? "on" : "off");
	}

	/// <summary>The brightness the first scalable device reports, as the percentage the variable shows.</summary>
	public int? CurrentBrightness()
	{
		return _brightness;
	}

	public int? CurrentSpeed()
	{
		var mode = connections.Connections
			.Where(connection => connection.IsConnected)
			.SelectMany(connection => connection.Devices)
			.Select(device => device.ActiveMode)
			.FirstOrDefault(mode => mode is { SupportsSpeed: true });

		return mode is null ? null : Normalize(mode.Speed, mode.SpeedMin, mode.SpeedMax);
	}

	/// <summary>Resolves an action's parameters into the LED windows it touches.</summary>
	public IReadOnlyList<LedWindow> Resolve(
		string? serverAlias,
		TargetScope scope,
		int deviceIndex,
		int zoneIndex,
		int segmentIndex)
	{
		var connection = connections.Resolve(serverAlias);

		if (connection is null || !connection.IsConnected)
		{
			return [];
		}

		var devices = scope == TargetScope.All
			? connection.Devices
			: connection.FindDevice(deviceIndex) is { } single
				? [single]
				: [];

		var windows = new List<LedWindow>();

		foreach (var device in devices)
		{
			switch (scope)
			{
				case TargetScope.Zone when zoneIndex >= 0 && zoneIndex < device.Zones.Count:
                    var zone = device.Zones[zoneIndex];
					windows.Add(new LedWindow(connection, device, zone.FirstLed, zone.LedCount, zoneIndex, null));
					break;

				case TargetScope.Segment when zoneIndex >= 0 && zoneIndex < device.Zones.Count:
					var host = device.Zones[zoneIndex];

					if (segmentIndex >= 0 && segmentIndex < host.Segments.Count)
					{
						var segment = host.Segments[segmentIndex];
						windows.Add(new LedWindow(
							connection,
							device,
							host.FirstLed + segment.Start,
							segment.LedCount,
							zoneIndex,
							segmentIndex));
					}

					break;

				default:
					windows.Add(new LedWindow(connection, device, 0, device.Colors.Count, null, null));
					break;
			}
		}

		return windows;
	}

	/// <summary>
	/// Direct mode is the only one that shows raw LED colours; every other mode drives the hardware itself
	/// and silently ignores colour packets. Returns the window unchanged when it cannot be switched.
	/// </summary>
	private static async Task EnsureDirectAsync(LedWindow window, CancellationToken cancellationToken)
	{
		var device = window.Device;
		var direct = device.DirectMode;

		if (direct is null || device.ActiveModeIndex == direct.Index)
		{
			return;
		}

		var colors = device.Colors.Count == device.Leds.Count
			? device.Colors
			: Enumerable.Repeat(RgbColor.Black, device.Leds.Count).ToArray();

		await window.Connection.Client
			.UpdateModeAsync(device.Index, direct.Index, direct with { Colors = [.. colors] }, null, cancellationToken)
			.ConfigureAwait(false);

		window.Connection.ApplyLocalMode(device.Index, direct.Index);
	}

	private async Task RestoreAsync(LedWindow window, DeviceSnapshot snapshot, CancellationToken cancellationToken)
	{
		await window.Connection.Client
			.UpdateModeAsync(window.Device.Index, snapshot.ModeIndex, snapshot.Mode, null, cancellationToken)
			.ConfigureAwait(false);

		window.Connection.ApplyLocalMode(window.Device.Index, snapshot.ModeIndex);

		if (snapshot.Colors.Count == window.Device.Colors.Count)
		{
			await WriteAsync(window with { LedCount = snapshot.Colors.Count, FirstLed = 0, ZoneIndex = null, SegmentIndex = null }, snapshot.Colors, cancellationToken)
				.ConfigureAwait(false);
		}
	}

	/// <summary>Writes a window's colours: whole device and zone go straight out, a segment is spliced in.</summary>
	private async Task WriteAsync(LedWindow window, IReadOnlyList<RgbColor> colors, CancellationToken cancellationToken)
	{
		if (colors.Count == 0)
		{
			return;
		}

		if (_brightness < 100)
		{
			colors = [.. colors.Select(Dim)];
		}

		var client = window.Connection.Client;
		var device = window.Device;

		if (window.IsWholeDevice)
		{
			await client.UpdateLedsAsync(device.Index, [.. colors], cancellationToken).ConfigureAwait(false);
			window.Connection.ApplyLocalColors(device.Index, colors);
			return;
		}

		if (window.SegmentIndex is null && window.ZoneIndex is { } zoneIndex)
		{
			await client.UpdateZoneLedsAsync(device.Index, zoneIndex, [.. colors], cancellationToken).ConfigureAwait(false);

			var merged = device.Colors.ToArray();
			for (var index = 0; index < colors.Count && window.FirstLed + index < merged.Length; index++)
			{
				merged[window.FirstLed + index] = colors[index];
			}

			window.Connection.ApplyLocalColors(device.Index, merged);
			return;
		}

		var spliced = device.Colors.ToArray();
		for (var index = 0; index < colors.Count && window.FirstLed + index < spliced.Length; index++)
		{
			spliced[window.FirstLed + index] = colors[index];
		}

		await client.UpdateLedsAsync(device.Index, spliced, cancellationToken).ConfigureAwait(false);
		window.Connection.ApplyLocalColors(device.Index, spliced);
	}

	/// <summary>
	/// Reads the devices back and reports the ones that do not show the colour. A repainting effect is the
	/// only cause, and it is worth one round trip per press to be able to say so instead of pretending.
	/// </summary>
	private async Task<IReadOnlyList<string>> VerifyAsync(
		IReadOnlyList<LedWindow> windows,
		RgbColor expected,
		CancellationToken cancellationToken)
	{
		var overridden = new List<string>();
		var wanted = Dim(expected);

		foreach (var group in windows.GroupBy(window => window.Connection))
		{
			IReadOnlyList<OpenRgbDevice> fresh = [];

			// The SDK write is fire-and-forget, so the read-back needs a moment: on a slow host the device
			// still shows the previous frame for a few milliseconds, and calling that an override is a lie.
			for (var attempt = 0; attempt < 5; attempt++)
			{
				try
				{
					fresh = await group.Key.Client.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
				}
				catch (OpenRgbConnectionException)
				{
					fresh = [];
					break;
				}

				if (fresh.Count > 0 && group.All(window => ShowsExpected(fresh, window, wanted)))
				{
					break;
				}

				if (attempt < 4)
				{
					await Task.Delay(80, cancellationToken).ConfigureAwait(false);
				}
			}

			foreach (var window in group)
			{
				var device = fresh.FirstOrDefault(candidate => candidate.Index == window.Device.Index);

				if (device is null)
				{
					continue;
				}

				var start = Math.Clamp(window.FirstLed, 0, device.Colors.Count);
				var length = Math.Clamp(window.LedCount, 0, device.Colors.Count - start);
				var kept = device.Colors.Skip(start).Take(length).Count(color => color == wanted);

				// Every LED has to show the colour: a fade has finished by the time this runs, so anything
				// else means something repainted the device after the write.
				if (length > 0 && kept != length)
				{
					overridden.Add($"{device.DisplayName} ({kept}/{length})");
				}
			}
		}

		return overridden;
	}

	private static bool ShowsExpected(IReadOnlyList<OpenRgbDevice> devices, LedWindow window, RgbColor expected)
	{
		var device = devices.FirstOrDefault(candidate => candidate.Index == window.Device.Index);

		if (device is null)
		{
			return false;
		}

		var start = Math.Clamp(window.FirstLed, 0, device.Colors.Count);
		var length = Math.Clamp(window.LedCount, 0, device.Colors.Count - start);

		return length == 0 || device.Colors.Skip(start).Take(length).All(color => color == expected);
	}

	/// <summary>
	/// The LEDs' current colours, but only while no effect is painting: dimming a running effect is the one
	/// write that cannot stick, and the slider should not look broken because of it.
	/// </summary>
	private async Task<IReadOnlyList<RgbColor>> CurrentColoursIfIdleAsync(
		LedWindow window,
		int previousLevel,
		CancellationToken cancellationToken)
	{
		try
		{
			var running = await effects
				.GetEffectsAsync(window.Connection.Endpoint.Alias, cancellationToken)
				.ConfigureAwait(false);

			if (running.Any(effect => effect.Enabled) || previousLevel <= 0)
			{
				return [];
			}

			// Undo the level the LEDs were last written at, so the new one is applied to real colours.
			return [.. window.CurrentColors().Select(color => Lift(color, previousLevel))];
		}
		catch (OpenRgbConnectionException)
		{
			return [];
		}
	}

	/// <summary>The inverse of <see cref="Dim"/>: recovers the colour a dimmed LED started from.</summary>
	private static RgbColor Lift(RgbColor color, int level)
	{
		static byte Channel(byte value, int percent) => (byte)Math.Clamp(value * 100L / Math.Max(percent, 1), 0, 255);

		return new RgbColor(Channel(color.R, level), Channel(color.G, level), Channel(color.B, level));
	}

	/// <summary>Scales a colour to the current brightness, which is how devices without a hardware range dim.</summary>
	private RgbColor Dim(RgbColor color)
	{
		if (_brightness >= 100)
		{
			return color;
		}

		if (_brightness <= 0)
		{
			return RgbColor.Black;
		}

		static byte Channel(byte value, int level) => (byte)Math.Clamp(value * level / 100, 0, 255);

		return new RgbColor(Channel(color.R, _brightness), Channel(color.G, _brightness), Channel(color.B, _brightness));
	}

	private static uint Scale(int percent, uint min, uint max)
	{
		var clamped = Math.Clamp(percent, 0, 100);
		return (uint)Math.Round(min + ((max - min) * clamped / 100d));
	}

	private static int Normalize(uint value, uint min, uint max)
	{
		return max <= min ? 0 : (int)Math.Round((value - min) * 100d / (max - min));
	}
}

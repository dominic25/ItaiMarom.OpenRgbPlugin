using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Protocol;
using NUnit.Framework;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// The lighting rules that matter to a user: a colour needs direct mode, blackout is reversible, and a
/// zone write only touches its zone.
/// </summary>
[TestFixture]
public sealed class LightingTests
{
	[Test]
	public async Task Setting_a_color_switches_to_direct_mode_and_writes_every_led()
	{
		await using var fixture = await LightingFixture.StartAsync();
		fixture.Server.Devices[0].ActiveModeIndex = 1;
		await fixture.ReloadAsync();

		var outcome = await fixture.Lighting.SetColorAsync(
			"local",
			TargetScope.All,
			-1,
			-1,
			-1,
			new RgbColor(255, 0, 0),
			TimeSpan.Zero,
			CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(fixture.Server.ModeWrites, Is.Not.Empty);
		Assert.That(fixture.Server.ModeWrites[0].ModeIndex, Is.EqualTo(0));
		Assert.That(fixture.Server.LedWrites, Is.Not.Empty);
		Assert.That(fixture.Server.LedWrites[^1], Is.All.EqualTo(new RgbColor(255, 0, 0)));
		Assert.That(fixture.Connections.Devices[0].Device.Colors, Is.All.EqualTo(new RgbColor(255, 0, 0)));
	}

	[Test]
	public async Task Blackout_then_restore_puts_the_previous_colors_back()
	{
		await using var fixture = await LightingFixture.StartAsync();
		fixture.Server.Devices[0].Colors[0] = new RgbColor(0, 128, 255);
		fixture.Server.Devices[0].Colors[1] = new RgbColor(255, 128, 0);
		await fixture.ReloadAsync();

		var lightsOn = await fixture.Lighting.ToggleLightsAsync(
			"local", TargetScope.All, -1, -1, -1, TimeSpan.Zero, CancellationToken.None);

		Assert.That(lightsOn, Is.False, "the first press turns the lights off");
		Assert.That(
			await Wait.UntilAsync(() => fixture.Server.LedWrites.Count > 0, TimeSpan.FromSeconds(2)),
			Is.True);
		Assert.That(fixture.Server.LedWrites[^1], Is.All.EqualTo(RgbColor.Black));

		var restored = await fixture.Lighting.ToggleLightsAsync(
			"local", TargetScope.All, -1, -1, -1, TimeSpan.Zero, CancellationToken.None);

		Assert.That(restored, Is.True);
		Assert.That(
			await Wait.UntilAsync(
				() => fixture.Server.LedWrites.Count > 1 && fixture.Server.LedWrites[^1][0] != RgbColor.Black,
				TimeSpan.FromSeconds(2)),
			Is.True);
		Assert.That(fixture.Server.LedWrites[^1][0], Is.EqualTo(new RgbColor(0, 128, 255)));
		Assert.That(fixture.Server.LedWrites[^1][1], Is.EqualTo(new RgbColor(255, 128, 0)));
	}

	[Test]
	public async Task A_zone_write_leaves_the_other_leds_alone()
	{
		await using var fixture = await LightingFixture.StartAsync(zoneCount: 2);
		fixture.Server.Devices[0].Zones[1] = new FakeZone(1, "Second", 2);
		await fixture.ReloadAsync();

		var outcome = await fixture.Lighting.SetColorAsync(
			"local", TargetScope.Zone, 0, 1, -1, new RgbColor(0, 255, 0), TimeSpan.Zero, CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(await Wait.UntilAsync(() => fixture.Server.ZoneWrites.Count == 1, TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(fixture.Server.ZoneWrites[0], Is.All.EqualTo(new RgbColor(0, 255, 0)));
		Assert.That(fixture.Server.LedWrites, Is.Empty);
	}

	[Test]
	public async Task A_flash_restores_the_colors_it_found()
	{
		await using var fixture = await LightingFixture.StartAsync();
		fixture.Server.Devices[0].Colors[0] = new RgbColor(10, 10, 10);
		await fixture.ReloadAsync();
		var before = fixture.Server.LedWrites.Count;

		var outcome = await fixture.Lighting.FlashAsync(
			"local", TargetScope.All, -1, -1, -1, new RgbColor(255, 0, 0), TimeSpan.FromMilliseconds(120), 1, CancellationToken.None);

		await Wait.UntilAsync(() => fixture.Server.LedWrites.Count > before, TimeSpan.FromSeconds(3));

		Assert.That(outcome.Succeeded, Is.True);

		// Only the first LED was lit, so putting the original colours back means the rest stay black.
		Assert.That(fixture.Server.LedWrites[^1][0], Is.EqualTo(new RgbColor(10, 10, 10)));
	}

	[Test]
	public async Task Brightness_is_scaled_into_the_mode_range()
	{
		await using var fixture = await LightingFixture.StartAsync();
		fixture.Server.Devices[0].Modes[1] = new FakeMode("Rainbow", ModeCapabilities.HasBrightness, 0, 0);
		await fixture.ReloadAsync();
		await fixture.Lighting.SetModeAsync("local", 0, 1, null, null, null, null, CancellationToken.None);

		var outcome = await fixture.Lighting.SetBrightnessAsync(25, CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(
			await Wait.UntilAsync(
				() => fixture.Server.ModeWrites.Any(write => write.Brightness == 25),
				TimeSpan.FromSeconds(2)),
			Is.True);
	}

	[Test]
	public async Task Brightness_without_a_hardware_range_scales_the_colours_it_writes()
	{
		await using var fixture = await LightingFixture.StartAsync();

		// Real controllers report Direct as per-LED colour only, with no brightness range to set.
		fixture.Server.Devices[0].Modes[0] = new FakeMode("Direct", ModeCapabilities.HasPerLedColor, 0, 0);
		await fixture.ReloadAsync();

		var dimmed = await fixture.Lighting.SetBrightnessAsync(50, CancellationToken.None);
		var outcome = await fixture.Lighting.SetColorAsync(
			"local",
			TargetScope.All,
			-1,
			-1,
			-1,
			new RgbColor(200, 100, 40),
			TimeSpan.Zero,
			CancellationToken.None);

		Assert.That(dimmed.Succeeded, Is.True, "a Direct-mode device is dimmed by scaling, not by a mode write");
		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(outcome.Error, Is.Null, "the verification must compare against the dimmed colour");
		Assert.That(fixture.Server.LedWrites[^1][0], Is.EqualTo(new RgbColor(100, 50, 20)));
	}

	[Test]
	public async Task Moving_the_brightness_repaints_what_is_already_showing()
	{
		await using var fixture = await LightingFixture.StartAsync();
		fixture.Server.Devices[0].Modes[0] = new FakeMode("Direct", ModeCapabilities.HasPerLedColor, 0, 0);
		await fixture.ReloadAsync();
		await fixture.Lighting.SetColorAsync(
			"local", TargetScope.All, -1, -1, -1, new RgbColor(200, 200, 200), TimeSpan.Zero, CancellationToken.None);

		var outcome = await fixture.Lighting.SetBrightnessAsync(50, CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(
			await Wait.UntilAsync(() => fixture.Server.LedWrites[^1][0] == new RgbColor(100, 100, 100), TimeSpan.FromSeconds(2)),
			Is.True,
			"the scene has to dim without waiting for the next colour press");
	}

	[Test]
	public async Task Dragging_the_same_level_repeatedly_does_not_compound_the_dimming()
	{
		await using var fixture = await LightingFixture.StartAsync();
		fixture.Server.Devices[0].Modes[0] = new FakeMode("Direct", ModeCapabilities.HasPerLedColor, 0, 0);
		await fixture.ReloadAsync();

		await fixture.Lighting.SetColorAsync(
			"local", TargetScope.All, -1, -1, -1, new RgbColor(200, 200, 200), TimeSpan.Zero, CancellationToken.None);

		// A drag produces dozens of writes; each one repaints, so the level must be idempotent.
		await fixture.Lighting.SetBrightnessAsync(50, CancellationToken.None);
		await Task.Delay(120);
		await fixture.Lighting.SetBrightnessAsync(50, CancellationToken.None);
		await Task.Delay(120);
		await fixture.Lighting.SetBrightnessAsync(50, CancellationToken.None);

		Assert.That(
			await Wait.UntilAsync(() => fixture.Server.LedWrites[^1][0] == new RgbColor(100, 100, 100), TimeSpan.FromSeconds(2)),
			Is.True,
			"three writes at 50% must end at half of the colour, not at an eighth");
	}

	[Test]
	public async Task Resolving_a_device_that_does_not_exist_yields_no_windows()
	{
		await using var fixture = await LightingFixture.StartAsync();

		var windows = fixture.Lighting.Resolve("local", TargetScope.Device, 7, -1, -1);

		Assert.That(windows, Is.Empty);
	}

	private sealed class LightingFixture : IAsyncDisposable
	{
		private LightingFixture(FakeOpenRgbServer server, OpenRgbConnectionManager connections, LightingService lighting, TransitionEngine transitions)
		{
			Server = server;
			Connections = connections;
			Lighting = lighting;
			_transitions = transitions;
		}

		public FakeOpenRgbServer Server { get; }

		public OpenRgbConnectionManager Connections { get; }

		public LightingService Lighting { get; }

		private readonly TransitionEngine _transitions;

		public static async Task<LightingFixture> StartAsync(int zoneCount = 1)
		{
			var server = new FakeOpenRgbServer();
			var device = server.AddDevice("Strip", 4);

			if (zoneCount > 1)
			{
				// Zones have to tile the device's LEDs: a zone's colours are a window into that list.
				var perZone = Math.Max(1, device.LedCount / zoneCount);
				device.Zones.Clear();

				for (var index = 0; index < zoneCount; index++)
				{
					device.Zones.Add(new FakeZone(index, $"Zone {index}", perZone));
				}
			}

			var log = TestLog.Create();
			var connections = new OpenRgbConnectionManager(log);
			var transitions = new TransitionEngine(log);
			var effects = new EffectsService(connections, log);
			var lighting = new LightingService(connections, new DeviceStateCache(), transitions, effects, log);

			await connections.ConfigureAsync(
				[new ServerEndpoint("local", "127.0.0.1", server.Port, true)],
				CancellationToken.None);

			var connected = await Wait.UntilAsync(() => connections.IsConnected, TimeSpan.FromSeconds(5));

			if (!connected)
			{
				throw new InvalidOperationException("The fake server never connected.");
			}

			return new LightingFixture(server, connections, lighting, transitions);
		}

		/// <summary>Re-reads the device list after a test changed what the server reports.</summary>
		public async Task ReloadAsync()
		{
			await Connections.RefreshAsync(CancellationToken.None);

			foreach (var connection in Connections.Connections)
			{
				await connection.InitializeAsync(CancellationToken.None);
			}
		}

		public async ValueTask DisposeAsync()
		{
			await _transitions.DisposeAsync();
			await Connections.DisposeAsync();
			await Server.DisposeAsync();
		}
	}
}

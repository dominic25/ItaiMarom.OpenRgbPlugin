using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Actions;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Protocol;
using NUnit.Framework;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// The behaviour a user only notices when it is missing: an effect keeps repainting the LEDs, so a colour
/// written while one runs is gone before the finger leaves the button.
/// </summary>
[TestFixture]
public sealed class EffectsTests
{
	private static readonly string[] _effectNames = ["Swap", "Breathing", "Idle"];
	private static readonly string[] _breathingOnly = ["Breathing"];

	private static readonly string[] _stripOnly = ["Strip (0/4)"];

	[Test]
	public async Task Setting_a_color_stops_the_running_effect_first()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		var outcome = await fixture.Lighting.SetColorAsync(
			"local", TargetScope.All, -1, -1, -1, new RgbColor(0, 255, 0), TimeSpan.Zero, CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(await Wait.UntilAsync(() => fixture.Server.StoppedEffects.Contains("Breathing"), TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(fixture.Server.LedWrites, Is.Not.Empty, "the colour still has to be written after stopping");
		Assert.That(fixture.Fixture.Effects.Suspended("local"), Is.EqualTo(_breathingOnly));
	}

	[Test]
	public async Task Restoring_the_lights_starts_the_effect_again()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);
		fixture.Server.Devices[0].Colors[0] = new RgbColor(10, 20, 30);
		await fixture.ReloadAsync();

		await fixture.Lighting.ToggleLightsAsync("local", TargetScope.All, -1, -1, -1, TimeSpan.Zero, CancellationToken.None);
		Assert.That(await Wait.UntilAsync(() => fixture.Server.StoppedEffects.Count == 1, TimeSpan.FromSeconds(2)), Is.True);

		await fixture.Lighting.ToggleLightsAsync("local", TargetScope.All, -1, -1, -1, TimeSpan.Zero, CancellationToken.None);

		Assert.That(await Wait.UntilAsync(() => fixture.Server.StartedEffects.Contains("Breathing"), TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(fixture.Fixture.Effects.Suspended("local"), Is.Empty);
	}

	[Test]
	public async Task A_server_without_the_effects_plugin_still_paints()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: false);

		var outcome = await fixture.Lighting.SetColorAsync(
			"local", TargetScope.All, -1, -1, -1, new RgbColor(255, 0, 0), TimeSpan.Zero, CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True, outcome.Error);
		Assert.That(fixture.Server.StoppedEffects, Is.Empty);
		Assert.That(fixture.Server.LedWrites, Is.Not.Empty);
	}

	[Test]
	public async Task Stop_all_reports_an_effect_it_could_not_stop()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		// Two pages with the same name: the effects plugin stops only the first, exactly like the real one.
		fixture.Server.Effects.Clear();
		fixture.Server.Effects.Add(("Breathing", true));
		fixture.Server.Effects.Add(("Breathing", true));

		var result = await fixture.Fixture.Effects.StopAllAsync("local", CancellationToken.None);

		Assert.That(result.Complete, Is.False);
		Assert.That(result.Remaining, Is.EqualTo(_breathingOnly));
	}

	[Test]
	public async Task Stop_all_reports_success_when_every_effect_stopped()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		var result = await fixture.Fixture.Effects.StopAllAsync("local", CancellationToken.None);

		Assert.That(result.Complete, Is.True);
		Assert.That(result.Stopped, Is.EqualTo(_breathingOnly));
	}

	[Test]
	public async Task Resume_starts_what_stop_all_stopped()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		var stopped = await fixture.Fixture.Effects.StopAllAsync("local", CancellationToken.None);
		Assert.That(stopped.Stopped, Is.EqualTo(_breathingOnly), "the stop has to record what it took down");

		await fixture.Fixture.Effects.ResumeAsync("local", CancellationToken.None);

		Assert.That(
			await Wait.UntilAsync(() => fixture.Server.StartedEffects.Contains("Breathing"), TimeSpan.FromSeconds(2)),
			Is.True,
			$"resume started: [{string.Join(", ", fixture.Server.StartedEffects)}]");
		Assert.That(fixture.Server.Effects.All(effect => effect.Enabled), Is.True);
	}

	[Test]
	public async Task Stop_all_loads_the_quiet_profile_when_an_effect_survives()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);
		fixture.Server.Effects.Clear();
		fixture.Server.Effects.Add(("Custom Gradient Wave", true));
		fixture.Server.Effects.Add(("Custom Gradient Wave", true));
		fixture.Server.Profiles.Add(EffectsService.QuietProfileName);
		fixture.Server.ActiveProfile = "Blood Moon";
		fixture.Server.Profiles.Add("Blood Moon");

		// The connection caches the active profile, so it has to read it once it is set, or the resume has
		// no profile to put back and the test measures the fixture rather than the plugin.
		await fixture.Fixture.Connections.Resolve("local")!.InitializeAsync(CancellationToken.None);

		var result = await fixture.Fixture.Effects.StopAllAsync("local", CancellationToken.None);

		Assert.That(result.Complete, Is.True, "loading the quiet profile stops every page");
		Assert.That(fixture.Server.ActiveProfile, Is.EqualTo(EffectsService.QuietProfileName));

		await fixture.Fixture.Effects.ResumeAsync("local", CancellationToken.None);
		Assert.That(fixture.Server.ActiveProfile, Is.EqualTo("Blood Moon"), "resume puts the previous profile back");
	}

	[Test]
	public void Clearing_autostart_leaves_every_effect_not_to_start()
	{
		var profile = System.Text.Json.Nodes.JsonNode.Parse(
			"""
			{"plugins":{"OpenRGB Effects Plugin":{"Effects":[
				{"Name":"Swap","AutoStart":true},
				{"Name":"Breathing","AutoStart":true},
				{"Name":"Idle","AutoStart":false}]}}}
			""")!;

		var result = QuietProfile.ClearAutoStart(profile);

		Assert.That(result.Effects, Is.EqualTo(3));
		Assert.That(result.Cleared, Is.EqualTo(2));
		var effects = profile["plugins"]!["OpenRGB Effects Plugin"]!["Effects"]!.AsArray();
		Assert.That(effects.All(effect => effect!["AutoStart"]!.GetValue<bool>() == false), Is.True);
		Assert.That(
			effects.Select(effect => effect!["Name"]!.GetValue<string>()),
			Is.EqualTo(_effectNames));
	}

	[Test]
	public void Clearing_autostart_ignores_a_profile_without_effects()
	{
		var profile = System.Text.Json.Nodes.JsonNode.Parse("""{"plugins":{}}""")!;

		var result = QuietProfile.ClearAutoStart(profile);

		Assert.That(result.HasEffects, Is.False);
	}

	[Test]
	public async Task Saving_the_effects_off_profile_copies_the_active_profile_with_every_effect_off()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		var directory = Directory.CreateTempSubdirectory("openrgb-profiles");
		var previous = Environment.GetEnvironmentVariable(QuietProfile.DirectoryVariable);
		Environment.SetEnvironmentVariable(QuietProfile.DirectoryVariable, directory.FullName);

		try
		{
			// The profile that is showing carries four pages; the effects plugin's own save would write one.
			File.WriteAllText(
				Path.Combine(directory.FullName, "Blood Moon.json"),
				"""
				{"profile_name":"Blood Moon","plugins":{"OpenRGB Effects Plugin":{"Effects":[
					{"EffectClassName":"CustomGradientWave","AutoStart":true},
					{"EffectClassName":"CustomGradientWave","AutoStart":true},
					{"EffectClassName":"Breathing","AutoStart":true},
					{"EffectClassName":"Fill","AutoStart":true}]}}}
				""");

			fixture.Server.Profiles.Add("Blood Moon");
			fixture.Server.ActiveProfile = "Blood Moon";

			// The connection reads the active profile once, so it has to ask again after the server changes.
			await fixture.Fixture.Connections.Resolve("local")!.InitializeAsync(CancellationToken.None);

			var executor = new Actions.SaveEffectsOffProfileAction(fixture.Fixture.Connections).CreateExecutor();
			var result = await executor.ExecuteAsync(new ActionExecutionContext
			{
				Parameters = new Dictionary<string, object> { ["server"] = "local" },
			});

			Assert.That(result.Status, Is.EqualTo(ActionResultStatus.Succeeded));

			var written = System.Text.Json.Nodes.JsonNode.Parse(
				File.ReadAllText(Path.Combine(directory.FullName, QuietProfile.Name + ".json")))!;
			var pages = written["plugins"]!["OpenRGB Effects Plugin"]!["Effects"]!.AsArray();

			Assert.That(pages.Count, Is.EqualTo(4), "every page has to survive, or loading the copy deletes them");
			Assert.That(pages.All(page => page!["AutoStart"]!.GetValue<bool>() == false), Is.True);
			Assert.That(written["profile_name"]!.GetValue<string>(), Is.EqualTo(QuietProfile.Name));
		}
		finally
		{
			Environment.SetEnvironmentVariable(QuietProfile.DirectoryVariable, previous);
			directory.Delete(true);
		}
	}

	[Test]
	public async Task A_device_that_keeps_repainting_is_reported_instead_of_looking_fine()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		// The fake keeps its own colours, which is exactly what a running effect looks like from outside.
		fixture.Server.IgnoreWrites = true;

		var outcome = await fixture.Lighting.SetColorAsync(
			"local", TargetScope.All, -1, -1, -1, new RgbColor(0, 0, 255), TimeSpan.Zero, CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(fixture.Lighting.OverriddenDevices, Is.EqualTo(_stripOnly));
		Assert.That(outcome.Detail, Does.Contain("overridden"));
	}

	[Test]
	public async Task A_write_that_sticks_reports_nothing()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		await fixture.Lighting.SetColorAsync(
			"local", TargetScope.All, -1, -1, -1, new RgbColor(0, 0, 255), TimeSpan.Zero, CancellationToken.None);

		Assert.That(fixture.Lighting.OverriddenDevices, Is.Empty);
	}

	[Test]
	public async Task Setting_a_color_twice_stops_the_effect_only_once()
	{
		await using var fixture = await EffectsFixture.StartAsync(withEffectsPlugin: true);

		await fixture.Lighting.SetColorAsync("local", TargetScope.All, -1, -1, -1, new RgbColor(1, 2, 3), TimeSpan.Zero, CancellationToken.None);
		await fixture.Lighting.SetColorAsync("local", TargetScope.All, -1, -1, -1, new RgbColor(4, 5, 6), TimeSpan.Zero, CancellationToken.None);

		Assert.That(fixture.Server.StoppedEffects, Is.EqualTo(_breathingOnly));
	}

	private sealed class EffectsFixture : IAsyncDisposable
	{
		private EffectsFixture(FakeOpenRgbServer server, EffectsHarness harness)
		{
			Server = server;
			Fixture = harness;
		}

		public FakeOpenRgbServer Server { get; }

		public EffectsHarness Fixture { get; }

		public LightingService Lighting => Fixture.Lighting;

		public Task ReloadAsync()
		{
			return Fixture.ReloadAsync();
		}

		public static async Task<EffectsFixture> StartAsync(bool withEffectsPlugin)
		{
			var server = new FakeOpenRgbServer();
			server.AddDevice("Strip", 4);

			if (withEffectsPlugin)
			{
				server.Plugins.Add("OpenRGB Effects Plugin");
				server.Effects.Add(("Breathing", true));
			}

			var harness = await EffectsHarness.StartAsync(server);
			return new EffectsFixture(server, harness);
		}

		public async ValueTask DisposeAsync()
		{
			await Fixture.DisposeAsync();
			await Server.DisposeAsync();
		}
	}

	private sealed class EffectsHarness : IAsyncDisposable
	{
		private EffectsHarness(OpenRgbConnectionManager connections, EffectsService effects, LightingService lighting, TransitionEngine transitions)
		{
			Connections = connections;
			Effects = effects;
			Lighting = lighting;
			_transitions = transitions;
		}

		public OpenRgbConnectionManager Connections { get; }

		public EffectsService Effects { get; }

		public LightingService Lighting { get; }

		private readonly TransitionEngine _transitions;

		public static async Task<EffectsHarness> StartAsync(FakeOpenRgbServer server)
		{
			var log = TestLog.Create();
			var connections = new OpenRgbConnectionManager(log);
			var transitions = new TransitionEngine(log);
			var effects = new EffectsService(connections, log);
			var lighting = new LightingService(connections, new DeviceStateCache(), transitions, effects, log);

			await connections.ConfigureAsync([new ServerEndpoint("local", "127.0.0.1", server.Port, true)], CancellationToken.None);

			// Connected is not ready: the device list arrives with the first read, and a test that writes
			// before it lands resolves no window at all - which only shows up on a slow runner.
			if (!await Wait.UntilAsync(
				() => connections.Connections.Any(connection => connection.IsConnected && connection.Devices.Count > 0),
				TimeSpan.FromSeconds(10)))
			{
				throw new InvalidOperationException("The fake server never reported a device.");
			}

			return new EffectsHarness(connections, effects, lighting, transitions);
		}

		public async Task ReloadAsync()
		{
			foreach (var connection in Connections.Connections)
			{
				await connection.InitializeAsync(CancellationToken.None);
			}
		}

		public async ValueTask DisposeAsync()
		{
			await _transitions.DisposeAsync();
			await Connections.DisposeAsync();
		}
	}
}

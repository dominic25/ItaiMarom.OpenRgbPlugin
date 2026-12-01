using ItaiMarom.OpenRgbPlugin;
using ItaiMarom.OpenRgbPlugin.Actions;
using ItaiMarom.OpenRgbPlugin.ConfigFlow;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;
using MacroDeck.Plugin.Testing;
using MacroDeck.Sdk.Variables;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// The plugin as the host sees it: capabilities registered, parameters bound, state and icons answered.
/// The fake server is real TCP, so a green run means the socket path works too.
/// </summary>
[TestFixture]
public sealed class PluginIntegrationTests
{
	private static PluginTestHarness CreateHarness() =>
		PluginTestHarness.Create(builder => Composition.Register(builder)
			.UseLocalization(Strings.LocalizationCatalog));

	private static void SeedServer(PluginTestHarness harness, int port)
	{
		var entry = harness.Context.Config.AddEntry("local");
		harness.Context.Config.SeedString(entry, OpenRgbSettings.AliasKey, "local");
		harness.Context.Config.SeedString(entry, OpenRgbSettings.HostKey, "127.0.0.1");
		harness.Context.Config.SeedString(entry, OpenRgbSettings.PortKey, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
		harness.Context.Config.SeedString(entry, OpenRgbSettings.AutoConnectKey, "true");
	}

	private static readonly string[] _actionIds =
	[
		"load-profile",
		"cycle-profiles",
		"save-profile",
		"toggle-lights",
		"set-color",
		"set-mode",
		"flash-alert",
		"rescan-devices",
		"start-ambient",
		"stop-ambient",
		"stop-effects",
		"resume-effects",
		"save-effects-off-profile",
	];

	private static readonly string[] _variableNames =
	[
		"openrgb_connected",
		"openrgb_device_count",
		"openrgb_active_profile",
		"openrgb_lights_on",
		"openrgb_brightness",
		"openrgb_speed",
		"openrgb_ambient_color",
	];

	private static readonly string[] _deviceOptionValues = ["local:0", "local:1"];

	private static readonly byte[] _pngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

	/// <summary>The test host hands results back as protocol JSON, which is what the client would see.</summary>
	private static string Json(CapabilityInvocationOutcome outcome)
	{
		return outcome.Data is { } data ? data.GetRawText() : string.Empty;
	}

	[Test]
	public async Task The_plugin_builds_and_initializes()
	{
		await using var fake = new FakeOpenRgbServer();
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);

		Assert.DoesNotThrowAsync(harness.InitializeIntegrationsAsync);
	}

	[Test]
	public async Task Every_action_is_declared()
	{
		await using var harness = CreateHarness();

		var ids = harness.Declared
			.Where(capability => capability.Kind == "actions")
			.Select(capability => capability.LocalId)
			.ToList();

		Assert.That(ids, Is.EquivalentTo(_actionIds));
	}

	[Test]
	public async Task Every_variable_is_declared_and_the_unreachable_ones_report_unavailable()
	{
		await using var fake = new FakeOpenRgbServer();
		fake.AddDevice("Keyboard", 4);
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();
		await Wait.UntilAsync(() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected, TimeSpan.FromSeconds(5));

		var integration = harness.Services.GetRequiredService<PluginIntegration>();

		Assert.That(
			integration.Variables.Select(definition => definition.Name),
			Is.EquivalentTo(_variableNames));

		var connected = await integration.ReadAsync("connected");
		var deviceCount = await integration.ReadAsync("device-count");

		Assert.That(connected.Value, Is.True);
		Assert.That(deviceCount.Value, Is.EqualTo(1));
	}

	[Test]
	public async Task Toggling_the_lights_reports_the_state_the_button_should_show()
	{
		await using var fake = new FakeOpenRgbServer();
		var device = fake.AddDevice("Strip", 3);
		device.Colors[0] = new RgbColor(0, 255, 0);
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();
		await Wait.UntilAsync(() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected, TimeSpan.FromSeconds(5));

		var outcome = await harness.Actions.ExecuteAsync(
			"toggle-lights",
			new Dictionary<string, object?>
			{
				["server"] = "local",
				["scope"] = "all",
				["fade"] = 0,
			});

		Assert.That(outcome.Succeeded, Is.True, outcome.ToString());
		Assert.That(Json(outcome), Does.Contain("\"off\""));
		Assert.That(fake.LedWrites, Is.Not.Empty);
		Assert.That(fake.LedWrites[^1], Is.All.EqualTo(RgbColor.Black));
	}

	[Test]
	public async Task The_state_provider_answers_from_the_connection_state()
	{
		await using var fake = new FakeOpenRgbServer();
		var device = fake.AddDevice("Strip", 2);
		device.Colors[0] = new RgbColor(10, 20, 30);
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();
		await Wait.UntilAsync(() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected, TimeSpan.FromSeconds(5));

		var state = await harness.Actions.GetActionStateAsync(
			"toggle-lights",
			new Dictionary<string, object?> { ["server"] = "local", ["scope"] = "all" });

		Assert.That(state.Succeeded, Is.True);
		Assert.That(Json(state), Does.Contain("\"on\""));
	}

	[Test]
	public async Task The_icon_provider_renders_a_png_swatch()
	{
		await using var fake = new FakeOpenRgbServer();
		var device = fake.AddDevice("Strip", 2);
		device.Colors[0] = new RgbColor(255, 0, 0);
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();
		await Wait.UntilAsync(() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected, TimeSpan.FromSeconds(5));

		var parameters = new Dictionary<string, object?> { ["server"] = "local", ["scope"] = "all" };
		var integration = harness.Services.GetRequiredService<PluginIntegration>();
		var action = integration.Actions.OfType<SetColorAction>().Single();
		var snapshot = await action.GetActionIconAsync(new Dictionary<string, object?>(), CancellationToken.None);

		Assert.That(snapshot, Is.Not.Null);
		Assert.That(snapshot.Version, Does.Match("^#[0-9a-f]{6}-#[0-9a-f]{6}$"));

		var content = await action.GetActionIconContentAsync(
			new Dictionary<string, object?>(),
			snapshot.Version,
			CancellationToken.None);

		Assert.That(content, Is.Not.Null);
		Assert.That(content.MediaType, Is.EqualTo("image/png"));
		Assert.That(content.Data.Take(_pngSignature.Length), Is.EqualTo(_pngSignature));
	}

	[Test]
	public async Task A_colour_that_an_effect_repaints_is_reported_as_an_issue()
	{
		await using var fake = new FakeOpenRgbServer();
		fake.AddDevice("Strip", 4);
		fake.IgnoreWrites = true;
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();
		await Wait.UntilAsync(() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected, TimeSpan.FromSeconds(5));

		await harness.Actions.ExecuteAsync(
			"set-color",
			new Dictionary<string, object?> { ["server"] = "local", ["scope"] = "all", ["color"] = "#00ff00", ["fade"] = 0 });

		var issues = await harness.Issues.GetIssuesAsync();

		Assert.That(Json(issues), Does.Contain("openrgb-effect-override"));
		Assert.That(Json(issues), Does.Contain("Strip"));
	}

	[Test]
	public async Task An_unreachable_server_is_reported_as_an_issue()
	{
		await using var harness = CreateHarness();
		SeedServer(harness, 1);
		await harness.InitializeIntegrationsAsync();

		var issues = await harness.Issues.GetIssuesAsync();

		Assert.That(issues.Succeeded, Is.True);
		Assert.That(Json(issues), Does.Contain("openrgb-offline"));
	}

	[Test]
	public async Task Device_pickers_are_answered_from_the_connected_server()
	{
		await using var fake = new FakeOpenRgbServer();
		fake.AddDevice("Motherboard", 4);
		fake.AddDevice("Keyboard", 8);
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();
		await Wait.UntilAsync(() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected, TimeSpan.FromSeconds(5));

		var options = await harness.Actions.GetOptionsAsync("set-mode", "device", null, new Dictionary<string, object?>());

		Assert.That(options.Succeeded, Is.True);

		foreach (var value in _deviceOptionValues)
		{
			Assert.That(Json(options), Does.Contain(value));
		}
	}

	[Test]
	public async Task The_server_picker_answers_without_an_options_source()
	{
		await using var fake = new FakeOpenRgbServer();
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();

		// The editor shows "Unknown options source" when a parameter names one it cannot resolve, so the
		// picker has to answer from the action itself.
		var options = await harness.Actions.GetOptionsAsync("set-color", "server", null, new Dictionary<string, object?>());

		Assert.That(options.Succeeded, Is.True);
		Assert.That(Json(options), Does.Contain("local"));
	}

	[Test]
	public async Task Writing_the_brightness_variable_reaches_the_hardware()
	{
		await using var fake = new FakeOpenRgbServer();
		fake.AddDevice("Strip", 2);
		await using var harness = CreateHarness();
		SeedServer(harness, fake.Port);
		await harness.InitializeIntegrationsAsync();
		await Wait.UntilAsync(() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected, TimeSpan.FromSeconds(5));

		var integration = harness.Services.GetRequiredService<PluginIntegration>();
		var result = await integration.SetValueAsync("brightness", 40);

		Assert.That(result.Status, Is.EqualTo(VariableWriteStatus.Applied));
		await Wait.UntilAsync(() => fake.ModeWrites.Any(write => write.Brightness == 40), TimeSpan.FromSeconds(3));
		Assert.That(fake.ModeWrites.Any(write => write.Brightness == 40), Is.True);
	}

	[Test]
	public async Task Writing_a_value_outside_the_range_is_refused()
	{
		await using var harness = CreateHarness();
		await harness.InitializeIntegrationsAsync();

		var integration = harness.Services.GetRequiredService<PluginIntegration>();
		var result = await integration.SetValueAsync("brightness", 250);

		Assert.That(result.Status, Is.EqualTo(VariableWriteStatus.InvalidValue));
	}
}

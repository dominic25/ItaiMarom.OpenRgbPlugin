using ItaiMarom.OpenRgbPlugin.Protocol;
using NUnit.Framework;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>The socket client against a real listener, because the framing bugs live in the stream.</summary>
[TestFixture]
public sealed class ClientTests
{
	private static readonly string[] _profiles = ["Night", "Day"];

	private static readonly string[] _saved = ["Saved"];

	[Test]
	public async Task The_client_negotiates_the_protocol_and_reads_the_device_list()
	{
		await using var server = new FakeOpenRgbServer();
		server.AddDevice("Keyboard", 4);

		using var client = new OpenRgbClient("127.0.0.1", server.Port, "tests", TimeSpan.FromSeconds(3), TestLog.Create());
		await client.ConnectAsync();

		var devices = await client.GetDevicesAsync();

		Assert.That(client.ProtocolVersion, Is.EqualTo(4));
		Assert.That(devices, Has.Count.EqualTo(1));
		Assert.That(devices[0].Name, Is.EqualTo("Keyboard"));
		Assert.That(devices[0].Leds, Has.Count.EqualTo(4));
		Assert.That(devices[0].Modes[0].Name, Is.EqualTo("Direct"));
		Assert.That(devices[0].Zones[0].LedCount, Is.EqualTo(4));
	}

	[Test]
	public async Task Led_writes_reach_the_server_in_rgb_order()
	{
		await using var server = new FakeOpenRgbServer();
		server.AddDevice("Strip", 3);

		using var client = new OpenRgbClient("127.0.0.1", server.Port, "tests", TimeSpan.FromSeconds(3), TestLog.Create());
		await client.ConnectAsync();

		var colors = new[] { new RgbColor(1, 2, 3), new RgbColor(4, 5, 6), new RgbColor(7, 8, 9) };
		await client.UpdateLedsAsync(0, colors);

		Assert.That(await Wait.UntilAsync(() => server.LedWrites.Count == 1, TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(server.LedWrites[0], Is.EqualTo(colors));
	}

	[Test]
	public async Task A_zone_write_carries_the_zone_index_and_its_colours()
	{
		await using var server = new FakeOpenRgbServer();
		server.AddDevice("Strip", 2);

		using var client = new OpenRgbClient("127.0.0.1", server.Port, "tests", TimeSpan.FromSeconds(3), TestLog.Create());
		await client.ConnectAsync();

		await client.UpdateZoneLedsAsync(0, 0, [new RgbColor(9, 8, 7), new RgbColor(6, 5, 4)]);

		Assert.That(await Wait.UntilAsync(() => server.ZoneWrites.Count == 1, TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(server.ZoneWrites[0][0], Is.EqualTo(new RgbColor(9, 8, 7)));
	}

	[Test]
	public async Task Loading_a_profile_is_sent_by_name()
	{
		await using var server = new FakeOpenRgbServer();
		server.Profiles.Add("Night");
		server.Profiles.Add("Day");
		server.ActiveProfile = "Night";

		using var client = new OpenRgbClient("127.0.0.1", server.Port, "tests", TimeSpan.FromSeconds(3), TestLog.Create());
		await client.ConnectAsync();

		Assert.That(await client.GetProfilesAsync(), Is.EqualTo(_profiles));
		Assert.That(await client.GetActiveProfileAsync(), Is.EqualTo("Night"));

		await client.LoadProfileAsync("Day");

		Assert.That(await Wait.UntilAsync(() => server.ActiveProfile == "Day", TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(await client.GetActiveProfileAsync(), Is.EqualTo("Day"));
	}

	[Test]
	public async Task Saving_a_profile_reaches_the_server()
	{
		await using var server = new FakeOpenRgbServer();
		server.AddDevice("Strip", 1);

		using var client = new OpenRgbClient("127.0.0.1", server.Port, "tests", TimeSpan.FromSeconds(3), TestLog.Create());
		await client.ConnectAsync();
		await client.SaveProfileAsync("Saved");

		Assert.That(await Wait.UntilAsync(() => server.SavedProfiles.Count == 1, TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(server.SavedProfiles, Is.EqualTo(_saved));
	}

	[Test]
	public async Task A_rescan_and_a_mode_update_reach_the_server()
	{
		await using var server = new FakeOpenRgbServer();
		server.AddDevice("Strip", 1);

		using var client = new OpenRgbClient("127.0.0.1", server.Port, "tests", TimeSpan.FromSeconds(3), TestLog.Create());
		await client.ConnectAsync();

		await client.RescanDevicesAsync();
		var device = (await client.GetDevicesAsync())[0];
		var mode = device.Modes[1];
		await client.UpdateModeAsync(0, mode.Index, mode, brightness: 42);

		Assert.That(await Wait.UntilAsync(() => server.RescanCount == 1 && server.ModeWrites.Count == 1, TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(server.ModeWrites[0].ModeIndex, Is.EqualTo(1));
		Assert.That(server.ModeWrites[0].Brightness, Is.EqualTo(42));
	}

	[Test]
	public void Connecting_to_a_closed_port_reports_it_instead_of_hanging()
	{
		using var client = new OpenRgbClient("127.0.0.1", 1, "tests", TimeSpan.FromMilliseconds(500), TestLog.Create());

		Assert.ThrowsAsync<OpenRgbConnectionException>(async () => await client.ConnectAsync());
	}
}

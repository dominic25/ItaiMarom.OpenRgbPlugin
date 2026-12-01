using ItaiMarom.OpenRgbPlugin.Protocol;
using NUnit.Framework;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// Runs against a real OpenRGB SDK server on this machine. Excluded from a normal run because it needs
/// OpenRGB running with SDK Server started; select it explicitly to prove the client against hardware.
/// </summary>
[TestFixture]
[Explicit("Needs OpenRGB running with its SDK server on 127.0.0.1:6742.")]
public sealed class LiveOpenRgbTests
{
	[Test]
	public async Task The_real_server_reports_devices_the_parser_understands()
	{
		using var client = new OpenRgbClient("127.0.0.1", 6742, "Macro Deck live check", TimeSpan.FromSeconds(5), TestLog.Create());
		await client.ConnectAsync();

		var devices = await client.GetDevicesAsync();
		TestContext.Out.WriteLine($"negotiated protocol {client.ProtocolVersion}, {devices.Count} device(s)");

		foreach (var device in devices)
		{
			TestContext.Out.WriteLine(
				$"  [{device.Index}] {device.Name} | {device.Type} | modes={device.Modes.Count} " +
				$"zones={device.Zones.Count} leds={device.Leds.Count} colours={device.Colors.Count} " +
				$"active={device.ActiveMode?.Name ?? "-"} direct={device.DirectMode is not null}");
		}

		Assert.That(devices, Is.Not.Empty, "OpenRGB reported no devices");
		Assert.That(devices.All(device => device.Leds.Count > 0), Is.True, "a device parsed without LEDs");
		Assert.That(devices.All(device => device.Colors.Count > 0), Is.True, "a device parsed without colours");

		var profiles = await client.GetProfilesAsync();
		TestContext.Out.WriteLine($"profiles: {string.Join(", ", profiles)}");
		Assert.That(profiles, Is.Not.Empty, "OpenRGB reported no profiles");

		TestContext.Out.WriteLine($"active profile: {await client.GetActiveProfileAsync() ?? "(unknown)"}");
	}

	[Test]
	public async Task Writing_the_current_colours_back_is_accepted()
	{
		using var client = new OpenRgbClient("127.0.0.1", 6742, "Macro Deck live check", TimeSpan.FromSeconds(5), TestLog.Create());
		await client.ConnectAsync();

		var device = (await client.GetDevicesAsync()).First(device => device.DirectMode is not null);

		// Re-writing the colours that are already there proves the write path without changing anything.
		await client.UpdateLedsAsync(device.Index, [.. device.Colors]);

		var after = (await client.GetDevicesAsync()).First(candidate => candidate.Index == device.Index);
		TestContext.Out.WriteLine($"{device.Name}: wrote {device.Colors.Count} colours back, primary is now {after.PrimaryColor.ToHex()}");
	}
}

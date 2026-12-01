using System.Text;
using ItaiMarom.OpenRgbPlugin.Protocol;
using NUnit.Framework;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// The parser is the risky part of a hand-written protocol client, so it is checked against a byte array
/// written out by hand rather than against the packets the fake server builds.
/// </summary>
[TestFixture]
public sealed class ProtocolTests
{
	[TestCase("#ff8800", 255, 136, 0)]
	[TestCase("ff8800", 255, 136, 0)]
	[TestCase("#f80", 255, 136, 0)]
	[TestCase("rgb(1, 2, 3)", 1, 2, 3)]
	public void Colors_parse_from_the_forms_users_type(string text, byte r, byte g, byte b)
	{
		Assert.That(RgbColor.TryParse(text, out var color), Is.True);
		Assert.That((color.R, color.G, color.B), Is.EqualTo((r, g, b)));
	}

	[Test]
	public void An_unreadable_color_is_rejected_instead_of_becoming_black()
	{
		Assert.That(RgbColor.TryParse("not a color", out _), Is.False);
		Assert.That(RgbColor.TryParse(string.Empty, out _), Is.False);
	}

	[Test]
	public void A_color_round_trips_through_its_hex_form()
	{
		var color = RgbColor.Parse("#12ab34");
		Assert.That(color.ToHex(), Is.EqualTo("#12ab34"));
	}

	[Test]
	public void Interpolation_reaches_the_target_exactly()
	{
		var from = new RgbColor(0, 0, 0);
		var to = new RgbColor(200, 100, 50);

		Assert.That(RgbColor.Lerp(from, to, 0), Is.EqualTo(from));
		Assert.That(RgbColor.Lerp(from, to, 1), Is.EqualTo(to));
		Assert.That(RgbColor.Lerp(from, to, 0.5), Is.EqualTo(new RgbColor(100, 50, 25)));
	}

	[Test]
	public void A_device_description_parses_field_by_field()
	{
		var device = OpenRgbProtocol.ReadDeviceDescription(BuildDevice(), 0);

		Assert.Multiple(() =>
		{
			Assert.That(device.Name, Is.EqualTo("Test Device"));
			Assert.That(device.Vendor, Is.EqualTo("Vendor"));
			Assert.That(device.Description, Is.EqualTo("Description"));
			Assert.That(device.Serial, Is.EqualTo("SN1"));
			Assert.That(device.Location, Is.EqualTo("location"));
			Assert.That(device.ActiveModeIndex, Is.EqualTo(1));
			Assert.That(device.Modes, Has.Count.EqualTo(2));
			Assert.That(device.Modes[1].Name, Is.EqualTo("Rainbow"));
			Assert.That(device.Modes[1].Flags, Is.EqualTo(ModeCapabilities.HasSpeed | ModeCapabilities.HasBrightness));
			Assert.That(device.Modes[1].SpeedMin, Is.EqualTo(10));
			Assert.That(device.Modes[1].SpeedMax, Is.EqualTo(200));
			Assert.That(device.Modes[1].Brightness, Is.EqualTo(80));
			Assert.That(device.Zones, Has.Count.EqualTo(1));
			Assert.That(device.Zones[0].Name, Is.EqualTo("Zone"));
			Assert.That(device.Zones[0].LedCount, Is.EqualTo(2));
			Assert.That(device.Zones[0].LedCount, Is.EqualTo(2));
			Assert.That(device.Leds, Has.Count.EqualTo(2));
			Assert.That(device.Colors, Has.Count.EqualTo(2));
			Assert.That(device.Colors[0], Is.EqualTo(new RgbColor(10, 20, 30)));
			Assert.That(device.Colors[1], Is.EqualTo(new RgbColor(40, 50, 60)));
			Assert.That(device.Zones[0].Colors[1], Is.EqualTo(new RgbColor(40, 50, 60)));
		});
	}

	[Test]
	public void Direct_mode_is_found_by_name()
	{
		var device = OpenRgbProtocol.ReadDeviceDescription(BuildDevice(), 0);

		Assert.That(device.DirectMode, Is.Not.Null);
		Assert.That(device.DirectMode!.Name, Is.EqualTo("Direct"));
	}

	[Test]
	public void A_truncated_description_is_a_protocol_error_not_a_partial_device()
	{
		var bytes = BuildDevice()[..40];

		Assert.Throws<OpenRgbProtocolException>(() => OpenRgbProtocol.ReadDeviceDescription(bytes, 0));
	}

	private static byte[] BuildDevice()
	{
		var payload = new List<byte>();
		payload.AddRange(UInt32(0)); // size, filled by the server
		payload.AddRange(UInt32(1)); // motherboard

		WriteString(payload, "Test Device");
		WriteString(payload, "Vendor");
		WriteString(payload, "Description");
		WriteString(payload, "1.0");
		WriteString(payload, "SN1");
		WriteString(payload, "location");

		payload.AddRange(UInt16(2));
		payload.AddRange(UInt32(1)); // active mode index

		WriteMode(payload, "Direct", ModeCapabilities.HasPerLedColor, 0, 0, 0, 100);
		WriteMode(payload, "Rainbow", ModeCapabilities.HasSpeed | ModeCapabilities.HasBrightness, 10, 200, 50, 80);

		payload.AddRange(UInt16(1));
		WriteString(payload, "Zone");
		payload.AddRange(UInt32(1)); // linear
		payload.AddRange(UInt32(1));
		payload.AddRange(UInt32(64));
		payload.AddRange(UInt32(2));
		payload.AddRange(UInt16(0)); // no matrix
		payload.AddRange(UInt16(0)); // no segments

		payload.AddRange(UInt16(2));
		WriteString(payload, "LED 1");
		payload.AddRange(UInt32(0));
		WriteString(payload, "LED 2");
		payload.AddRange(UInt32(1));

		payload.AddRange(UInt16(2));
		payload.AddRange([10, 20, 30, 0]);
		payload.AddRange([40, 50, 60, 0]);

		return [.. payload];
	}

	private static void WriteMode(List<byte> payload, string name, ModeCapabilities flags, uint speedMin, uint speedMax, uint speed, uint brightness)
	{
		WriteString(payload, name);
		payload.AddRange(UInt32(0)); // value
		payload.AddRange(UInt32((uint)flags));
		payload.AddRange(UInt32(speedMin));
		payload.AddRange(UInt32(speedMax));
		payload.AddRange(UInt32(0)); // brightness min
		payload.AddRange(UInt32(100)); // brightness max
		payload.AddRange(UInt32(0)); // colors min
		payload.AddRange(UInt32(0)); // colors max
		payload.AddRange(UInt32(speed));
		payload.AddRange(UInt32(brightness));
		payload.AddRange(UInt32(0)); // direction
		payload.AddRange(UInt32(0)); // color mode
		payload.AddRange(UInt16(0)); // colors
	}

	private static void WriteString(List<byte> payload, string value)
	{
		var bytes = Encoding.UTF8.GetBytes(value + "\0");
		payload.AddRange(UInt16((ushort)bytes.Length));
		payload.AddRange(bytes);
	}

	private static byte[] UInt16(ushort value)
	{
		var bytes = new byte[2];
		BitConverter.TryWriteBytes(bytes, value);
		return bytes;
	}

	private static byte[] UInt32(uint value)
	{
		var bytes = new byte[4];
		BitConverter.TryWriteBytes(bytes, value);
		return bytes;
	}
}

using System.Buffers.Binary;
using System.Text;

namespace ItaiMarom.OpenRgbPlugin.Protocol;

/// <summary>
/// The OpenRGB SDK wire format: a 16-byte header of magic, device index, packet id and payload size,
/// followed by the payload. Everything is little endian.
/// </summary>
public static class OpenRgbProtocol
{
	/// <summary>"ORGB", which is 6742 on a phone keypad.</summary>
	public static ReadOnlySpan<byte> Magic => "ORGB"u8;

	public const int HeaderSize = 16;
	public const int DefaultPort = 6742;

	/// <summary>
	/// Protocol 4 is the newest version whose description layout the plugin needs. Later versions add zone
	/// modes, display names and controller ids that would only be dead weight here.
	/// </summary>
	public const int ClientProtocolVersion = 4;

	/// <summary>Brightness arrived in protocol 3, so an older server cannot scale hardware brightness.</summary>
	public const int MinimumProtocolVersionForBrightness = 3;

	/// <summary>Segments arrived in protocol 4.</summary>
	public const int MinimumProtocolVersionForSegments = 4;

	public const uint PacketRequestControllerCount = 0;
	public const uint PacketRequestControllerData = 1;
	public const uint PacketRequestProtocolVersion = 40;
	public const uint PacketSetClientName = 50;
	public const uint PacketDeviceListUpdated = 100;
	public const uint PacketDetectionStarted = 101;
	public const uint PacketDetectionProgress = 102;
	public const uint PacketDetectionComplete = 103;
	public const uint PacketRequestRescan = 140;
	public const uint PacketGetProfileList = 150;
	public const uint PacketSaveProfile = 151;
	public const uint PacketLoadProfile = 152;
	public const uint PacketDeleteProfile = 153;
	public const uint PacketRequestPlugins = 200;
	public const uint PacketPluginSpecific = 201;
	public const uint PacketGetActiveProfile = 156;
	public const uint PacketActiveProfileChanged = 157;
	public const uint PacketProfileLoaded = 158;
	public const uint PacketUpdateLeds = 1050;
	public const uint PacketUpdateZoneLeds = 1051;
	public const uint PacketSetCustomMode = 1100;
	public const uint PacketUpdateMode = 1101;

	/// <summary>Writes a header followed by its payload.</summary>
	public static byte[] BuildPacket(uint packetId, ReadOnlySpan<byte> payload, int deviceIndex = 0)
	{
		var packet = new byte[HeaderSize + payload.Length];
		Magic.CopyTo(packet);
		BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)deviceIndex);
		BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), packetId);
		BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), (uint)payload.Length);
		payload.CopyTo(packet.AsSpan(HeaderSize));
		return packet;
	}

	public static byte[] BuildPacket(uint packetId, Action<SpanWriter> write, int deviceIndex = 0)
	{
		var writer = new SpanWriter();
		write(writer);
		return BuildPacket(packetId, writer.WrittenSpan, deviceIndex);
	}

	/// <summary>The payload the server hands back for a controller, parsed for the negotiated version.</summary>
	public static OpenRgbDevice ReadDeviceDescription(ReadOnlySpan<byte> payload, int expectedIndex)
	{
		var reader = new PacketReader(payload);

		// The first field is the reply's own size and carries no information the caller needs.
		_ = reader.ReadUInt32();

		var type = (DeviceType)reader.ReadInt32();
		var name = reader.ReadString();
		var vendor = reader.ReadString();
		var description = reader.ReadString();
		var version = reader.ReadString();
		var serial = reader.ReadString();
		var location = reader.ReadString();

		var modeCount = reader.ReadUInt16();
		var activeMode = reader.ReadInt32();
		var modes = new OpenRgbMode[modeCount];

		for (var index = 0; index < modeCount; index++)
		{
			modes[index] = ReadMode(ref reader, index);
		}

		var zoneCount = reader.ReadUInt16();
		var zones = new OpenRgbZone[zoneCount];
		var firstLed = 0;

		for (var index = 0; index < zoneCount; index++)
		{
			var zone = ReadZone(ref reader, index, out var ledCount);
			zone = zone with { FirstLed = firstLed };
			firstLed += ledCount;
			zones[index] = zone;
		}

		var ledCountTotal = reader.ReadUInt16();
		var leds = new OpenRgbLed[ledCountTotal];

		for (var index = 0; index < ledCountTotal; index++)
		{
			var ledName = reader.ReadString();
			_ = reader.ReadUInt32();
			leds[index] = new OpenRgbLed(index, ledName);
		}

		var colorCount = reader.ReadUInt16();
		var colors = new RgbColor[colorCount];

		for (var index = 0; index < colorCount; index++)
		{
			colors[index] = reader.ReadColor();
		}

		// Zone colours are a window into the device's LED list, so they are sliced once it is complete.
		for (var index = 0; index < zones.Length; index++)
		{
			var zone = zones[index];
			var start = Math.Clamp(zone.FirstLed, 0, colors.Length);
			var length = Math.Clamp(zone.LedCount, 0, colors.Length - start);
			zones[index] = zone with { Colors = colors.AsSpan(start, length).ToArray() };
		}

		return new OpenRgbDevice(
			expectedIndex,
			type,
			name,
			vendor,
			description,
			version,
			serial,
			location,
			activeMode,
			modes,
			zones,
			leds,
			colors);
	}

	/// <summary>Serialises a mode back into the description a mode update carries.</summary>
	public static void WriteModeDescription(SpanWriter writer, OpenRgbMode mode)
	{
		writer.WriteString(mode.Name);
		writer.WriteInt32(mode.Value);
		writer.WriteUInt32((uint)mode.Flags);
		writer.WriteUInt32(mode.SpeedMin);
		writer.WriteUInt32(mode.SpeedMax);
		writer.WriteUInt32(mode.BrightnessMin);
		writer.WriteUInt32(mode.BrightnessMax);
		writer.WriteUInt32(mode.ColorsMin);
		writer.WriteUInt32(mode.ColorsMax);
		writer.WriteUInt32(mode.Speed);
		writer.WriteUInt32(mode.Brightness);
		writer.WriteUInt32((uint)mode.Direction);
		writer.WriteUInt32((uint)mode.ColorMode);
		writer.WriteUInt16((ushort)mode.Colors.Count);

		foreach (var color in mode.Colors)
		{
			writer.WriteColor(color);
		}
	}

	public static byte[] BuildUpdateLeds(ReadOnlySpan<RgbColor> colors, int deviceIndex)
	{
		// The size field counts itself, so the payload is four bytes longer than the colour block.
		var payloadLength = 4 + 2 + (colors.Length * 4);
		var payload = new byte[payloadLength];
		BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)payloadLength);
		BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), (ushort)colors.Length);

		for (var index = 0; index < colors.Length; index++)
		{
			WriteColor(payload.AsSpan(6 + (index * 4)), colors[index]);
		}

		return BuildPacket(PacketUpdateLeds, payload, deviceIndex);
	}

	public static byte[] BuildUpdateZoneLeds(int zoneIndex, ReadOnlySpan<RgbColor> colors, int deviceIndex)
	{
		var payloadLength = 4 + 4 + 2 + (colors.Length * 4);
		var payload = new byte[payloadLength];
		BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)payloadLength);
		BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), (uint)zoneIndex);
		BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8), (ushort)colors.Length);

		for (var index = 0; index < colors.Length; index++)
		{
			WriteColor(payload.AsSpan(10 + (index * 4)), colors[index]);
		}

		return BuildPacket(PacketUpdateZoneLeds, payload, deviceIndex);
	}

	public static byte[] BuildUpdateMode(int modeIndex, OpenRgbMode mode, int deviceIndex, uint? brightness)
	{
		var effective = brightness is { } level
			? mode with { Brightness = Math.Clamp(level, mode.BrightnessMin, mode.BrightnessMax) }
			: mode;

		var body = new SpanWriter();
		body.WriteUInt32(0); // placeholder for the payload size
		body.WriteInt32(modeIndex);
		WriteModeDescription(body, effective);

		var payload = body.WrittenSpan.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)payload.Length);
		return BuildPacket(PacketUpdateMode, payload, deviceIndex);
	}

	public static byte[] BuildStringPacket(uint packetId, string value)
	{
		var text = Encoding.UTF8.GetBytes(value + "\0");
		return BuildPacket(packetId, text);
	}

	/// <summary>Reads the profile list: a size, a count, then the names.</summary>
	public static IReadOnlyList<string> ReadProfileList(ReadOnlySpan<byte> payload)
	{
		var reader = new PacketReader(payload);
		_ = reader.ReadUInt32();
		var count = reader.ReadUInt16();
		var profiles = new string[count];

		for (var index = 0; index < count; index++)
		{
			profiles[index] = reader.ReadString();
		}

		return profiles;
	}

	/// <summary>Reads the plugin list: a size, a count, then name, description, version, id and SDK version.</summary>
	public static IReadOnlyList<OpenRgbPluginInfo> ReadPluginList(ReadOnlySpan<byte> payload)
	{
		var reader = new PacketReader(payload);
		_ = reader.ReadUInt32();
		var count = reader.ReadUInt16();
		var plugins = new OpenRgbPluginInfo[count];

		for (var index = 0; index < count; index++)
		{
			var name = reader.ReadString();
			var description = reader.ReadString();
			var version = reader.ReadString();
			var id = reader.ReadInt32();
			var sdkVersion = reader.ReadInt32();
			plugins[index] = new OpenRgbPluginInfo(id, name, description, version, sdkVersion);
		}

		return plugins;
	}

	/// <summary>Reads the effect list an effects-plugin reply carries.</summary>
	public static IReadOnlyList<(string Name, string Description, bool Enabled)> ReadEffectList(
		ReadOnlySpan<byte> payload,
		int sdkVersion)
	{
		var reader = new PacketReader(payload);
		_ = reader.ReadUInt32();

		if (sdkVersion > 1)
		{
			reader.Skip(EffectsProtocol.SdkVersion2ReplyPrefix);
		}

		var count = reader.ReadUInt16();
		var effects = new (string, string, bool)[count];

		for (var index = 0; index < count; index++)
		{
			var name = reader.ReadString();
			var description = reader.ReadString();
			var enabled = reader.ReadByte() != 0;
			effects[index] = (name, description, enabled);
		}

		return effects;
	}

	/// <summary>The payload of a plugin-specific packet: the command, then an optional SDK string.</summary>
	public static byte[] BuildPluginPayload(uint command, string? name = null)
	{
		var writer = new SpanWriter();
		writer.WriteUInt32(command);

		if (name is not null)
		{
			writer.WriteString(name);
		}

		return writer.WrittenSpan.ToArray();
	}

	private static OpenRgbMode ReadMode(ref PacketReader reader, int index)
	{
		var name = reader.ReadString();
		var value = reader.ReadInt32();
		var flags = (ModeCapabilities)reader.ReadUInt32();
		var speedMin = reader.ReadUInt32();
		var speedMax = reader.ReadUInt32();
		var brightnessMin = reader.ReadUInt32();
		var brightnessMax = reader.ReadUInt32();
		var colorsMin = reader.ReadUInt32();
		var colorsMax = reader.ReadUInt32();
		var speed = reader.ReadUInt32();
		var brightness = reader.ReadUInt32();
		var direction = reader.ReadInt32();
		var colorMode = reader.ReadInt32();

		var colorCount = reader.ReadUInt16();
		var colors = new RgbColor[colorCount];

		for (var colorIndex = 0; colorIndex < colorCount; colorIndex++)
		{
			colors[colorIndex] = reader.ReadColor();
		}

		return new OpenRgbMode(
			index,
			name,
			value,
			flags,
			flags.HasFlag(ModeCapabilities.HasSpeed) ? speedMin : 0,
			flags.HasFlag(ModeCapabilities.HasSpeed) ? speedMax : 0,
			flags.HasFlag(ModeCapabilities.HasBrightness) ? brightnessMin : 0,
			flags.HasFlag(ModeCapabilities.HasBrightness) ? brightnessMax : 0,
			colorsMin,
			colorsMax,
			speed,
			brightness,
			direction,
			colorMode,
			colors);
	}

	private static OpenRgbZone ReadZone(ref PacketReader reader, int index, out int ledCount)
	{
		var name = reader.ReadString();
		var type = (ZoneType)reader.ReadUInt32();
		var ledsMin = reader.ReadInt32();
		var ledsMax = reader.ReadInt32();
		ledCount = reader.ReadInt32();

		var matrixSize = reader.ReadUInt16();
		var height = 0;
		var width = 0;

		if (matrixSize > 0)
		{
			height = reader.ReadInt32();
			width = reader.ReadInt32();
			reader.Skip(height * width * 4);
		}

		var segmentCount = reader.ReadUInt16();
		var segments = new OpenRgbSegment[segmentCount];

		for (var segmentIndex = 0; segmentIndex < segmentCount; segmentIndex++)
		{
			var segmentName = reader.ReadString();
			var segmentType = (ZoneType)reader.ReadUInt32();
			var start = reader.ReadInt32();
			var segmentLeds = reader.ReadInt32();
			segments[segmentIndex] = new OpenRgbSegment(segmentIndex, segmentName, segmentType, start, segmentLeds);
		}

		return new OpenRgbZone(index, name, type, ledCount, ledsMin, ledsMax, height, width, segments, []);
	}

	private static void WriteColor(Span<byte> destination, RgbColor color)
	{
		destination[0] = color.R;
		destination[1] = color.G;
		destination[2] = color.B;
		destination[3] = 0;
	}
}

/// <summary>Small growable little-endian writer for the payload sizes the SDK needs.</summary>
public sealed class SpanWriter
{
	private byte[] _buffer = new byte[256];
	private int _length;

	public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

	public void WriteUInt16(ushort value)
	{
		Ensure(2);
		BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_length), value);
		_length += 2;
	}

	public void WriteUInt32(uint value)
	{
		Ensure(4);
		BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_length), value);
		_length += 4;
	}

	public void WriteInt32(int value) => WriteUInt32(unchecked((uint)value));

	public void WriteString(string value)
	{
		// The SDK writes the count of bytes including the terminating zero.
		var bytes = Encoding.UTF8.GetBytes(value);
		WriteUInt16((ushort)(bytes.Length + 1));
		Ensure(bytes.Length + 1);
		bytes.CopyTo(_buffer.AsSpan(_length));
		_length += bytes.Length;
		_buffer[_length++] = 0;
	}

	public void WriteColor(RgbColor color)
	{
		Ensure(4);
		_buffer[_length] = color.R;
		_buffer[_length + 1] = color.G;
		_buffer[_length + 2] = color.B;
		_buffer[_length + 3] = 0;
		_length += 4;
	}

	private void Ensure(int count)
	{
		if (_length + count <= _buffer.Length)
		{
			return;
		}

		Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
	}
}

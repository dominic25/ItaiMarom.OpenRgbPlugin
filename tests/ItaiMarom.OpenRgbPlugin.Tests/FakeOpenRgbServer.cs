using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// An in-process OpenRGB SDK server. It speaks the same wire format the plugin parses, so the tests
/// exercise the real socket code instead of a mock of it.
/// </summary>
public sealed class FakeOpenRgbServer : IAsyncDisposable
{
	public const uint ProtocolVersion = 4;

	private readonly TcpListener _listener;
	private readonly CancellationTokenSource _stop = new();
	private readonly Task _accept;
	private readonly List<TcpClient> _clients = [];

	public FakeOpenRgbServer()
	{
		_listener = new TcpListener(IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_accept = Task.Run(() => AcceptAsync(_stop.Token));
	}

	public int Port { get; }

	public List<FakeDevice> Devices { get; } = [];

	public List<string> Profiles { get; } = [];

	public string? ActiveProfile { get; set; }

	public List<RgbColor[]> LedWrites { get; } = [];

	/// <summary>Set to imitate an effect that repaints: writes are recorded but the device keeps its colours.</summary>
	public bool IgnoreWrites { get; set; }

	public List<RgbColor[]> ZoneWrites { get; } = [];

	public List<(int DeviceIndex, int ModeIndex, uint Brightness)> ModeWrites { get; } = [];

	public int SetCustomModeCount { get; private set; }

	public int RescanCount { get; private set; }

	public List<string> SavedProfiles { get; } = [];

	/// <summary>Server-side plugins this fake reports, by name. Empty means no effect support at all.</summary>
	public List<string> Plugins { get; } = [];

	public List<(string Name, bool Enabled)> Effects { get; } = [];

	public List<string> StoppedEffects { get; } = [];

	public List<string> StartedEffects { get; } = [];

	public FakeDevice AddDevice(string name, int ledCount, bool supportsBrightness = true)
	{
		var device = new FakeDevice(Devices.Count, name, ledCount, supportsBrightness);
		Devices.Add(device);
		return device;
	}

	/// <summary>Pushes the device-list-updated packet the way a rescan would announce itself.</summary>
	public async Task NotifyDeviceListUpdatedAsync()
	{
		foreach (var client in _clients.ToArray())
		{
			try
			{
				await client.GetStream().WriteAsync(Header(0, 100, 0), _stop.Token);
			}
			catch (Exception exception) when (exception is IOException or ObjectDisposedException)
			{
			}
		}
	}

	private async Task AcceptAsync(CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{
			TcpClient client;

			try
			{
				client = await _listener.AcceptTcpClientAsync(cancellationToken);
			}
			catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
			{
				return;
			}

			lock (_clients)
			{
				_clients.Add(client);
			}

			_ = Task.Run(() => ServeAsync(client, cancellationToken), cancellationToken);
		}
	}

	private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
	{
		var stream = client.GetStream();
		var header = new byte[16];

		try
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				await ReadExactlyAsync(stream, header, cancellationToken);
				var deviceIndex = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
				var packetId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
				var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));

				var body = new byte[size];
				await ReadExactlyAsync(stream, body, cancellationToken);

				var reply = Handle(packetId, deviceIndex, body);

				if (reply is not null)
				{
					await stream.WriteAsync(reply, cancellationToken);
				}
			}
		}
		catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
		{
		}
		finally
		{
			client.Dispose();
		}
	}

	private byte[]? Handle(uint packetId, int deviceIndex, byte[] body)
	{
		switch (packetId)
		{
			case 40:
				return Reply(0, 40, UInt32(ProtocolVersion));

			case 50:
				return null;

			case 0:
				return Reply(0, 0, UInt32((uint)Devices.Count));

			case 1:
				// A real server answers a protocol 0 description when the request omits the version, which
				// has no vendor string at all. Refusing here keeps that regression loud.
				if (body.Length != 4 || BinaryPrimitives.ReadUInt32LittleEndian(body) != ProtocolVersion)
				{
					return Reply(deviceIndex, 1, UInt32(0));
				}

				return Reply(deviceIndex, 1, Describe(deviceIndex));

			case 150:
				var list = new List<byte>();
				var names = Profiles.Select(profile => Encoding.UTF8.GetBytes(profile + "\0")).ToList();
				list.AddRange(UInt32((uint)(4 + 2 + names.Sum(name => 2 + name.Length))));
				list.AddRange(UInt16((ushort)names.Count));

				foreach (var name in names)
				{
					list.AddRange(UInt16((ushort)name.Length));
					list.AddRange(name);
				}

				return Reply(0, 150, [.. list]);

			case 151:
				SavedProfiles.Add(Encoding.UTF8.GetString(body).TrimEnd('\0'));
				if (!Profiles.Contains(SavedProfiles[^1]))
				{
					Profiles.Add(SavedProfiles[^1]);
				}

				return null;

			case 152:
				var requested = Encoding.UTF8.GetString(body).TrimEnd('\0');

				// OpenRGB loads by name and finds nothing for a profile that does not exist, which is what a
				// plugin sees when it asks for a quiet profile nobody has saved yet.
				if (!Profiles.Contains(requested, StringComparer.OrdinalIgnoreCase))
				{
					return null;
				}

				ActiveProfile = requested;

				// The effects plugin stops every effect when a lighting profile loads.
				for (var index = 0; index < Effects.Count; index++)
				{
					Effects[index] = (Effects[index].Name, false);
				}

				return null;

			case 156:
				var active = Encoding.UTF8.GetBytes((ActiveProfile ?? string.Empty) + "\0");
				return Reply(0, 156, active);

			case 200:
				return Reply(0, 200, DescribePlugins());

			case 201:
				return HandlePluginSpecific(body);

			case 140:
				RescanCount++;
				return null;

			case 1050:
				var deviceColours = ReadColors(body, 4);
				LedWrites.Add(deviceColours);

				if (!IgnoreWrites && deviceIndex >= 0 && deviceIndex < Devices.Count)
				{
					Devices[deviceIndex].Colors.Clear();
					Devices[deviceIndex].Colors.AddRange(deviceColours);
				}

				return null;

			case 1051:
				var zoneColours = ReadColors(body, 8);
				ZoneWrites.Add(zoneColours);

				if (!IgnoreWrites && deviceIndex >= 0 && deviceIndex < Devices.Count && zoneColours.Length > 0)
				{
					var target = Devices[deviceIndex];
					var start = 0;

					for (var zone = 0; zone < target.Zones.Count; zone++)
					{
						if (zone == BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4)))
						{
							for (var index = 0; index < zoneColours.Length && start + index < target.Colors.Count; index++)
							{
								target.Colors[start + index] = zoneColours[index];
							}

							break;
						}

						start += target.Zones[zone].LedCount;
					}
				}

				return null;

			case 1100:
				SetCustomModeCount++;
				return null;

			case 1101:
				var modeIndex = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4));
				ModeWrites.Add((deviceIndex, modeIndex, ReadModeBrightness(body)));
				return null;

			default:
				return null;
		}
	}

	private byte[] DescribePlugins()
	{
		var payload = new List<byte>();
		payload.AddRange(UInt32(0));
		payload.AddRange(UInt16((ushort)Plugins.Count));

		for (var index = 0; index < Plugins.Count; index++)
		{
			WriteString(payload, Plugins[index]);
			WriteString(payload, "Fake plugin");
			WriteString(payload, "1.0");
			payload.AddRange(UInt32((uint)index));
			payload.AddRange(UInt32(2)); // SDK version 2, so replies carry the extra prefix
		}

		var bytes = payload.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
		return bytes;
	}

	private byte[]? HandlePluginSpecific(byte[] body)
	{
		var command = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0));
		var name = ReadUtf8(body, 4);

		switch (command)
		{
			case 0:
				var list = new List<byte>();
				list.AddRange(UInt32(0)); // packet type
				list.AddRange([1, 1, 0, 0]); // SDK version 2 prefix
				list.AddRange(UInt16((ushort)Effects.Count));

				foreach (var effect in Effects)
				{
					WriteString(list, effect.Name);
					WriteString(list, "Fake effect");
					list.Add((byte)(effect.Enabled ? 1 : 0));
				}

				return Reply(0, 201, [.. list]);

			case 20:
				StartedEffects.Add(name);
				SetFirst(name, true);
				return null;

			case 21:
				StoppedEffects.Add(name);

				// The real plugin breaks on the first page with a matching name, so a duplicate survives.
				SetFirst(name, false);
				return null;

			default:
				return null;
		}
	}

	private void SetFirst(string name, bool enabled)
	{
		for (var index = 0; index < Effects.Count; index++)
		{
			if (Effects[index].Name == name)
			{
				Effects[index] = (name, enabled);
				return;
			}
		}
	}

	private static string ReadUtf8(byte[] body, int offset)
	{
		// The effect-list request carries no name after its command word.
		if (body.Length <= offset)
		{
			return string.Empty;
		}

		var length = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset));
		return Encoding.UTF8.GetString(body, offset + 2, Math.Max(0, length - 1));
	}

	private static RgbColor[] ReadColors(byte[] body, int countOffset)
	{
		var count = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(countOffset));
		var colors = new RgbColor[count];

		for (var index = 0; index < count; index++)
		{
			var start = countOffset + 2 + (index * 4);
			colors[index] = new RgbColor(body[start], body[start + 1], body[start + 2]);
		}

		return colors;
	}

	private static uint ReadModeBrightness(byte[] body)
	{
		// Mode description: size, index, name, value, flags, speed min/max, brightness min/max.
		var reader = new Cursor(body, 8);
		_ = reader.String();
		_ = reader.Int32();
		_ = reader.UInt32();
		_ = reader.UInt32();
		_ = reader.UInt32();
		_ = reader.UInt32();
		_ = reader.UInt32();
		_ = reader.UInt32();
		_ = reader.UInt32();
		_ = reader.UInt32();
		return reader.UInt32();
	}

	private byte[] Describe(int deviceIndex)
	{
		if (deviceIndex < 0 || deviceIndex >= Devices.Count)
		{
			return Reply(deviceIndex, 1, []);
		}

		var device = Devices[deviceIndex];
		var payload = new List<byte>();

		// The parser reads past a leading size field that the server fills in for the whole reply.
		payload.AddRange(UInt32(0));
		payload.AddRange(UInt32((uint)device.Type));
		WriteString(payload, device.Name);
		WriteString(payload, "Fake Vendor");
		WriteString(payload, "Fake device");
		WriteString(payload, "1.0");
		WriteString(payload, device.Serial);
		WriteString(payload, "fake://device");

		payload.AddRange(UInt16((ushort)device.Modes.Count));
		payload.AddRange(UInt32((uint)device.ActiveModeIndex));

		foreach (var mode in device.Modes)
		{
			WriteString(payload, mode.Name);
			payload.AddRange(UInt32(0)); // value
			payload.AddRange(UInt32((uint)mode.Flags));
			payload.AddRange(UInt32(mode.SpeedMin));
			payload.AddRange(UInt32(mode.SpeedMax));
			payload.AddRange(UInt32(mode.BrightnessMin));
			payload.AddRange(UInt32(mode.BrightnessMax));
			payload.AddRange(UInt32(0)); // colors min
			payload.AddRange(UInt32(0)); // colors max
			payload.AddRange(UInt32(mode.Speed));
			payload.AddRange(UInt32(mode.Brightness));
			payload.AddRange(UInt32(0)); // direction
			payload.AddRange(UInt32(0)); // color mode
			payload.AddRange(UInt16(0)); // mode colours
		}

		payload.AddRange(UInt16((ushort)device.Zones.Count));

		foreach (var zone in device.Zones)
		{
			WriteString(payload, zone.Name);
			payload.AddRange(UInt32(1)); // linear
			payload.AddRange(UInt32(1)); // leds min
			payload.AddRange(UInt32(512)); // leds max
			payload.AddRange(UInt32((uint)zone.LedCount));
			payload.AddRange(UInt16(0)); // no matrix
			payload.AddRange(UInt16(0)); // no segments
		}

		payload.AddRange(UInt16((ushort)device.LedCount));

		for (var index = 0; index < device.LedCount; index++)
		{
			WriteString(payload, $"LED {index}");
			payload.AddRange(UInt32((uint)index));
		}

		payload.AddRange(UInt16((ushort)device.Colors.Count));

		foreach (var color in device.Colors)
		{
			payload.AddRange([color.R, color.G, color.B, 0]);
		}

		var bytes = payload.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
		return bytes;
	}

	private static void WriteString(List<byte> payload, string value)
	{
		var bytes = Encoding.UTF8.GetBytes(value + "\0");
		payload.AddRange(UInt16((ushort)bytes.Length));
		payload.AddRange(bytes);
	}

	private static byte[] Header(int deviceIndex, uint packetId, int size)
	{
		var header = new byte[16];
		"ORGB"u8.CopyTo(header);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)deviceIndex);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), packetId);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)size);
		return header;
	}

	private static byte[] Reply(int deviceIndex, uint packetId, byte[] body)
	{
		var packet = new byte[16 + body.Length];
		Header(deviceIndex, packetId, body.Length).CopyTo(packet, 0);
		body.CopyTo(packet, 16);
		return packet;
	}

	private static byte[] UInt16(ushort value)
	{
		var bytes = new byte[2];
		BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
		return bytes;
	}

	private static byte[] UInt32(uint value)
	{
		var bytes = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
		return bytes;
	}

	private static async Task ReadExactlyAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken cancellationToken)
	{
		var offset = 0;

		while (offset < buffer.Length)
		{
			var read = await stream.ReadAsync(buffer[offset..], cancellationToken);
			if (read == 0)
			{
				throw new IOException("The client closed the connection.");
			}

			offset += read;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync();
		_listener.Stop();

		lock (_clients)
		{
			foreach (var client in _clients)
			{
				client.Dispose();
			}

			_clients.Clear();
		}

		try
		{
			await _accept;
		}
		catch (OperationCanceledException)
		{
		}

		_stop.Dispose();
	}

	private sealed class Cursor(byte[] data, int offset)
	{
		private int _offset = offset;

		public ushort UInt16()
		{
			var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_offset));
			_offset += 2;
			return value;
		}

		public uint UInt32()
		{
			var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(_offset));
			_offset += 4;
			return value;
		}

		public int Int32() => (int)UInt32();

		public string String()
		{
			var length = UInt16();
			var value = Encoding.UTF8.GetString(data, _offset, length).TrimEnd('\0');
			_offset += length;
			return value;
		}
	}
}

public sealed class FakeDevice(int index, string name, int ledCount, bool supportsBrightness)
{
	public int Index { get; } = index;

	public string Name { get; } = name;

	public string Serial { get; } = $"SN-{index}";

	public uint Type { get; } = 3;

	public int LedCount { get; } = ledCount;

	public bool SupportsBrightness { get; } = supportsBrightness;

	/// <summary>Which mode the server reports as active, which is what a write has to work from.</summary>
	public int ActiveModeIndex { get; set; }

	public List<FakeMode> Modes { get; } =
	[
		new("Direct", ModeCapabilities.HasPerLedColor | ModeCapabilities.HasBrightness, 0, 100),
		new(
			"Rainbow",
			ModeCapabilities.HasSpeed | ModeCapabilities.HasDirectionLeftRight | ModeCapabilities.HasBrightness,
			0,
			100),
	];

	public List<FakeZone> Zones { get; } = [new(0, "Zone 0", ledCount)];

	public List<RgbColor> Colors { get; } = [.. Enumerable.Repeat(new RgbColor(0, 0, 0), ledCount)];
}

public sealed record FakeMode(string Name, ModeCapabilities Flags, uint SpeedMin, uint SpeedMax)
{
	public uint BrightnessMin { get; private set; }

	public uint BrightnessMax { get; private set; } = 100;

	public uint Speed { get; private set; } = 50;

	public uint Brightness { get; private set; } = 100;
}

public sealed record FakeZone(int Index, string Name, int LedCount);

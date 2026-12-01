using System.Buffers.Binary;
using System.Text;

namespace ItaiMarom.OpenRgbPlugin.Protocol;

/// <summary>
/// Cursor over an OpenRGB packet payload. The SDK is little endian and prefixes every string with its
/// length including the terminating zero byte.
/// </summary>
public ref struct PacketReader(ReadOnlySpan<byte> data)
{
	private readonly ReadOnlySpan<byte> _data = data;

	public int Position { get; private set; }

	public int Remaining => _data.Length - Position;

	public byte ReadByte()
	{
		Ensure(1);
		return _data[Position++];
	}

	public ushort ReadUInt16()
	{
		Ensure(2);
		var value = BinaryPrimitives.ReadUInt16LittleEndian(_data[Position..]);
		Position += 2;
		return value;
	}

	public uint ReadUInt32()
	{
		Ensure(4);
		var value = BinaryPrimitives.ReadUInt32LittleEndian(_data[Position..]);
		Position += 4;
		return value;
	}

	public int ReadInt32() => unchecked((int)ReadUInt32());

	public string ReadString()
	{
		var length = ReadUInt16();
		Ensure(length);

		var raw = _data.Slice(Position, length);
		Position += length;

		// The length counts the NUL, which is part of the payload rather than a separator.
		var terminator = raw.IndexOf((byte)0);
		if (terminator >= 0)
		{
			raw = raw[..terminator];
		}

		return Encoding.UTF8.GetString(raw);
	}

	public RgbColor ReadColor()
	{
		Ensure(4);
		var color = new RgbColor(_data[Position], _data[Position + 1], _data[Position + 2]);
		Position += 4;
		return color;
	}

	public void Skip(int count)
	{
		Ensure(count);
		Position += count;
	}

	private void Ensure(int count)
	{
		if (Remaining < count)
		{
			throw new OpenRgbProtocolException("The OpenRGB reply ended before the description did.");
		}
	}
}

/// <summary>Raised when a payload cannot be read as the protocol version it claims.</summary>
public sealed class OpenRgbProtocolException(string message) : Exception(message);

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ItaiMarom.OpenRgbPlugin.Icons;

/// <summary>
/// Minimal PNG encoder for the button swatches. A plugin may not add a drawing dependency for one 128px
/// image, and the only thing needed here is RGBA rows through the zlib the runtime already ships.
/// </summary>
public static class PngWriter
{
	private static readonly uint[] _crcTable = BuildCrcTable();

	public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba)
	{
		if (rgba.Length != width * height * 4)
		{
			throw new ArgumentException("The pixel buffer does not match the image size.", nameof(rgba));
		}

		using var output = new MemoryStream();
		output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

		var header = new byte[13];
		BinaryPrimitives.WriteInt32BigEndian(header, width);
		BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
		header[8] = 8;  // bit depth
		header[9] = 6;  // RGBA
		header[10] = 0; // deflate
		header[11] = 0; // adaptive filtering
		header[12] = 0; // no interlace
		WriteChunk(output, "IHDR", header);

		var raw = new byte[height * ((width * 4) + 1)];
		for (var y = 0; y < height; y++)
		{
			// Filter type 0 (none) per scanline keeps the encoder trivial at these sizes.
			raw[y * ((width * 4) + 1)] = 0;
			rgba.Slice(y * width * 4, width * 4).CopyTo(raw.AsSpan((y * ((width * 4) + 1)) + 1));
		}

		using var compressed = new MemoryStream();
		using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
		{
			zlib.Write(raw);
		}

		WriteChunk(output, "IDAT", compressed.ToArray());
		WriteChunk(output, "IEND", []);

		return output.ToArray();
	}

	private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
	{
		Span<byte> length = stackalloc byte[4];
		BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
		stream.Write(length);

		var typeBytes = Encoding.ASCII.GetBytes(type);
		stream.Write(typeBytes);
		stream.Write(data);

		var crc = Crc32(typeBytes, data);
		Span<byte> crcBytes = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
		stream.Write(crcBytes);
	}

	private static uint Crc32(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
	{
		var crc = 0xFFFFFFFFu;
		crc = Update(crc, first);
		crc = Update(crc, second);
		return crc ^ 0xFFFFFFFFu;
	}

	private static uint Update(uint crc, ReadOnlySpan<byte> data)
	{
		foreach (var value in data)
		{
			crc = _crcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
		}

		return crc;
	}

	private static uint[] BuildCrcTable()
	{
		var table = new uint[256];

		for (uint index = 0; index < 256; index++)
		{
			var value = index;

			for (var bit = 0; bit < 8; bit++)
			{
				value = (value & 1) == 1 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
			}

			table[index] = value;
		}

		return table;
	}
}

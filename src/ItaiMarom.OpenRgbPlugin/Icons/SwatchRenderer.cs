using System.Globalization;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Icons;

/// <summary>
/// Draws the live swatch a colour button shows: a rounded tile with a soft diagonal gradient between the
/// two most representative LED colours, plus a dark rim so it still reads on a light theme.
/// </summary>
public static class SwatchRenderer
{
	public const string MediaType = "image/png";

	private const int _size = 128;
	private const double _cornerRadius = 26d;

	/// <summary>
	/// Encodes the colours into the version string the host compares. A colour change produces a new
	/// version, which is the only thing that makes the host ask for new bytes.
	/// </summary>
	public static string VersionOf(RgbColor first, RgbColor second)
	{
		return string.Create(CultureInfo.InvariantCulture, $"{first.ToHex()}-{second.ToHex()}");
	}

	public static bool TryParseVersion(string version, out RgbColor first, out RgbColor second)
	{
		first = RgbColor.Black;
		second = RgbColor.Black;
		var parts = version.Split('-');

		return parts.Length == 2 && RgbColor.TryParse(parts[0], out first) && RgbColor.TryParse(parts[1], out second);
	}

	public static byte[] Render(RgbColor first, RgbColor second)
	{
		var pixels = new byte[_size * _size * 4];
		var top = Brighten(first, 1.12);
		var bottom = second.IsBlack && first.IsBlack ? new RgbColor(24, 24, 28) : Brighten(second, 0.72);

		for (var y = 0; y < _size; y++)
		{
			var progress = (double)y / (_size - 1);

			for (var x = 0; x < _size; x++)
			{
				// Diagonal shading keeps a two-colour tile from looking like a plain vertical fade.
				var diagonal = ((double)x / (_size - 1) * 0.18) + (progress * 0.82);
				var color = RgbColor.Lerp(top, bottom, diagonal);
				var coverage = Coverage(x, y);
				var offset = ((y * _size) + x) * 4;

				pixels[offset] = color.R;
				pixels[offset + 1] = color.G;
				pixels[offset + 2] = color.B;
				pixels[offset + 3] = (byte)Math.Round(coverage * 255);
			}
		}

		// A one pixel rim reads as a tile edge instead of a floating blob on the button.
		for (var y = 0; y < _size; y++)
		{
			for (var x = 0; x < _size; x++)
			{
				var edge = Math.Min(Math.Min(x, _size - 1 - x), Math.Min(y, _size - 1 - y));

				if (edge > 1 || Coverage(x, y) < 0.5)
				{
					continue;
				}

				var offset = ((y * _size) + x) * 4;
				pixels[offset] = (byte)(pixels[offset] * 0.72);
				pixels[offset + 1] = (byte)(pixels[offset + 1] * 0.72);
				pixels[offset + 2] = (byte)(pixels[offset + 2] * 0.72);
			}
		}

		return PngWriter.Encode(_size, _size, pixels);
	}

	/// <summary>Antialiased coverage of the rounded rectangle at one pixel centre, sampled 3x3.</summary>
	private static double Coverage(int x, int y)
	{
		var hits = 0;

		for (var subY = 0; subY < 3; subY++)
		{
			for (var subX = 0; subX < 3; subX++)
			{
				var px = x + ((subX + 0.5) / 3);
				var py = y + ((subY + 0.5) / 3);

				if (Inside(px, py))
				{
					hits++;
				}
			}
		}

		return hits / 9d;
	}

	private static bool Inside(double x, double y)
	{
		const double max = _size - 1;

		if (x < 0 || y < 0 || x > max || y > max)
		{
			return false;
		}

		var cx = Math.Clamp(x, _cornerRadius, max - _cornerRadius);
		var cy = Math.Clamp(y, _cornerRadius, max - _cornerRadius);
		var dx = x - cx;
		var dy = y - cy;
		return (dx * dx) + (dy * dy) <= _cornerRadius * _cornerRadius;
	}

	private static RgbColor Brighten(RgbColor color, double factor)
	{
		return new RgbColor(
			(byte)Math.Clamp(color.R * factor, 0, 255),
			(byte)Math.Clamp(color.G * factor, 0, 255),
			(byte)Math.Clamp(color.B * factor, 0, 255));
	}
}

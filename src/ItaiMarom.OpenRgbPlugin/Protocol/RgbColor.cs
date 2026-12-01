using System.Globalization;

namespace ItaiMarom.OpenRgbPlugin.Protocol;

/// <summary>
/// A colour as OpenRGB stores it. The SDK sends each colour as four bytes in red, green, blue, unused
/// order, which is why this type carries the layout explicitly instead of relying on a packed record.
/// </summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
	public static readonly RgbColor Black = new(0, 0, 0);

	public bool IsBlack => R == 0 && G == 0 && B == 0;

	/// <summary>Parses <c>#rrggbb</c>, <c>rrggbb</c>, <c>#rgb</c> or <c>rgb(r,g,b)</c>.</summary>
	public static bool TryParse(string? text, out RgbColor color)
	{
		color = Black;

		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}

		var value = text.Trim();

		if (value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
		{
			var parts = value[4..^1].Split(',', StringSplitOptions.TrimEntries);
			if (parts.Length == 3 &&
				byte.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) &&
				byte.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var g) &&
				byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
			{
				color = new RgbColor(r, g, b);
				return true;
			}

			return false;
		}

		if (value.StartsWith('#'))
		{
			value = value[1..];
		}

		if (value.Length == 3)
		{
			if (TryParseHex(value[0], out var r) && TryParseHex(value[1], out var g) && TryParseHex(value[2], out var b))
			{
				color = new RgbColor((byte)(r * 17), (byte)(g * 17), (byte)(b * 17));
				return true;
			}

			return false;
		}

		if (value.Length == 6)
		{
			if (byte.TryParse(value.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
				byte.TryParse(value.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
				byte.TryParse(value.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
			{
				color = new RgbColor(r, g, b);
				return true;
			}
		}

		return false;
	}

	public static RgbColor Parse(string text)
	{
		return TryParse(text, out var color)
			? color
			: throw new FormatException($"'{text}' is not a colour.");
	}

	public string ToHex()
	{
		return string.Create(CultureInfo.InvariantCulture, $"#{R:x2}{G:x2}{B:x2}");
	}

	/// <summary>Linear interpolation, rounding to the nearest step.</summary>
	public static RgbColor Lerp(RgbColor from, RgbColor to, double amount)
	{
		var t = Math.Clamp(amount, 0d, 1d);
		return new RgbColor(
			(byte)Math.Round(from.R + ((to.R - from.R) * t)),
			(byte)Math.Round(from.G + ((to.G - from.G) * t)),
			(byte)Math.Round(from.B + ((to.B - from.B) * t)));
	}

	public override string ToString() => ToHex();

	private static bool TryParseHex(char c, out int value)
	{
		value = c switch
		{
			>= '0' and <= '9' => c - '0',
			>= 'a' and <= 'f' => c - 'a' + 10,
			>= 'A' and <= 'F' => c - 'A' + 10,
			_ => -1,
		};

		return value >= 0;
	}
}

namespace ItaiMarom.OpenRgbPlugin.Protocol;

/// <summary>Mode capability flags, mirrored from the OpenRGB SDK.</summary>
[Flags]
public enum ModeCapabilities : uint
{
	None = 0,
	HasSpeed = 1 << 0,
	HasDirectionLeftRight = 1 << 1,
	HasDirectionUpDown = 1 << 2,
	HasDirectionHorizontalVertical = 1 << 3,
	HasBrightness = 1 << 4,
	HasPerLedColor = 1 << 5,
	HasModeSpecificColor = 1 << 6,
	HasRandomColor = 1 << 7,
	AutomaticSave = 1 << 8,
	ManualSave = 1 << 9,
}

public enum DeviceType
{
	Motherboard,
	Dram,
	Gpu,
	Cooler,
	Ledstrip,
	Keyboard,
	Mouse,
	Mousemat,
	Headset,
	HeadsetStand,
	Gamepad,
	Light,
	Speaker,
	Virtual,
	Unknown,
}

public enum ZoneType
{
	SingleLed,
	Linear,
	Matrix,
}

public sealed record OpenRgbLed(int Index, string Name);

public sealed record OpenRgbSegment(int Index, string Name, ZoneType Type, int Start, int LedCount);

public sealed record OpenRgbZone(
	int Index,
	string Name,
	ZoneType Type,
	int LedCount,
	int LedsMin,
	int LedsMax,
	int MatrixHeight,
	int MatrixWidth,
	IReadOnlyList<OpenRgbSegment> Segments,
	IReadOnlyList<RgbColor> Colors)
{
	public bool IsMatrix => MatrixHeight > 0 && MatrixWidth > 0;

	/// <summary>Index of the first LED of this zone inside the device's own LED list.</summary>
	public int FirstLed { get; init; }

	public IReadOnlyList<RgbColor> ColorsOfSegment(int segmentIndex)
	{
		if (segmentIndex < 0 || segmentIndex >= Segments.Count)
		{
			return [];
		}

		var segment = Segments[segmentIndex];
		var start = Math.Clamp(segment.Start, 0, Colors.Count);
		var length = Math.Clamp(segment.LedCount, 0, Colors.Count - start);
		return [.. Colors.Skip(start).Take(length)];
	}
}

public sealed record OpenRgbMode(
	int Index,
	string Name,
	int Value,
	ModeCapabilities Flags,
	uint SpeedMin,
	uint SpeedMax,
	uint BrightnessMin,
	uint BrightnessMax,
	uint ColorsMin,
	uint ColorsMax,
	uint Speed,
	uint Brightness,
	int Direction,
	int ColorMode,
	IReadOnlyList<RgbColor> Colors)
{
	public bool SupportsSpeed => Flags.HasFlag(ModeCapabilities.HasSpeed);

	public bool SupportsBrightness => Flags.HasFlag(ModeCapabilities.HasBrightness);

	public bool SupportsDirection =>
		Flags.HasFlag(ModeCapabilities.HasDirectionLeftRight) ||
		Flags.HasFlag(ModeCapabilities.HasDirectionUpDown) ||
		Flags.HasFlag(ModeCapabilities.HasDirectionHorizontalVertical);

	public bool SupportsPerLedColor => Flags.HasFlag(ModeCapabilities.HasPerLedColor);

	public bool SupportsModeSpecificColor => Flags.HasFlag(ModeCapabilities.HasModeSpecificColor);

	/// <summary>
	/// The index OpenRGB calls the device's direct mode. Every SDK write of raw LED colours needs it, and
	/// hardware effect modes ignore colour packets, so the plugin switches to it before painting.
	/// </summary>
	public const string DirectModeName = "Direct";
}

public sealed record OpenRgbDevice(
	int Index,
	DeviceType Type,
	string Name,
	string Vendor,
	string Description,
	string Version,
	string Serial,
	string Location,
	int ActiveModeIndex,
	IReadOnlyList<OpenRgbMode> Modes,
	IReadOnlyList<OpenRgbZone> Zones,
	IReadOnlyList<OpenRgbLed> Leds,
	IReadOnlyList<RgbColor> Colors)
{
	public OpenRgbMode? ActiveMode =>
		ActiveModeIndex >= 0 && ActiveModeIndex < Modes.Count ? Modes[ActiveModeIndex] : null;

	public int DirectModeIndex =>
		Modes.Count == 0 ? -1 : Modes.ToList().FindIndex(mode => mode.Name == OpenRgbMode.DirectModeName);

	/// <summary>The mode that shows raw LED colours, or null when the device has none.</summary>
	public OpenRgbMode? DirectMode
	{
		get
		{
			var index = DirectModeIndex;
			return index >= 0 && index < Modes.Count ? Modes[index] : null;
		}
	}

	public bool HasLitLed => Colors.Any(color => !color.IsBlack);

	public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"Device {Index}" : Name;

	public RgbColor PrimaryColor
	{
		get
		{
			if (Colors.Count == 0)
			{
				return RgbColor.Black;
			}

			// The brightest LED reads better on a button than the first one, which is often black.
			var brightest = Colors[0];
			var best = brightest.R + brightest.G + brightest.B;

			foreach (var color in Colors)
			{
				var sum = color.R + color.G + color.B;
				if (sum > best)
				{
					best = sum;
					brightest = color;
				}
			}

			return brightest;
		}
	}

	public RgbColor ColorOfZone(int zoneIndex)
	{
		if (zoneIndex < 0 || zoneIndex >= Zones.Count)
		{
			return PrimaryColor;
		}

		var zone = Zones[zoneIndex];
		if (zone.Colors.Count == 0)
		{
			return PrimaryColor;
		}

		var brightest = zone.Colors[0];
		var best = brightest.R + brightest.G + brightest.B;

		foreach (var color in zone.Colors)
		{
			var sum = color.R + color.G + color.B;
			if (sum > best)
			{
				best = sum;
				brightest = color;
			}
		}

		return brightest;
	}
}

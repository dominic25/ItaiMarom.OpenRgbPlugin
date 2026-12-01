using System.Globalization;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Lighting;

/// <summary>What an action applies to.</summary>
public enum TargetScope
{
	All,
	Device,
	Zone,
	Segment,
}

/// <summary>
/// A contiguous run of LEDs inside one device. A whole device, a zone and a segment all reduce to this,
/// so the write path is one method instead of four.
/// </summary>
public sealed record LedWindow(
	OpenRgbConnection Connection,
	OpenRgbDevice Device,
	int FirstLed,
	int LedCount,
	int? ZoneIndex,
	int? SegmentIndex)
{
	public bool IsWholeDevice => FirstLed == 0 && LedCount == Device.Colors.Count && ZoneIndex is null && SegmentIndex is null;

	public string Key => string.Create(
		CultureInfo.InvariantCulture,
		$"{Connection.Endpoint.Alias}:{Device.Index}:{(ZoneIndex.HasValue ? ZoneIndex.Value : "-")}:{(SegmentIndex.HasValue ? SegmentIndex.Value : "-")}");

	public IReadOnlyList<RgbColor> CurrentColors()
	{
		var colors = Device.Colors;
		var start = Math.Clamp(FirstLed, 0, colors.Count);
		var length = Math.Clamp(LedCount, 0, colors.Count - start);
		return [.. colors.Skip(start).Take(length)];
	}
}

using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Icons;
using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// Turns the colours a button is showing into an image. The version string carries them, so the host only
/// asks for new bytes when the LEDs actually changed.
/// </summary>
public static class SwatchIcon
{
	public static ActionIconSnapshot? Snapshot(IReadOnlyList<LedWindow> windows)
	{
		if (windows.Count == 0)
		{
			return null;
		}

		var colors = windows
			.SelectMany(window => window.CurrentColors())
			.OrderByDescending(color => color.R + color.G + color.B)
			.ToList();

		if (colors.Count == 0)
		{
			return null;
		}

		var first = colors[0];
		var second = colors.FirstOrDefault(color => color != first);

		return new ActionIconSnapshot
		{
			Version = SwatchRenderer.VersionOf(first, second),
			MediaType = SwatchRenderer.MediaType,
		};
	}

	public static ActionIconContent? Content(string version)
	{
		return SwatchRenderer.TryParseVersion(version, out var first, out var second)
			? new ActionIconContent(SwatchRenderer.Render(first, second), SwatchRenderer.MediaType)
			: null;
	}

	/// <summary>Whether any LED the windows cover is lit, which is what the on/off state reports.</summary>
	public static bool IsLit(IReadOnlyList<LedWindow> windows)
	{
		return windows.SelectMany(window => window.CurrentColors()).Any(color => !color.IsBlack);
	}
}

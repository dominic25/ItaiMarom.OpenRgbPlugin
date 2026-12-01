namespace ItaiMarom.OpenRgbPlugin.Protocol;

/// <summary>An OpenRGB server-side plugin, as the SDK lists it.</summary>
/// <param name="Index">The id a plugin-specific packet has to carry in its device field.</param>
/// <param name="SdkVersion">The plugin's own protocol version; the effects plugin prefixes its replies when above 1.</param>
public sealed record OpenRgbPluginInfo(int Index, string Name, string Description, string Version, int SdkVersion);

/// <summary>
/// The OpenRGB Effects Plugin's own control protocol, carried inside a plugin-specific packet: one uint
/// naming the command, then the effect name as an SDK string. The plugin owns the LEDs while an effect
/// runs, so a colour write only sticks once the effect is stopped.
/// </summary>
public static class EffectsProtocol
{
	public const string PluginName = "OpenRGB Effects Plugin";

	public const uint RequestEffectList = 0;
	public const uint StartEffect = 20;
	public const uint StopEffect = 21;

	/// <summary>The prefix a reply carries when the plugin's SDK version is above 1.</summary>
	public const int SdkVersion2ReplyPrefix = 4;
}

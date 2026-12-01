using System.Globalization;
using MacroDeck.Localization;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// Parameter names are stored in every button, so they live here once and never change. Reading them is
/// also centralised because the host hands numbers back as numbers only when it feels like it.
/// </summary>
public static class OpenRgbParameters
{
	public const string Server = "server";
	public const string Scope = "scope";
	public const string Device = "device";
	public const string Zone = "zone";
	public const string Segment = "segment";
	public const string Profile = "profile";
	public const string Profiles = "profiles";
	public const string ProfileName = "profileName";
	public const string Color = "color";
	public const string Fade = "fade";
	public const string Mode = "mode";
	public const string Brightness = "brightness";
	public const string Speed = "speed";
	public const string Direction = "direction";
	public const string Duration = "duration";
	public const string Pulses = "pulses";

	public const string ScopeAll = "all";
	public const string ScopeDevice = "device";
	public const string ScopeZone = "zone";
	public const string ScopeSegment = "segment";

	public static string? Text(IReadOnlyDictionary<string, object> parameters, string name)
	{
		return parameters.TryGetValue(name, out var value) ? value?.ToString() : null;
	}

	public static int? Number(IReadOnlyDictionary<string, object> parameters, string name)
	{
		if (!parameters.TryGetValue(name, out var value) || value is null)
		{
			return null;
		}

		return value switch
		{
			int number => number,
			long number => (int)number,
			double number => (int)Math.Round(number),
			float number => (int)Math.Round(number),
			decimal number => (int)Math.Round(number),
			string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
			string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => (int)Math.Round(parsed),
			_ => null,
		};
	}

	public static int NumberOrDefault(IReadOnlyDictionary<string, object> parameters, string name, int fallback)
	{
		return Number(parameters, name) ?? fallback;
	}

	public static bool? Flag(IReadOnlyDictionary<string, object> parameters, string name)
	{
		if (!parameters.TryGetValue(name, out var value) || value is null)
		{
			return null;
		}

		return value switch
		{
			bool flag => flag,
			string text when bool.TryParse(text, out var parsed) => parsed,
			_ => null,
		};
	}

	public static TimeSpan Milliseconds(IReadOnlyDictionary<string, object> parameters, string name, int fallback)
	{
		return TimeSpan.FromMilliseconds(Number(parameters, name) ?? fallback);
	}

	public static TargetScope ParseScope(IReadOnlyDictionary<string, object> parameters)
	{
		return Text(parameters, Scope) switch
		{
			ScopeDevice => TargetScope.Device,
			ScopeZone => TargetScope.Zone,
			ScopeSegment => TargetScope.Segment,
			_ => TargetScope.All,
		};
	}

	/// <summary>
	/// The device parameter holds <c>alias:index</c>, because a bare index means nothing once a second
	/// server is configured.
	/// </summary>
	public static DeviceInfo? FindDevice(OpenRgbConnectionManager connections, IReadOnlyDictionary<string, object> parameters)
	{
		var key = Text(parameters, Device);
		return string.IsNullOrWhiteSpace(key) ? null : connections.FindDeviceByKey(key);
	}

	public static string? ServerAlias(IReadOnlyDictionary<string, object> parameters)
	{
		var alias = Text(parameters, Server);
		return string.IsNullOrWhiteSpace(alias) ? null : alias;
	}

	public static RgbColor? ParseColor(IReadOnlyDictionary<string, object> parameters, string name)
	{
		var text = Text(parameters, name);
		return RgbColor.TryParse(text, out var color) ? color : null;
	}

	/// <summary>
	/// Provider callbacks hand string keys to nullable values while an execution context does not; the
	/// annotation is erased at run time, so one cast per provider call keeps a single helper set.
	/// </summary>
	public static IReadOnlyDictionary<string, object> Strict(IReadOnlyDictionary<string, object?> parameters)
	{
		return (IReadOnlyDictionary<string, object>)(object)parameters;
	}

	public static ActionResult Failed(string code, LocalizedText message) => ActionResult.Failed(code, message);

	public static ActionResult FromOutcome(LightingOutcome outcome)
	{
		return outcome.Succeeded
			? ActionResult.Success()
			: ActionResult.Failed(ActionErrorCodes.NotConnected, outcome.Error ?? string.Empty);
	}
}

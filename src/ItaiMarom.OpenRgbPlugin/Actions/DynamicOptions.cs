using System.Globalization;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// Serves the device, zone, segment, mode and profile pickers. They are answered from the state the
/// connection manager already holds, which is what keeps the action editor responsive while OpenRGB is
/// slow or offline: an empty list is an honest answer, a probe is not affordable here.
/// </summary>
public static class DynamicOptions
{
	public const string Server = "server";
	public const string Device = "device";
	public const string Zone = "zone";
	public const string Segment = "segment";
	public const string Mode = "mode";
	public const string Profile = "profile";
	public const string Profiles = "profiles";
	public const string ProfileName = "profileName";

	public static DynamicOptionsResult For(string parameterName, IReadOnlyDictionary<string, object> parameters, OpenRgbConnectionManager connections)
	{
		return parameterName switch
		{
			Server => Servers(connections),
			Device => Devices(connections, parameters),
			Zone => Zones(connections, parameters),
			Segment => Segments(connections, parameters),
			Mode => Modes(connections, parameters),
			Profile or Profiles or ProfileName => ProfilesOf(connections, parameters),
			_ => new DynamicOptionsResult { Options = [] },
		};
	}

	private static DynamicOptionsResult Servers(OpenRgbConnectionManager connections)
	{
		var options = connections.Endpoints
			.Select(endpoint => new ActionParameterOption
			{
				Value = endpoint.Alias,
				Label = $"{endpoint.Alias} ({endpoint.Address})",
			})
			.ToList();

		return new DynamicOptionsResult { Options = options };
	}

	private static DynamicOptionsResult Devices(OpenRgbConnectionManager connections, IReadOnlyDictionary<string, object> parameters)
	{
		var alias = OpenRgbParameters.ServerAlias(parameters);
		var connection = connections.Resolve(alias);
		var options = new List<ActionParameterOption>();

		if (connection is null)
		{
			return new DynamicOptionsResult { Options = options };
		}

		// The server name only helps when there is more than one; otherwise it is noise on every row.
		var qualified = connections.Endpoints.Count > 1;

		foreach (var device in connection.Devices)
		{
			options.Add(new ActionParameterOption
			{
				Value = DeviceKey(connection, device.Index),
				Label = qualified ? $"{device.DisplayName} [{connection.Endpoint.Alias}]" : device.DisplayName,
			});
		}

		return new DynamicOptionsResult { Options = options, CacheSeconds = 5 };
	}

	private static DynamicOptionsResult Zones(OpenRgbConnectionManager connections, IReadOnlyDictionary<string, object> parameters)
	{
		var device = OpenRgbParameters.FindDevice(connections, parameters);
		var options = new List<ActionParameterOption>();

		if (device is null)
		{
			return new DynamicOptionsResult { Options = options };
		}

		foreach (var zone in device.Device.Zones)
		{
			options.Add(new ActionParameterOption
			{
				Value = zone.Index.ToString(CultureInfo.InvariantCulture),
				Label = $"{zone.Name} ({zone.LedCount} LED)",
			});
		}

		return new DynamicOptionsResult { Options = options, CacheSeconds = 5 };
	}

	private static DynamicOptionsResult Segments(OpenRgbConnectionManager connections, IReadOnlyDictionary<string, object> parameters)
	{
		var device = OpenRgbParameters.FindDevice(connections, parameters);
		var zoneIndex = OpenRgbParameters.NumberOrDefault(parameters, OpenRgbParameters.Zone, -1);
		var options = new List<ActionParameterOption>();

		if (device is null || zoneIndex < 0 || zoneIndex >= device.Device.Zones.Count)
		{
			return new DynamicOptionsResult { Options = options };
		}

		foreach (var segment in device.Device.Zones[zoneIndex].Segments)
		{
			options.Add(new ActionParameterOption
			{
				Value = segment.Index.ToString(CultureInfo.InvariantCulture),
				Label = $"{segment.Name} ({segment.LedCount} LED)",
			});
		}

		return new DynamicOptionsResult { Options = options, CacheSeconds = 5 };
	}

	private static DynamicOptionsResult Modes(OpenRgbConnectionManager connections, IReadOnlyDictionary<string, object> parameters)
	{
		var device = OpenRgbParameters.FindDevice(connections, parameters);
		var options = new List<ActionParameterOption>();

		if (device is null)
		{
			return new DynamicOptionsResult { Options = options };
		}

		foreach (var mode in device.Device.Modes)
		{
			options.Add(new ActionParameterOption
			{
				Value = mode.Index.ToString(CultureInfo.InvariantCulture),
				Label = mode.Name,
			});
		}

		return new DynamicOptionsResult { Options = options, CacheSeconds = 5 };
	}

	private static DynamicOptionsResult ProfilesOf(OpenRgbConnectionManager connections, IReadOnlyDictionary<string, object> parameters)
	{
		var alias = OpenRgbParameters.ServerAlias(parameters);
		var connection = connections.Resolve(alias);

		var options = (connection?.Profiles ?? [])
			.Select(profile => new ActionParameterOption { Value = profile, Label = profile })
			.ToList();

		return new DynamicOptionsResult { Options = options, AllowsCustomValue = true, CacheSeconds = 5 };
	}

	private static string DeviceKey(OpenRgbConnection connection, int deviceIndex)
	{
		return $"{connection.Endpoint.Alias}:{deviceIndex}";
	}
}

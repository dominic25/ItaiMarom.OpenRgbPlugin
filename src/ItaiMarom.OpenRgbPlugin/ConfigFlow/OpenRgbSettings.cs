using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.ConfigFlow;

/// <summary>The keys one configured server entry stores. They are read back in the integration.</summary>
public static class OpenRgbSettings
{
	public const string HostKey = "host";
	public const string PortKey = "port";
	public const string AliasKey = "alias";
	public const string AutoConnectKey = "autoConnect";

	public const string DefaultHost = "127.0.0.1";
	public const string DefaultAlias = "local";

	/// <summary>
	/// Turns one entry's values into an endpoint. Unreadable values fall back to the local server rather
	/// than failing the entry, so an older configuration keeps working.
	/// </summary>
	public static ServerEndpoint CreateEndpoint(string? alias, string? host, string? port, string? autoConnect)
	{
		var resolvedHost = string.IsNullOrWhiteSpace(host) ? DefaultHost : host.Trim();

		return new ServerEndpoint(
			string.IsNullOrWhiteSpace(alias) ? resolvedHost : alias.Trim(),
			resolvedHost,
			int.TryParse(port, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) &&
				parsed is > 0 and <= 65535
					? parsed
					: OpenRgbProtocol.DefaultPort,
			!bool.TryParse(autoConnect, out var flag) || flag);
	}
}

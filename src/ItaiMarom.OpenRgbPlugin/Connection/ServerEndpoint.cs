using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Connection;

/// <summary>One OpenRGB SDK server the plugin talks to, as the user configured it.</summary>
public sealed record ServerEndpoint(string Alias, string Host, int Port, bool AutoConnect)
{
	public static ServerEndpoint Local { get; } = new("local", "127.0.0.1", OpenRgbProtocol.DefaultPort, true);

	public string Address => $"{Host}:{Port}";

	public string DisplayName => $"{Alias} ({Address})";

	/// <summary>Reads the endpoint list a config entry carries, falling back to a local server.</summary>
	public static IReadOnlyList<ServerEndpoint> ParseList(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return [Local];
		}

		try
		{
			var endpoints = System.Text.Json.JsonSerializer.Deserialize<List<ServerEndpoint>>(json);
			if (endpoints is null)
			{
				return [Local];
			}

			var cleaned = endpoints
				.Where(endpoint => !string.IsNullOrWhiteSpace(endpoint.Host))
				.Select(endpoint => endpoint with
				{
					Alias = string.IsNullOrWhiteSpace(endpoint.Alias) ? endpoint.Host : endpoint.Alias.Trim(),
					Host = endpoint.Host.Trim(),
					Port = endpoint.Port is > 0 and <= 65535 ? endpoint.Port : OpenRgbProtocol.DefaultPort,
				})
				.ToList();

			return cleaned.Count == 0 ? [Local] : cleaned;
		}
		catch (System.Text.Json.JsonException)
		{
			return [Local];
		}
	}
}

using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Connection;

/// <summary>A device together with the server it came from, which is what every action and provider needs.</summary>
public sealed record DeviceInfo(string ServerAlias, string ServerAddress, OpenRgbDevice Device)
{
	public string Key => $"{ServerAlias}:{Device.Index}";

	public string Label => $"{Device.DisplayName} [{ServerAlias}]";
}

/// <summary>
/// Owns every configured server connection. It is the one place that knows which servers exist, which of
/// them are reachable, and what they report, so actions, variables and providers all read from here.
/// </summary>
public sealed class OpenRgbConnectionManager(ILogger logger) : IAsyncDisposable
{
	private readonly ILogger _logger = logger.ForContext<OpenRgbConnectionManager>();
	private readonly List<OpenRgbConnection> _connections = [];
	private readonly Lock _sync = new();

	private IReadOnlyList<ServerEndpoint> _endpoints = [];
	private bool _started;

	public event EventHandler? Changed;

	public IReadOnlyList<ServerEndpoint> Endpoints
	{
		get
		{
			lock (_sync)
			{
				return _endpoints;
			}
		}
	}

	public IReadOnlyList<OpenRgbConnection> Connections
	{
		get
		{
			lock (_sync)
			{
				return [.. _connections];
			}
		}
	}

	public bool IsConnected => Connections.Any(connection => connection.IsConnected);

	public int DeviceCount => Connections.Where(connection => connection.IsConnected).Sum(connection => connection.Devices.Count);

	/// <summary>The profile reported by the first connected server, which is what the variable exposes.</summary>
	public string? ActiveProfile =>
		Connections.FirstOrDefault(connection => connection.IsConnected)?.ActiveProfile;

	public IReadOnlyList<DeviceInfo> Devices => [.. Connections
		.Where(connection => connection.IsConnected)
		.SelectMany(connection => connection.Devices.Select(device => new DeviceInfo(connection.Endpoint.Alias, connection.Endpoint.Address, device)))];

	public IReadOnlyList<string> Profiles => [.. Connections
		.Where(connection => connection.IsConnected)
		.SelectMany(connection => connection.Profiles)
		.Distinct(StringComparer.OrdinalIgnoreCase)];

	public string? FirstError => Connections.FirstOrDefault(connection => !connection.IsConnected)?.LastError;

	/// <summary>Raised after a profile was loaded through this plugin, so the event can carry its name.</summary>
	public event EventHandler<(string Alias, string Profile)>? ProfileLoaded;

	public async Task LoadProfileAsync(string? alias, string profileName, CancellationToken cancellationToken)
	{
		var connection = Resolve(alias)
			?? throw new OpenRgbConnectionException("No OpenRGB server is configured.");

		await connection.LoadProfileAsync(profileName, cancellationToken).ConfigureAwait(false);
		ProfileLoaded?.Invoke(this, (connection.Endpoint.Alias, profileName));
	}

	/// <summary>
	/// Applies a configuration. A server whose address did not change keeps its socket and its device list,
	/// so a settings edit does not blink every light on the machine.
	/// </summary>
	public async Task ConfigureAsync(IReadOnlyList<ServerEndpoint> endpoints, CancellationToken cancellationToken)
	{
		List<OpenRgbConnection> added;
		List<OpenRgbConnection> removed = [];

		lock (_sync)
		{
			var kept = new List<OpenRgbConnection>(endpoints.Count);

			foreach (var endpoint in endpoints)
			{
				var existing = _connections.FirstOrDefault(connection => connection.Endpoint.Alias == endpoint.Alias);

				if (existing is not null && existing.Endpoint == endpoint)
				{
					kept.Add(existing);
					continue;
				}

				if (existing is not null)
				{
					removed.Add(existing);
				}

				var connection = new OpenRgbConnection(endpoint, _logger);
				connection.Changed += OnConnectionChanged;
				kept.Add(connection);
			}

			removed.AddRange(_connections.Where(connection => !kept.Contains(connection)));
			_connections.Clear();
			_connections.AddRange(kept);
			_endpoints = endpoints;
			added = kept;
		}

		foreach (var connection in removed)
		{
			connection.Changed -= OnConnectionChanged;
			await connection.StopAsync().ConfigureAwait(false);
			connection.Dispose();
		}

		foreach (var connection in added)
		{
			connection.Start();
		}

		_started = true;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public async Task RefreshAsync(CancellationToken cancellationToken)
	{
		foreach (var connection in Connections.Where(connection => connection.IsConnected))
		{
			await connection.InitializeAsync(cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>The server an action targets, or the first connected one when the parameter names none.</summary>
	public OpenRgbConnection? Resolve(string? alias)
	{
		var connections = Connections;

		if (!string.IsNullOrWhiteSpace(alias))
		{
			return connections.FirstOrDefault(connection =>
				string.Equals(connection.Endpoint.Alias, alias, StringComparison.OrdinalIgnoreCase));
		}

		if (connections.Count == 0)
		{
			return null;
		}

		return connections.FirstOrDefault(connection => connection.IsConnected) ?? connections[0];
	}

	public DeviceInfo? FindDevice(string? alias, int deviceIndex)
	{
		var connection = Resolve(alias);
		var device = connection?.FindDevice(deviceIndex);
		return device is null || connection is null
			? null
			: new DeviceInfo(connection.Endpoint.Alias, connection.Endpoint.Address, device);
	}

	public DeviceInfo? FindDeviceByKey(string key)
	{
		var parts = key.Split(':');
		return parts.Length != 2 || !int.TryParse(parts[1], out var index)
			? null
			: FindDevice(parts[0], index);
	}

	private void OnConnectionChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

	public async ValueTask DisposeAsync()
	{
		List<OpenRgbConnection> connections;

		lock (_sync)
		{
			connections = [.. _connections];
			_connections.Clear();
		}

		foreach (var connection in connections)
		{
			connection.Changed -= OnConnectionChanged;
			await connection.StopAsync().ConfigureAwait(false);
			connection.Dispose();
		}

		_started = false;
		_ = _started;
	}
}

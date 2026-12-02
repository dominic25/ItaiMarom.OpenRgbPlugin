using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Connection;

/// <summary>
/// Keeps one server connected and its device list current. The loop pings on an interval so a server that
/// dies while nothing is being pressed is noticed within seconds instead of on the next button press.
/// </summary>
public sealed class OpenRgbConnection : IDisposable
{
	private static readonly TimeSpan _reconnectBase = TimeSpan.FromSeconds(1);
	private static readonly TimeSpan _reconnectMax = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan _pingInterval = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(3);

	private readonly ILogger _logger;
	private readonly CancellationTokenSource _stop = new();
	private readonly SemaphoreSlim _refresh = new(1, 1);

	private Task? _loop;
	private TimeSpan _reconnectDelay = _reconnectBase;
	private bool _refreshRequested;

	public OpenRgbConnection(ServerEndpoint endpoint, ILogger logger)
	{
		Endpoint = endpoint;
		_logger = logger.ForContext<OpenRgbConnection>();
		Client = new OpenRgbClient(endpoint.Host, endpoint.Port, "Macro Deck", _timeout, logger);
		Client.DeviceListUpdated += OnDeviceListUpdated;
		Client.ActiveProfileChanged += OnActiveProfileChanged;
	}

	public ServerEndpoint Endpoint { get; }

	public OpenRgbClient Client { get; }

	public bool IsConnected => Client.IsConnected;

	/// <summary>The last failure, kept so the issue card can say why the server is unreachable.</summary>
	public string? LastError { get; private set; }

	public bool ProtocolSupportsBrightness =>
		IsConnected && Client.ProtocolVersion >= OpenRgbProtocol.MinimumProtocolVersionForBrightness;

	public IReadOnlyList<OpenRgbDevice> Devices { get; private set; } = [];

	public IReadOnlyList<string> Profiles { get; private set; } = [];

	public string? ActiveProfile { get; private set; }

	public event EventHandler? Changed;

	public void Start()
	{
		_loop ??= Task.Run(() => RunAsync(_stop.Token));
	}

	public async Task StopAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(false);

		if (_loop is not null)
		{
			try
			{
				await _loop.ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}
		}

		Client.Dispose();
	}

	/// <summary>Asks the loop to re-read the device list on its next tick.</summary>
	public void RequestRefresh() => _refreshRequested = true;

	/// <summary>
	/// Creates the client and reads everything the plugin reports on. Safe to call again: an existing
	/// connection keeps its socket unless the address changed, which is what a configuration edit means.
	/// </summary>
	public async Task InitializeAsync(CancellationToken cancellationToken)
	{
		await RefreshAsync(cancellationToken).ConfigureAwait(false);
	}

	public OpenRgbDevice? FindDevice(int deviceIndex)
	{
		return Devices.FirstOrDefault(device => device.Index == deviceIndex);
	}

	/// <summary>
	/// Records colours the plugin just wrote, so icons, blackout detection and fades see them without a
	/// round trip. The server never pushes LED colours back, so this cache is the only fresh copy.
	/// </summary>
	public void ApplyLocalColors(int deviceIndex, IReadOnlyList<RgbColor> colors)
	{
		var list = Devices.ToList();
		var index = list.FindIndex(device => device.Index == deviceIndex);

		if (index < 0 || list[index].Colors.Count == colors.Count && list[index].Colors.SequenceEqual(colors))
		{
			return;
		}

		var device = list[index] with { Colors = [.. colors] };
		var zones = device.Zones
			.Select(zone =>
			{
				var start = Math.Clamp(zone.FirstLed, 0, device.Colors.Count);
				var length = Math.Clamp(zone.LedCount, 0, device.Colors.Count - start);
				return zone with { Colors = [.. device.Colors.Skip(start).Take(length)] };
			})
			.ToList();

		list[index] = device with { Zones = zones };
		Devices = list;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Records a mode the plugin just activated, so the mode name and its parameters stay true.</summary>
	public void ApplyLocalMode(int deviceIndex, int modeIndex)
	{
		var list = Devices.ToList();
		var index = list.FindIndex(device => device.Index == deviceIndex);

		if (index < 0 || list[index].ActiveModeIndex == modeIndex)
		{
			return;
		}

		list[index] = list[index] with { ActiveModeIndex = modeIndex };
		Devices = list;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>
	/// The profile the server says is showing, read rather than remembered. The cached value is fine for a
	/// label; it is not good enough to decide what to put back after a profile switch, because the cache
	/// only moves when a refresh happens to run.
	/// </summary>
	public async Task<string?> ReadActiveProfileAsync(CancellationToken cancellationToken)
	{
		try
		{
			var active = await Client.GetActiveProfileAsync(cancellationToken).ConfigureAwait(false);

			if (!string.IsNullOrWhiteSpace(active))
			{
				ActiveProfile = active;
				return active;
			}
		}
		catch (OpenRgbConnectionException exception)
		{
			_logger.Debug("Reading the active profile failed: {Reason}", exception.Message);
		}

		return ActiveProfile;
	}

	public async Task LoadProfileAsync(string profileName, CancellationToken cancellationToken)
	{
		await Client.LoadProfileAsync(profileName, cancellationToken).ConfigureAwait(false);
		ActiveProfile = profileName;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public async Task SaveProfileAsync(string profileName, CancellationToken cancellationToken)
	{
		await Client.SaveProfileAsync(profileName, cancellationToken).ConfigureAwait(false);
		await RefreshProfilesAsync(cancellationToken).ConfigureAwait(false);
	}

	public async Task RescanAsync(CancellationToken cancellationToken)
	{
		await Client.RescanDevicesAsync(cancellationToken).ConfigureAwait(false);

		// The server answers a rescan with a device list update, but it is not guaranteed to, so re-read.
		await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
		await RefreshDevicesAsync(cancellationToken).ConfigureAwait(false);
	}

	private async Task RunAsync(CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{
			try
			{
				if (!IsConnected)
				{
					await TryConnectAsync(cancellationToken).ConfigureAwait(false);
				}
				else if (_refreshRequested)
				{
					_refreshRequested = false;
					await RefreshDevicesAsync(cancellationToken).ConfigureAwait(false);
				}
				else
				{
					// A ping doubles as the liveness check for a server that went away while idle.
					await Client.GetControllerCountAsync(cancellationToken).ConfigureAwait(false);
				}

				Client.FlushPushes();
				await Task.Delay(_pingInterval, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				return;
			}
			catch (Exception exception) when (exception is OpenRgbConnectionException or OpenRgbProtocolException or IOException)
			{
				SetDisconnected(exception.Message);
				Client.FlushPushes();

				try
				{
					await Task.Delay(_reconnectDelay, cancellationToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					return;
				}

				_reconnectDelay = TimeSpan.FromSeconds(Math.Min(_reconnectDelay.TotalSeconds * 2, _reconnectMax.TotalSeconds));
			}
		}
	}

	private async Task TryConnectAsync(CancellationToken cancellationToken)
	{
		try
		{
			await Client.ConnectAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (OpenRgbConnectionException exception)
		{
			if (LastError != exception.Message)
			{
				_logger.Warning("OpenRGB {Alias} at {Address} is unreachable: {Reason}", Endpoint.Alias, Endpoint.Address, exception.Message);
			}

			LastError = exception.Message;
			return;
		}

		_reconnectDelay = _reconnectBase;
		LastError = null;

		_logger.Information(
			"Connected to OpenRGB {Alias} at {Address} on protocol {ProtocolVersion}.",
			Endpoint.Alias,
			Endpoint.Address,
			Client.ProtocolVersion);

		await RefreshAsync(cancellationToken).ConfigureAwait(false);
	}

	private async Task RefreshAsync(CancellationToken cancellationToken)
	{
		await RefreshDevicesAsync(cancellationToken).ConfigureAwait(false);
		await RefreshProfilesAsync(cancellationToken).ConfigureAwait(false);
		Changed?.Invoke(this, EventArgs.Empty);
	}

	private async Task RefreshDevicesAsync(CancellationToken cancellationToken)
	{
		if (!IsConnected || !await _refresh.WaitAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false))
		{
			return;
		}

		try
		{
			var devices = await Client.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
			var activeProfile = await Client.GetActiveProfileAsync(cancellationToken).ConfigureAwait(false);

			if (activeProfile is not null)
			{
				ActiveProfile = activeProfile;
			}

			var changed = devices.Count != Devices.Count || !devices.SequenceEqual(Devices);
			Devices = devices;

			_logger.Information(
				"OpenRGB {Alias} reported {DeviceCount} device(s).",
				Endpoint.Alias,
				devices.Count);

			if (changed)
			{
				Changed?.Invoke(this, EventArgs.Empty);
			}
		}
		catch (OpenRgbConnectionException)
		{
			SetDisconnected("The device list could not be read.");
			throw;
		}
		finally
		{
			_refresh.Release();
		}
	}

	private async Task RefreshProfilesAsync(CancellationToken cancellationToken)
	{
		try
		{
			Profiles = await Client.GetProfilesAsync(cancellationToken).ConfigureAwait(false);
			Changed?.Invoke(this, EventArgs.Empty);
		}
		catch (OpenRgbConnectionException)
		{
			// Profiles are a convenience; a server without the packet still works for colours and modes.
			Profiles = [];
		}
	}

	private void SetDisconnected(string reason)
	{
		var wasConnected = IsConnected;

		if (wasConnected)
		{
			_logger.Warning("Lost the OpenRGB connection to {Alias}: {Reason}", Endpoint.Alias, reason);
		}

		LastError = reason;
		Devices = [];
		Client.Disconnect();
		Changed?.Invoke(this, EventArgs.Empty);
	}

	private void OnDeviceListUpdated(object? sender, EventArgs e) => _refreshRequested = true;

	private void OnActiveProfileChanged(object? sender, string profile)
	{
		ActiveProfile = profile;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void Dispose()
	{
		Client.DeviceListUpdated -= OnDeviceListUpdated;
		Client.ActiveProfileChanged -= OnActiveProfileChanged;
		_stop.Cancel();
		_stop.Dispose();
		Client.Dispose();
		_refresh.Dispose();
	}
}

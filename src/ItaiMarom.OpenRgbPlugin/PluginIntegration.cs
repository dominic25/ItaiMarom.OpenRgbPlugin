using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Sdk.Events;
using MacroDeck.Sdk.Issues;
using MacroDeck.Sdk.Variables;
using ItaiMarom.OpenRgbPlugin.Actions;
using ItaiMarom.OpenRgbPlugin.Ambient;
using ItaiMarom.OpenRgbPlugin.ConfigFlow;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin;

/// <summary>
/// The plugin's one integration: it owns the actions, the variables, the events, the setup flow and the
/// issue cards. Everything stateful lives in the connection manager and the lighting service, so this
/// class stays a thin translation between the host and those two.
/// </summary>
public sealed class PluginIntegration : IPluginIntegration,
	IConfigFlowProvider,
	IVariableProvider,
	IEventProvider,
	IIntegrationIssueProvider
{
	private const string ConnectedVariable = "connected";
	private const string DeviceCountVariable = "device-count";
	private const string ActiveProfileVariable = "active-profile";
	private const string LightsOnVariable = "lights-on";
	private const string BrightnessVariable = "brightness";
	private const string SpeedVariable = "speed";
	private const string AmbientColorVariable = "ambient-color";

	private const string OfflineIssue = "openrgb-offline";
	private const string OverriddenIssue = "openrgb-effect-override";
	private const string ProtocolIssue = "openrgb-protocol";

	private readonly OpenRgbConnectionManager _connections;
	private readonly LightingService _lighting;
	private readonly VariableThrottle _throttle;
	private readonly AmbientSyncService _ambient;
	private readonly Effects.EffectsService _effects;
	private readonly ILogger _logger;
	private readonly Dictionary<string, bool> _connected = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, int> _deviceCounts = new(StringComparer.OrdinalIgnoreCase);

	private IIntegrationContext? _context;
	private bool _subscribed;
	private string? _lastProfile;

	public PluginIntegration(
		OpenRgbConnectionManager connections,
		LightingService lighting,
		VariableThrottle throttle,
		AmbientSyncService ambient,
		Effects.EffectsService effects,
		ILogger logger)
	{
		_connections = connections;
		_lighting = lighting;
		_throttle = throttle;
		_ambient = ambient;
		_effects = effects;
		_logger = logger.ForContext<PluginIntegration>();

		Actions =
		[
			new LoadProfileAction(connections),
			new CycleProfilesAction(connections),
			new SaveProfileAction(connections),
			new ToggleLightsAction(connections, lighting),
			new SetColorAction(connections, lighting),
			new SetModeAction(connections, lighting),
			new FlashAlertAction(connections, lighting),
			new RescanDevicesAction(connections),
			new StartAmbientAction(connections, ambient),
			new StopAmbientAction(connections, ambient),
			new StopEffectsAction(connections, _effects),
			new ResumeEffectsAction(connections, _effects),
			new SaveEffectsOffProfileAction(connections),
		];
	}

	public IReadOnlyList<IActionDefinition> Actions { get; }

	public bool AllowsMultipleConfigurations => true;

	public bool RequiresConfiguration => true;

	public IReadOnlyList<VariableDefinition> Variables { get; } =
	[
		VariableDefinition.Eager("openrgb_connected", VariableType.Boolean, refreshInterval: TimeSpan.FromSeconds(2)) with
		{
			Id = ConnectedVariable,
			DisplayName = Strings.Variables.Connected.Name(),
			Description = Strings.Variables.Connected.Description(),
		},
		VariableDefinition.Eager("openrgb_device_count", VariableType.Numeric, refreshInterval: TimeSpan.FromSeconds(5)) with
		{
			Id = DeviceCountVariable,
			DisplayName = Strings.Variables.DeviceCount.Name(),
			Description = Strings.Variables.DeviceCount.Description(),
		},
		VariableDefinition.Eager("openrgb_active_profile", VariableType.Text, refreshInterval: TimeSpan.FromSeconds(3)) with
		{
			Id = ActiveProfileVariable,
			DisplayName = Strings.Variables.ActiveProfile.Name(),
			Description = Strings.Variables.ActiveProfile.Description(),
		},
		VariableDefinition.Eager("openrgb_lights_on", VariableType.Boolean, refreshInterval: TimeSpan.FromSeconds(2)) with
		{
			Id = LightsOnVariable,
			DisplayName = Strings.Variables.LightsOn.Name(),
			Description = Strings.Variables.LightsOn.Description(),
			Write = new VariableWriteCapability(),
		},
		VariableDefinition.Eager("openrgb_brightness", VariableType.Numeric, refreshInterval: TimeSpan.FromSeconds(3)) with
		{
			Id = BrightnessVariable,
			DisplayName = Strings.Variables.Brightness.Name(),
			Description = Strings.Variables.Brightness.Description(),
			Unit = "%",
			SemanticKind = VariableSemanticKinds.Percentage,
			// Without this the host withholds every push until the finger lifts: a Slider only sends its
			// Change event on release, and an Adjust event while dragging is dropped for a variable that
			// commits on release. The throttle in the plugin keeps the resulting stream affordable.
			Write = new VariableWriteCapability { CommitOnRelease = false },
		},
		VariableDefinition.Eager("openrgb_speed", VariableType.Numeric, refreshInterval: TimeSpan.FromSeconds(3)) with
		{
			Id = SpeedVariable,
			DisplayName = Strings.Variables.Speed.Name(),
			Description = Strings.Variables.Speed.Description(),
			Unit = "%",
			SemanticKind = VariableSemanticKinds.Percentage,
			Write = new VariableWriteCapability { CommitOnRelease = false },
		},
		VariableDefinition.Eager("openrgb_ambient_color", VariableType.Text, refreshInterval: TimeSpan.FromSeconds(2)) with
		{
			Id = AmbientColorVariable,
			DisplayName = Strings.Variables.AmbientColor.Name(),
			Description = Strings.Variables.AmbientColor.Description(),
		},
	];

	public IReadOnlyList<EventDefinition> EventDefinitions { get; } =
	[
		new()
		{
			Id = "connected",
			Name = Strings.Events.Connected.Name(),
			Description = Strings.Events.Connected.Description(),
			Category = Strings.Events.Category(),
			PayloadParameters = [ActionParameter.Text("server", Strings.Events.Server.Parameter())],
		},
		new()
		{
			Id = "disconnected",
			Name = Strings.Events.Disconnected.Name(),
			Description = Strings.Events.Disconnected.Description(),
			Category = Strings.Events.Category(),
			PayloadParameters = [ActionParameter.Text("server", Strings.Events.Server.Parameter())],
		},
		new()
		{
			Id = "devices-changed",
			Name = Strings.Events.DevicesChanged.Name(),
			Description = Strings.Events.DevicesChanged.Description(),
			Category = Strings.Events.Category(),
			PayloadParameters = [ActionParameter.Number("devices", Strings.Events.Devices.Parameter(), min: 0, max: 4096, step: 1, required: false)],
		},
		new()
		{
			Id = "profile-loaded",
			Name = Strings.Events.ProfileLoaded.Name(),
			Description = Strings.Events.ProfileLoaded.Description(),
			Category = Strings.Events.Category(),
			PayloadParameters = [ActionParameter.Text("profile", Strings.Events.Profile.Payload())],
		},
	];

	public IConfigFlow CreateConfigFlow() => new OpenRgbConfigFlow(_logger);

	public async Task InitializeAsync(IIntegrationContext context)
	{
		_context = context;

		var endpoints = await ReadEndpointsAsync(context).ConfigureAwait(false);

		// The music player API only exists on a context, so the ambient service is handed it here.
		_ambient.Attach(context.MusicPlayers);

		if (!_subscribed)
		{
			_connections.Changed += OnConnectionsChanged;
			_connections.ProfileLoaded += OnProfileLoaded;
			_subscribed = true;
		}

		await _connections.ConfigureAsync(endpoints, CancellationToken.None).ConfigureAwait(false);
		await _connections.RefreshAsync(CancellationToken.None).ConfigureAwait(false);

		_logger.Information("Watching {ServerCount} OpenRGB server(s).", endpoints.Count);
	}

	public Task ShutdownAsync()
	{
		if (_subscribed)
		{
			_connections.Changed -= OnConnectionsChanged;
			_connections.ProfileLoaded -= OnProfileLoaded;
			_subscribed = false;
		}

		return _ambient.StopAsync();
	}

	public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();

		var reading = localId switch
		{
			ConnectedVariable => VariableReading.Of(_connections.IsConnected),
			DeviceCountVariable => VariableReading.Of(_connections.DeviceCount),
			ActiveProfileVariable => _connections.ActiveProfile is { } profile
				? VariableReading.Of(profile)
				: VariableReading.Unavailable,
			LightsOnVariable => VariableReading.Of(_lighting.AnyLightOn),
			BrightnessVariable => _lighting.CurrentBrightness() is { } brightness
				? VariableReading.Of(brightness, 0, 100, 1)
				: VariableReading.Unavailable,
			SpeedVariable => _lighting.CurrentSpeed() is { } speed
				? VariableReading.Of(speed, 0, 100, 1)
				: VariableReading.Unavailable,
			AmbientColorVariable => _ambient.AppliedColor is { } color
				? VariableReading.Of(color)
				: VariableReading.Unavailable,
			_ => VariableReading.Unavailable,
		};

		return ValueTask.FromResult(reading);
	}

	public ValueTask<VariableWriteResult> SetValueAsync(string localId, object? value, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();

		switch (localId)
		{
			case LightsOnVariable when TryReadFlag(value) is { } on:
				_throttle.Post("lights-on", token => _lighting.SetLightsAsync(on, TimeSpan.FromMilliseconds(200), token));
				return ValueTask.FromResult(VariableWriteResult.Applied());

			case LightsOnVariable:
				return ValueTask.FromResult(VariableWriteResult.InvalidValue(
					MacroDeckStrings.Validation.InvalidValue(Strings.Variables.LightsOn.Name())));

			case BrightnessVariable when TryReadPercent(value) is { } brightness:
				_throttle.Post("brightness", token => _lighting.SetBrightnessAsync(brightness, token));
				return ValueTask.FromResult(VariableWriteResult.Applied());

			case BrightnessVariable:
				return ValueTask.FromResult(VariableWriteResult.InvalidValue(
					MacroDeckStrings.Validation.AtMost(Strings.Variables.Brightness.Name(), 100)));

			case SpeedVariable when TryReadPercent(value) is { } speed:
				_throttle.Post("speed", token => _lighting.SetSpeedAsync(speed, token));
				return ValueTask.FromResult(VariableWriteResult.Applied());

			case SpeedVariable:
				return ValueTask.FromResult(VariableWriteResult.InvalidValue(
					MacroDeckStrings.Validation.AtMost(Strings.Variables.Speed.Name(), 100)));

			default:
				return ValueTask.FromResult(VariableWriteResult.NotWritable(Strings.Variables.Connected.Description()));
		}
	}

	public Task<IReadOnlyList<IntegrationIssue>> GetIssuesAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();

		var issues = new List<IntegrationIssue>();

		// A colour that did not reach the LEDs is worth telling the user about: only a running effect does it.
		if (_lighting.OverriddenDevices.Count > 0)
		{
			issues.Add(new IntegrationIssue
			{
				Id = OverriddenIssue,
				Title = Strings.Issues.EffectOverrides.Title(),
				Description = Strings.Issues.EffectOverrides.Description(string.Join(", ", _lighting.OverriddenDevices)),
				Severity = IntegrationIssueSeverity.Warning,
			});
		}

		foreach (var connection in _connections.Connections)
		{
			if (!connection.IsConnected)
			{
				issues.Add(new IntegrationIssue
				{
					Id = $"{OfflineIssue}:{connection.Endpoint.Alias}",
					Title = Strings.Issues.NotConnected.Title(),
					Description = Strings.Issues.NotConnected.Description(),
					Severity = IntegrationIssueSeverity.Warning,
					ActionLabel = Strings.Issues.NotConnected.Action(),
				});
				continue;
			}

			if (connection.Client.ProtocolVersion < OpenRgbProtocol.MinimumProtocolVersionForBrightness)
			{
				issues.Add(new IntegrationIssue
				{
					Id = $"{ProtocolIssue}:{connection.Endpoint.Alias}",
					Title = Strings.Issues.ProtocolTooOld.Title(),
					Description = Strings.Issues.ProtocolTooOld.Description(connection.Client.ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)),
					Severity = IntegrationIssueSeverity.Warning,
				});
			}
		}

		return Task.FromResult<IReadOnlyList<IntegrationIssue>>(issues);
	}

	public async Task<IssueResolution> ResolveIssueAsync(string issueId, CancellationToken cancellationToken = default)
	{
		if (!issueId.StartsWith(OfflineIssue, StringComparison.Ordinal))
		{
			return IssueResolution.Failed(Strings.Issues.NotConnected.StillOffline());
		}

		await _connections.RefreshAsync(cancellationToken).ConfigureAwait(false);

		return _connections.IsConnected
			? IssueResolution.Ok(Strings.Issues.NotConnected.Retrying(), IssueResolutionFollowUp.None)
			: IssueResolution.Failed(Strings.Issues.NotConnected.StillOffline());
	}

	private async Task<IReadOnlyList<ServerEndpoint>> ReadEndpointsAsync(IIntegrationContext context)
	{
		try
		{
			var entries = await context.Config.GetEntriesAsync().ConfigureAwait(false);
			var endpoints = new List<ServerEndpoint>(entries.Count);

			foreach (var entry in entries)
			{
				var alias = await context.Config.GetStringAsync(entry.Id, OpenRgbSettings.AliasKey).ConfigureAwait(false);
				var host = await context.Config.GetStringAsync(entry.Id, OpenRgbSettings.HostKey).ConfigureAwait(false);
				var port = await context.Config.GetStringAsync(entry.Id, OpenRgbSettings.PortKey).ConfigureAwait(false);
				var autoConnect = await context.Config.GetStringAsync(entry.Id, OpenRgbSettings.AutoConnectKey).ConfigureAwait(false);

				endpoints.Add(OpenRgbSettings.CreateEndpoint(alias, host, port, autoConnect));
			}

			return endpoints.Count == 0 ? [ServerEndpoint.Local] : endpoints;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			_logger.Warning("Could not read the OpenRGB server list: {Reason}", exception.Message);
			return [ServerEndpoint.Local];
		}
	}

	private void OnConnectionsChanged(object? sender, EventArgs e)
	{
		var events = _context?.Events;

		if (events is null)
		{
			return;
		}

		foreach (var connection in _connections.Connections)
		{
			var alias = connection.Endpoint.Alias;
			var isConnected = connection.IsConnected;
			var wasConnected = _connected.TryGetValue(alias, out var previous) && previous;

			if (isConnected != wasConnected)
			{
				_connected[alias] = isConnected;

				events.Publish(
					isConnected ? "connected" : "disconnected",
					new Dictionary<string, object?> { ["server"] = alias });
			}

			var count = connection.Devices.Count;

			if (_deviceCounts.TryGetValue(alias, out var known) && known != count)
			{
				_deviceCounts[alias] = count;
				events.Publish("devices-changed", new Dictionary<string, object?> { ["devices"] = count });
			}
			else if (!_deviceCounts.ContainsKey(alias))
			{
				_deviceCounts[alias] = count;
			}
		}

		var profile = _connections.ActiveProfile;
		if (profile is not null)
		{
			_lastProfile = profile;
		}
	}

	private void OnProfileLoaded(object? sender, (string Alias, string Profile) e)
	{
		_lastProfile = e.Profile;
		_context?.Events.Publish("profile-loaded", new Dictionary<string, object?> { ["profile"] = e.Profile });
	}

	private static bool? TryReadFlag(object? value)
	{
		return value switch
		{
			bool flag => flag,
			string text when bool.TryParse(text, out var parsed) => parsed,
			_ => null,
		};
	}

	private static int? TryReadPercent(object? value)
	{
		var number = value switch
		{
			int parsed => parsed,
			long parsed => (int)parsed,
			double parsed => (int)Math.Round(parsed),
			decimal parsed => (int)Math.Round(parsed),
			string text when double.TryParse(
				text,
				System.Globalization.NumberStyles.Float,
				System.Globalization.CultureInfo.InvariantCulture,
				out var parsed) => (int)Math.Round(parsed),
			_ => (int?)null,
		};

		return number is >= 0 and <= 100 ? number : null;
	}
}

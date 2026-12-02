using System.Collections.Concurrent;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Effects;

/// <summary>What a stop-all did: the effects it stopped, and the ones still running afterwards.</summary>
public sealed record EffectStopResult(IReadOnlyList<string> Stopped, IReadOnlyList<string> Remaining)
{
	public bool Complete => Remaining.Count == 0;

	/// <summary>False when the server does not run the effects plugin at all.</summary>
	public bool PluginFound { get; init; } = true;
}

/// <summary>
/// Deals with the OpenRGB Effects Plugin, which keeps repainting LEDs while an effect runs. A colour write
/// during that never survives, so anything that paints a fixed colour has to stop the effects first and
/// put them back when the lights are restored.
/// </summary>
public sealed class EffectsService(OpenRgbConnectionManager connections, ILogger logger)
{
	private static readonly TimeSpan _pluginCacheLifetime = TimeSpan.FromSeconds(30);

	private readonly ILogger _logger = logger.ForContext<EffectsService>();
	private readonly ConcurrentDictionary<string, (OpenRgbPluginInfo Plugin, DateTimeOffset ReadAt)> _plugins = new(StringComparer.OrdinalIgnoreCase);
	private readonly ConcurrentDictionary<string, string[]> _suspended = new(StringComparer.OrdinalIgnoreCase);
	private readonly ConcurrentDictionary<string, string> _stoppedViaProfile = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// A profile saved while no effect was running. Loading it is the only way to stop *every* page: the
	/// effects plugin stops all of them on a profile load, while its SDK can only stop the first page per
	/// effect type.
	/// </summary>
	public const string QuietProfileName = QuietProfile.Name;

	/// <summary>Whether this server has effects the plugin stopped and can start again.</summary>
	public bool HasSuspended(string? serverAlias)
	{
		return serverAlias is not null && _suspended.ContainsKey(serverAlias);
	}

	/// <summary>The effect names the plugin stopped on this server, for logging and tests.</summary>
	public IReadOnlyList<string> Suspended(string? serverAlias)
	{
		return serverAlias is not null && _suspended.TryGetValue(serverAlias, out var names) ? names : [];
	}

	/// <summary>
	/// Stops every effect that is running on the server, remembering them. Returns the names it stopped;
	/// an empty list means nothing was running, or there is no effects plugin at all.
	/// </summary>
	public async Task<IReadOnlyList<string>> SuspendAsync(string? serverAlias, CancellationToken cancellationToken)
	{
		var connection = connections.Resolve(serverAlias);

		if (connection is null)
		{
			return [];
		}

		if (_suspended.TryGetValue(connection.Endpoint.Alias, out var alreadyStopped))
		{
			// Already suspended: stopping again would only add latency to every colour press.
			return alreadyStopped;
		}

		var result = await StopAllAsync(serverAlias, cancellationToken).ConfigureAwait(false);
		return result.Stopped;
	}

	/// <summary>
	/// Stops every effect the server reports as running and re-reads the list to say which ones actually
	/// stopped. The effects plugin resolves a stop by name to the first page carrying it, so a second page
	/// with the same name survives - the reason this reports instead of assuming.
	/// </summary>
	public async Task<EffectStopResult> StopAllAsync(string? serverAlias, CancellationToken cancellationToken)
	{
		return await StopAllAsync(serverAlias, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Stops every effect. A named profile is the reliable way: the effects plugin stops all of its pages
	/// when a lighting profile loads, so a profile saved with no effect running is a real global stop.
	/// </summary>
	public async Task<EffectStopResult> StopAllAsync(
		string? serverAlias,
		string? profileName,
		CancellationToken cancellationToken)
	{
		var connection = connections.Resolve(serverAlias);
		var plugin = await FindPluginAsync(connection, cancellationToken).ConfigureAwait(false);

		if (connection is null)
		{
			return new EffectStopResult([], []) { PluginFound = false };
		}

		if (!string.IsNullOrWhiteSpace(profileName))
		{
			return await StopViaProfileAsync(connection, profileName.Trim(), cancellationToken).ConfigureAwait(false);
		}

		if (plugin is null)
		{
			return new EffectStopResult([], []) { PluginFound = false };
		}

		var effects = await ReadEffectsAsync(connection, plugin, cancellationToken).ConfigureAwait(false);

		// One call per running entry, duplicates included: the plugin stops the first page with a name.
		var targets = effects.Where(effect => effect.Enabled).Select(effect => effect.Name).ToArray();

		foreach (var name in targets)
		{
			await connection.Client
				.SendPluginAsync(plugin.Index, OpenRgbProtocol.BuildPluginPayload(EffectsProtocol.StopEffect, name), cancellationToken)
				.ConfigureAwait(false);
		}

		var after = targets.Length == 0
			? effects
			: await ReadEffectsAsync(connection, plugin, cancellationToken).ConfigureAwait(false);

		var remaining = after.Where(effect => effect.Enabled)
			.Select(effect => string.IsNullOrEmpty(effect.Name) ? "(unnamed effect)" : effect.Name)
			.ToArray();

		if (remaining.Length > 0 && !connection.Profiles.Contains(QuietProfileName, StringComparer.OrdinalIgnoreCase))
		{
			// The profile may have been saved after this connection read its list.
			await connection.InitializeAsync(cancellationToken).ConfigureAwait(false);
		}

		if (remaining.Length > 0)
		{
			// The quiet profile stops every page, duplicates included. Loading goes by name, not by the
			// server's cached list, so it is attempted whenever an effect survived a per-name stop.
			var wasShowing = await connection.ReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);

			try
			{
				await connection.LoadProfileAsync(QuietProfileName, cancellationToken).ConfigureAwait(false);

				if (!string.IsNullOrWhiteSpace(wasShowing))
				{
					_stoppedViaProfile[connection.Endpoint.Alias] = wasShowing;
				}

				after = await ReadEffectsAsync(connection, plugin, cancellationToken).ConfigureAwait(false);
				remaining = after.Where(effect => effect.Enabled)
					.Select(effect => string.IsNullOrEmpty(effect.Name) ? "(unnamed effect)" : effect.Name)
					.ToArray();

				_logger.Information(
					"Loaded the quiet profile {Profile} on {Server}; {Remaining} effect(s) still running.",
					QuietProfileName,
					connection.Endpoint.Alias,
					remaining.Length);
			}
			catch (OpenRgbConnectionException exception)
			{
				// No quiet profile saved yet: report what the per-name stops achieved.
				_logger.Debug(
					"No quiet profile {Profile} on {Server}: {Reason}",
					QuietProfileName,
					connection.Endpoint.Alias,
					exception.Message);
			}
		}

		_suspended[connection.Endpoint.Alias] = targets;

		_logger.Information(
			"Stopped {Stopped} effect(s) on {Server}, {Remaining} still running.",
			targets.Length - remaining.Length,
			connection.Endpoint.Alias,
			remaining.Length);

		return new EffectStopResult(targets, remaining);
	}

	private async Task<EffectStopResult> StopViaProfileAsync(
		OpenRgbConnection connection,
		string profileName,
		CancellationToken cancellationToken)
	{
		if (!connection.Profiles.Contains(profileName, StringComparer.OrdinalIgnoreCase))
		{
			// A profile saved over the SDK is not in the server's cached list until it rescans, and the list
			// is not what loading uses: the load goes by name. Ask for a fresh list, then try anyway.
			await connection.InitializeAsync(cancellationToken).ConfigureAwait(false);
		}

		var wasShowing = await connection.ReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			await connection.LoadProfileAsync(profileName, cancellationToken).ConfigureAwait(false);
		}
		catch (OpenRgbConnectionException exception)
		{
			return new EffectStopResult([], [$"profile {profileName}: {exception.Message}"]);
		}

		if (!string.IsNullOrWhiteSpace(wasShowing) &&
			!string.Equals(wasShowing, profileName, StringComparison.OrdinalIgnoreCase))
		{
			_stoppedViaProfile[connection.Endpoint.Alias] = wasShowing;
		}

		// Registered even with no names, so Resume knows this server was stopped and can put the profile back.
		_suspended[connection.Endpoint.Alias] = [profileName];

		// The effects plugin rebuilds its pages off the load; reading straight away catches the old list.
		await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);

		var plugin = await FindPluginAsync(connection, cancellationToken).ConfigureAwait(false);
		var after = plugin is null
			? []
			: await ReadEffectsAsync(connection, plugin, cancellationToken).ConfigureAwait(false);

		var remaining = after.Where(effect => effect.Enabled)
			.Select(effect => string.IsNullOrEmpty(effect.Name) ? "(unnamed effect)" : effect.Name)
			.ToArray();

		_logger.Information(
			"Loaded profile {Profile} on {Server} to stop the effects; {Remaining} still running.",
			profileName,
			connection.Endpoint.Alias,
			remaining.Length);

		return new EffectStopResult([profileName], remaining);
	}

	/// <summary>Starts the effects this plugin stopped earlier. Does nothing when none were stopped.</summary>
	public async Task ResumeAsync(string? serverAlias, CancellationToken cancellationToken)
	{
		var connection = connections.Resolve(serverAlias);

		if (connection is null || !_suspended.TryRemove(connection.Endpoint.Alias, out var names))
		{
			return;
		}

		if (_stoppedViaProfile.TryRemove(connection.Endpoint.Alias, out var wasShowing))
		{
			// Reloading the profile that was showing restores its effects, with their own configuration.
			try
			{
				await connection.LoadProfileAsync(wasShowing, cancellationToken).ConfigureAwait(false);
				_logger.Information("Restored profile {Profile} on {Server}.", wasShowing, connection.Endpoint.Alias);
				return;
			}
			catch (OpenRgbConnectionException exception)
			{
				_logger.Debug("Could not restore profile {Profile}: {Reason}", wasShowing, exception.Message);
			}
		}

		var plugin = await FindPluginAsync(connection, cancellationToken).ConfigureAwait(false);

		if (plugin is null)
		{
			return;
		}

		foreach (var name in names)
		{
			await connection.Client
				.SendPluginAsync(plugin.Index, OpenRgbProtocol.BuildPluginPayload(EffectsProtocol.StartEffect, name), cancellationToken)
				.ConfigureAwait(false);
		}

		_logger.Information(
			"Restarted {Count} effect(s) on {Server}: {Effects}",
			names.Length,
			connection.Endpoint.Alias,
			string.Join(", ", names));
	}

	/// <summary>Lists the effects the server's effects plugin offers.</summary>
	public async Task<IReadOnlyList<(string Name, string Description, bool Enabled)>> GetEffectsAsync(
		string? serverAlias,
		CancellationToken cancellationToken)
	{
		var connection = connections.Resolve(serverAlias);
		var plugin = await FindPluginAsync(connection, cancellationToken).ConfigureAwait(false);

		return connection is null || plugin is null
			? []
			: await ReadEffectsAsync(connection, plugin, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Starts or stops one effect by name.</summary>
	public async Task<bool> SetEffectAsync(string? serverAlias, string effectName, bool on, CancellationToken cancellationToken)
	{
		var connection = connections.Resolve(serverAlias);
		var plugin = await FindPluginAsync(connection, cancellationToken).ConfigureAwait(false);

		if (connection is null || plugin is null || string.IsNullOrWhiteSpace(effectName))
		{
			return false;
		}

		await connection.Client.SendPluginAsync(
			plugin.Index,
			OpenRgbProtocol.BuildPluginPayload(on ? EffectsProtocol.StartEffect : EffectsProtocol.StopEffect, effectName),
			cancellationToken).ConfigureAwait(false);

		return true;
	}

	private async Task<OpenRgbPluginInfo?> FindPluginAsync(OpenRgbConnection? connection, CancellationToken cancellationToken)
	{
		if (connection is null || !connection.IsConnected)
		{
			return null;
		}

		var alias = connection.Endpoint.Alias;

		if (_plugins.TryGetValue(alias, out var cached) && DateTimeOffset.UtcNow - cached.ReadAt < _pluginCacheLifetime)
		{
			return cached.Plugin;
		}

		try
		{
			var plugins = await connection.Client.GetPluginsAsync(cancellationToken).ConfigureAwait(false);
			var effects = plugins.FirstOrDefault(plugin =>
				plugin.Name.Contains("Effects", StringComparison.OrdinalIgnoreCase));

			if (effects is null)
			{
				_plugins.TryRemove(alias, out _);
				return null;
			}

			_plugins[alias] = (effects, DateTimeOffset.UtcNow);
			return effects;
		}
		catch (OpenRgbConnectionException)
		{
			// A server without the plugin list packet is not a reason to fail the colour write.
			return null;
		}
	}

	private static async Task<IReadOnlyList<(string Name, string Description, bool Enabled)>> ReadEffectsAsync(
		OpenRgbConnection connection,
		OpenRgbPluginInfo plugin,
		CancellationToken cancellationToken)
	{
		var body = await connection.Client
			.RequestPluginAsync(plugin.Index, OpenRgbProtocol.BuildPluginPayload(EffectsProtocol.RequestEffectList), cancellationToken)
			.ConfigureAwait(false);

		return OpenRgbProtocol.ReadEffectList(body, plugin.SdkVersion);
	}
}

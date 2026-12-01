using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Protocol;
using MacroDeck.Sdk.MusicPlayer;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Ambient;

/// <summary>Where the album colours are painted. The same shape an action uses, so nothing is duplicated.</summary>
public sealed record AmbientTarget(
	string? ServerAlias,
	TargetScope Scope,
	int DeviceIndex,
	int ZoneIndex,
	int SegmentIndex,
	TimeSpan Fade);

/// <summary>
/// Follows the artwork colour Macro Deck's music players report and repaints the target with it. The host
/// does the artwork decode and dominant-colour extraction, so this only turns a colour string into LEDs.
/// </summary>
public sealed class AmbientSyncService(LightingService lighting, ILogger logger) : IAsyncDisposable
{
	private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(2);

	private readonly ILogger _logger = logger.ForContext<AmbientSyncService>();
	private readonly Lock _sync = new();

	private IMusicPlayerApi? _music;
	private CancellationTokenSource? _run;
	private AmbientTarget? _target;
	private string? _appliedColor;

	public bool IsRunning
	{
		get
		{
			lock (_sync)
			{
				return _run is not null;
			}
		}
	}

	/// <summary>The colour the lights were last set to by this service, in hex.</summary>
	public string? AppliedColor
	{
		get
		{
			lock (_sync)
			{
				return _appliedColor;
			}
		}
	}

	/// <summary>Called from the integration once the host has handed over its music player API.</summary>
	public void Attach(IMusicPlayerApi music)
	{
		lock (_sync)
		{
			_music = music;
		}
	}

	public void Start(AmbientTarget target)
	{
		CancellationTokenSource created;
		CancellationTokenSource? replaced;

		lock (_sync)
		{
			replaced = _run;
			created = new CancellationTokenSource();
			_run = created;
			_target = target;
			_appliedColor = null;
		}

		replaced?.Cancel();
		replaced?.Dispose();

		_logger.Information(
			"Following album art colours onto {Scope} of {Server}.",
			target.Scope,
			target.ServerAlias ?? "the first server");

		_ = Task.Run(() => RunAsync(target, created));
	}

	public Task StopAsync()
	{
		CancellationTokenSource? running;

		lock (_sync)
		{
			running = _run;
			_run = null;
			_target = null;
			_appliedColor = null;
		}

		if (running is null)
		{
			return Task.CompletedTask;
		}

		running.Cancel();
		running.Dispose();
		return Task.CompletedTask;
	}

	/// <summary>Applies the current album colour once, which is what a test or a manual refresh needs.</summary>
	public async Task<LightingOutcome> ApplyOnceAsync(AmbientTarget target, CancellationToken cancellationToken)
	{
		var color = await ReadAlbumColorAsync(cancellationToken).ConfigureAwait(false);

		if (color is null)
		{
			return LightingOutcome.Failed("The host reports no album colour right now.");
		}

		return await lighting.SetColorAsync(
			target.ServerAlias,
			target.Scope,
			target.DeviceIndex,
			target.ZoneIndex,
			target.SegmentIndex,
			color.Value,
			target.Fade,
			cancellationToken).ConfigureAwait(false);
	}

	private async Task RunAsync(AmbientTarget target, CancellationTokenSource run)
	{
		var token = run.Token;

		try
		{
			while (!token.IsCancellationRequested)
			{
				var color = await ReadAlbumColorAsync(token).ConfigureAwait(false);

				if (color is { } value && !string.Equals(value.ToHex(), AppliedColor, StringComparison.Ordinal))
				{
					var outcome = await lighting.SetColorAsync(
						target.ServerAlias,
						target.Scope,
						target.DeviceIndex,
						target.ZoneIndex,
						target.SegmentIndex,
						value,
						target.Fade,
						token).ConfigureAwait(false);

					if (outcome.Succeeded)
					{
						lock (_sync)
						{
							_appliedColor = value.ToHex();
						}
					}
				}

				await Task.Delay(_pollInterval, token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (OpenRgbConnectionException exception)
		{
			_logger.Warning("Album art sync stopped: {Reason}", exception.Message);
		}
	}

	private async Task<RgbColor?> ReadAlbumColorAsync(CancellationToken cancellationToken)
	{
		IMusicPlayerApi? music;

		lock (_sync)
		{
			music = _music;
		}

		if (music is null)
		{
			return null;
		}

		try
		{
			var instances = music.Instances;
			var instance = instances.Count == 0 ? null : instances[0];

			if (instance is null)
			{
				return null;
			}

			var text = await music.GetAlbumColorAsync(instance.Id, cancellationToken).ConfigureAwait(false);
			return RgbColor.TryParse(text, out var color) ? color : null;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// A music player that is closed or unconfigured is not a reason to stop lighting the deck.
			_logger.Debug("Could not read the album colour: {Reason}", exception.Message);
			return null;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await StopAsync().ConfigureAwait(false);
	}
}

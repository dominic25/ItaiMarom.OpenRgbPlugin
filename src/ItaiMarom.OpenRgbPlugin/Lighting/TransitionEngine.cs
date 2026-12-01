using System.Collections.Concurrent;
using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Lighting;

/// <summary>
/// Drives colour changes over time: a fade to a colour, and the repeated flash of an alert. Each window
/// owns one running transition, so pressing a second colour replaces the fade in flight instead of
/// fighting it over the LED stream.
/// </summary>
public sealed class TransitionEngine(ILogger logger) : IAsyncDisposable
{
	private static readonly TimeSpan _frameInterval = TimeSpan.FromMilliseconds(33);

	private readonly ILogger _logger = logger.ForContext<TransitionEngine>();
	private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
	private readonly CancellationTokenSource _shutdown = new();

	public Task FadeAsync(LedWindow window, IReadOnlyList<RgbColor> from, RgbColor target, TimeSpan duration, Func<LedWindow, IReadOnlyList<RgbColor>, CancellationToken, Task> write, CancellationToken cancellationToken)
	{
		if (duration <= TimeSpan.Zero)
		{
			return write(window, Fill(from, target, window.LedCount), cancellationToken);
		}

		return RunAsync(window, async token =>
		{
			var started = DateTimeOffset.UtcNow;

			while (true)
			{
				token.ThrowIfCancellationRequested();

				var elapsed = DateTimeOffset.UtcNow - started;
				var progress = Math.Clamp(elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0d, 1d);
				await write(window, Interpolate(from, target, window.LedCount, progress), token).ConfigureAwait(false);

				if (progress >= 1d)
				{
					return;
				}

				await Task.Delay(_frameInterval, token).ConfigureAwait(false);
			}
		}, cancellationToken);
	}

	public Task PulseAsync(
		LedWindow window,
		IReadOnlyList<RgbColor> original,
		RgbColor color,
		TimeSpan duration,
		int pulseCount,
		Func<LedWindow, IReadOnlyList<RgbColor>, CancellationToken, Task> write,
		CancellationToken cancellationToken)
	{
		var cycles = Math.Max(pulseCount, 1);
		var cycle = TimeSpan.FromMilliseconds(Math.Max(duration.TotalMilliseconds / cycles, 120));

		return RunAsync(window, async token =>
		{
			for (var index = 0; index < cycles; index++)
			{
				await write(window, Fill(original, color, window.LedCount), token).ConfigureAwait(false);
				await Task.Delay(cycle / 2, token).ConfigureAwait(false);

				await write(window, original, token).ConfigureAwait(false);
				await Task.Delay(cycle / 2, token).ConfigureAwait(false);
			}
		}, cancellationToken);
	}

	private async Task RunAsync(LedWindow window, Func<CancellationToken, Task> body, CancellationToken cancellationToken)
	{
		var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
		var previous = _running.TryRemove(window.Key, out var running) ? running : null;

		if (previous is not null)
		{
			await previous.CancelAsync().ConfigureAwait(false);
			previous.Dispose();
		}

		_running[window.Key] = linked;

		try
		{
			await body(linked.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			// A newer transition on this window won; the LED stream now belongs to it.
		}
		catch (Exception exception) when (exception is OpenRgbConnectionException)
		{
			_logger.Warning("A colour transition stopped: {Reason}", exception.Message);
		}
		finally
		{
			_running.TryRemove(window.Key, out _);
			linked.Dispose();
		}
	}

	private static RgbColor[] Fill(IReadOnlyList<RgbColor> source, RgbColor color, int count)
	{
		var colors = new RgbColor[Math.Max(count, source.Count)];
		Array.Fill(colors, color);
		return colors;
	}

	private static RgbColor[] Interpolate(IReadOnlyList<RgbColor> from, RgbColor target, int count, double progress)
	{
		var length = Math.Max(count, from.Count);
		var colors = new RgbColor[length];

		for (var index = 0; index < length; index++)
		{
			var start = index < from.Count ? from[index] : target;
			colors[index] = RgbColor.Lerp(start, target, progress);
		}

		return colors;
	}

	public async ValueTask DisposeAsync()
	{
		await _shutdown.CancelAsync().ConfigureAwait(false);

		foreach (var running in _running.Values)
		{
			await running.CancelAsync().ConfigureAwait(false);
			running.Dispose();
		}

		_running.Clear();
		_shutdown.Dispose();
	}
}

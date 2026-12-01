using System.Collections.Concurrent;
using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Lighting;

/// <summary>
/// Rate limits the writes a Slider (or any variable binding) produces while it is being dragged.
///
/// A trailing debounce is wrong here: while the finger keeps moving it keeps cancelling the pending write,
/// so the lights only move when the drag stops. This runs the first value immediately and then at most one
/// write per interval, always with the newest value, so the rig follows the finger and the value the user
/// stops on is never dropped.
/// </summary>
public sealed class VariableThrottle(ILogger logger) : IDisposable
{
	private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(60);

	private readonly ILogger _logger = logger.ForContext<VariableThrottle>();
	private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.Ordinal);
	private readonly CancellationTokenSource _shutdown = new();

	public void Post(string key, Func<CancellationToken, Task> apply)
	{
		var slot = _slots.GetOrAdd(key, _ => new Slot());

		lock (slot)
		{
			slot.Pending = apply;

			if (slot.Running)
			{
				// The running loop picks the newest value up; this call only replaced it.
				return;
			}

			slot.Running = true;
		}

		_ = Task.Run(() => PumpAsync(slot));
	}

	private async Task PumpAsync(Slot slot)
	{
		while (true)
		{
			Func<CancellationToken, Task>? work;

			lock (slot)
			{
				work = slot.Pending;

				if (work is null)
				{
					slot.Running = false;
					return;
				}

				slot.Pending = null;
			}

			var since = DateTime.UtcNow - slot.LastRun;

			if (since < _interval)
			{
				try
				{
					await Task.Delay(_interval - since, _shutdown.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					return;
				}

				// A newer value arrived while waiting: send that one instead, so a drag never lags behind.
				lock (slot)
				{
					work = slot.Pending ?? work;
					slot.Pending = null;
				}
			}

			try
			{
				await work(_shutdown.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (OpenRgbConnectionException exception)
			{
				_logger.Debug("A throttled write did not reach OpenRGB: {Reason}", exception.Message);
			}

			slot.LastRun = DateTime.UtcNow;
		}
	}

	public void Dispose()
	{
		_shutdown.Cancel();
		_shutdown.Dispose();
	}

	private sealed class Slot
	{
		public Func<CancellationToken, Task>? Pending { get; set; }

		public bool Running { get; set; }

		public DateTime LastRun { get; set; } = DateTime.MinValue;
	}
}

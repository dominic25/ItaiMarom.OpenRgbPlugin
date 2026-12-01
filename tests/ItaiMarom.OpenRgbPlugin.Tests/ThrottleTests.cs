using ItaiMarom.OpenRgbPlugin.Lighting;
using NUnit.Framework;
using Serilog.Core;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// A Slider writes the variable on every frame of a drag. The plugin has to follow the finger, which a
/// trailing debounce cannot do - it swallows every write until the drag stops - so the throttle is pinned
/// by behaviour rather than by its interval.
/// </summary>
public sealed class ThrottleTests
{
	[Test]
	public async Task A_drag_is_applied_while_it_moves_and_the_last_value_always_lands()
	{
		using var throttle = new VariableThrottle(Logger.None);
		var applied = new List<int>();

		for (var value = 1; value <= 30; value++)
		{
			var captured = value;
			throttle.Post("brightness", _ =>
			{
				lock (applied)
				{
					applied.Add(captured);
				}

				return Task.CompletedTask;
			});

			await Task.Delay(5);
		}

		Assert.That(
			await Wait.UntilAsync(() =>
			{
				lock (applied)
				{
					return applied.Count > 0 && applied[^1] == 30;
				}
			}, TimeSpan.FromSeconds(2)),
			Is.True,
			"the value the user stopped on has to be written");

		int count;
		lock (applied)
		{
			count = applied.Count;
		}

		// A debouncer would have produced exactly one write, after the finger stopped.
		Assert.That(count, Is.GreaterThan(1), "the lights have to move during the drag, not only after it");
	}

	[Test]
	public async Task Keys_are_throttled_independently()
	{
		using var throttle = new VariableThrottle(Logger.None);
		var applied = new List<string>();

		throttle.Post("brightness", _ => { lock (applied) applied.Add("brightness"); return Task.CompletedTask; });
		throttle.Post("speed", _ => { lock (applied) applied.Add("speed"); return Task.CompletedTask; });

		Assert.That(
			await Wait.UntilAsync(() => { lock (applied) return applied.Count == 2; }, TimeSpan.FromSeconds(2)),
			Is.True,
			"one slider must not delay another");
	}
}

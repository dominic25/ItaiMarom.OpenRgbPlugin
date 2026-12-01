using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Tests;

internal static class TestLog
{
	public static ILogger Create()
	{
		return new LoggerConfiguration().CreateLogger();
	}
}

internal static class Wait
{
	/// <summary>Polls a condition until it holds, so a test never depends on a fixed sleep.</summary>
	public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout)
	{
		var deadline = DateTime.UtcNow + timeout;

		while (DateTime.UtcNow < deadline)
		{
			if (condition())
			{
				return true;
			}

			await Task.Delay(25);
		}

		return condition();
	}
}

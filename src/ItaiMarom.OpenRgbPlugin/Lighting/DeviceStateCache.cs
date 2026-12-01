using System.Collections.Concurrent;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Lighting;

/// <summary>
/// The state of one device before the plugin changed it. Blackout and alert flashes are destructive, so
/// they take one of these first and put it back afterwards.
/// </summary>
public sealed record DeviceSnapshot(int ModeIndex, OpenRgbMode Mode, IReadOnlyList<RgbColor> Colors, DateTimeOffset TakenAt)
{
	public static DeviceSnapshot Take(OpenRgbDevice device)
	{
		var modeIndex = device.ActiveModeIndex;
		var mode = device.ActiveMode ?? new OpenRgbMode(0, string.Empty, 0, ModeCapabilities.None, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []);

		return new DeviceSnapshot(modeIndex, mode, [.. device.Colors], DateTimeOffset.UtcNow);
	}
}

/// <summary>The snapshots, one per device, so a restore knows what to put back.</summary>
public sealed class DeviceStateCache
{
	private readonly ConcurrentDictionary<string, DeviceSnapshot> _snapshots = new(StringComparer.Ordinal);

	public static string KeyOf(string serverAlias, int deviceIndex) => $"{serverAlias}:{deviceIndex}";

	/// <summary>Stores the snapshot unless one is already held, so a second blackout does not erase the first.</summary>
	public void Remember(string key, DeviceSnapshot snapshot) => _snapshots.TryAdd(key, snapshot);

	public void Store(string key, DeviceSnapshot snapshot) => _snapshots[key] = snapshot;

	public bool TryTake(string key, out DeviceSnapshot snapshot) => _snapshots.TryGetValue(key, out snapshot!);

	public DeviceSnapshot? Forget(string key)
	{
		return _snapshots.TryRemove(key, out var snapshot) ? snapshot : null;
	}

	public bool Contains(string key) => _snapshots.ContainsKey(key);

	public IReadOnlyCollection<string> Keys => [.. _snapshots.Keys];

	public void Clear() => _snapshots.Clear();
}

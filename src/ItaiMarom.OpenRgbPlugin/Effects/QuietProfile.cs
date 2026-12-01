using System.Text.Json;
using System.Text.Json.Nodes;

namespace ItaiMarom.OpenRgbPlugin.Effects;

/// <summary>
/// Builds the profile that stops every effect. The effects plugin stops all of its pages when a lighting
/// profile loads and then restarts the ones the profile marks as <c>AutoStart</c>, so a copy of a profile
/// with every <c>AutoStart</c> cleared loads into a globally stopped state - pages, titles and device
/// assignments intact. The effects plugin offers no other global stop over the SDK.
/// </summary>
public static class QuietProfile
{
	/// <summary>Name of the profile the plugin keeps for stopping effects.</summary>
	public const string Name = "MacroDeck Effects Off";

	private const string AutoStart = "AutoStart";
	private const string Effects = "Effects";

	/// <summary>Where OpenRGB keeps its profiles on the current platform.</summary>
	public const string DirectoryVariable = "OPENRGB_PROFILE_DIR";

	public static string ProfileDirectory()
	{
		var overridden = Environment.GetEnvironmentVariable(DirectoryVariable);

		if (!string.IsNullOrWhiteSpace(overridden))
		{
			return overridden;
		}

		if (OperatingSystem.IsWindows())
		{
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRGB", "profiles");
		}

		if (OperatingSystem.IsMacOS())
		{
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "OpenRGB", "profiles");
		}

		var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");

		return string.IsNullOrWhiteSpace(configHome)
			? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "OpenRGB", "profiles")
			: Path.Combine(configHome, "OpenRGB", "profiles");
	}

	/// <summary>Full path of a profile file, matching how OpenRGB names it.</summary>
	public static string ProfilePath(string directory, string profileName)
	{
		foreach (var candidate in Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json") : [])
		{
			if (string.Equals(Path.GetFileNameWithoutExtension(candidate), profileName, StringComparison.OrdinalIgnoreCase))
			{
				return candidate;
			}
		}

		return Path.Combine(directory, profileName + ".json");
	}

	/// <summary>What rewriting a profile did: how many effects were running, and how many of those it stopped.</summary>
	public sealed record AutoStartResult(int Effects, int Cleared)
	{
		/// <summary>The profile carries the effects plugin section at all.</summary>
		public bool HasEffects => Effects > 0;
	}

	/// <summary>
	/// Clears <c>AutoStart</c> on every effect in a profile document and reports how many were changed.
	/// Unknown or malformed sections are left alone: a profile the plugin cannot read is not worth damaging.
	/// </summary>
	public static AutoStartResult ClearAutoStart(JsonNode? profile)
	{
		if (profile is not JsonObject root || root["plugins"] is not JsonObject plugins)
		{
			return new AutoStartResult(0, 0);
		}

		var cleared = 0;
		var effectsSeen = 0;

		foreach (var (_, plugin) in plugins)
		{
			if (plugin?[Effects] is not JsonArray effects)
			{
				continue;
			}

			foreach (var effect in effects)
			{
				if (effect is not JsonObject entry)
				{
					continue;
				}

				effectsSeen++;

				if (entry[AutoStart] is JsonValue value &&
					value.TryGetValue<bool>(out var autoStart) &&
					autoStart)
				{
					entry[AutoStart] = false;
					cleared++;
				}
			}
		}

		return new AutoStartResult(effectsSeen, cleared);
	}

	/// <summary>
	/// Writes <see cref="Name"/> as a copy of another profile with every effect set not to start, and returns
	/// how many entries the copy carries.
	/// </summary>
	/// <remarks>
	/// The copy is taken from a profile that already holds the pages, never from the server's own save: the
	/// effects plugin's SaveProfile writes the page selected in its editor rather than the pages that are
	/// running, so a profile saved that way loads back a single page and takes the rest with it.
	/// </remarks>
	public static int WriteQuietCopy(string path, string sourcePath)
	{
		var document = JsonNode.Parse(File.ReadAllText(sourcePath))
			?? throw new InvalidOperationException($"{sourcePath} is not a profile.");

		if (document is JsonObject root && root["profile_name"] is not null)
		{
			root["profile_name"] = Path.GetFileNameWithoutExtension(path);
		}

		var result = ClearAutoStart(document);

		File.WriteAllText(
			path,
			document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

		return result.Effects;
	}

	/// <summary>Rewrites a profile file in place with every effect set not to start.</summary>
	public static AutoStartResult ClearAutoStartInFile(string path)
	{
		var document = JsonNode.Parse(File.ReadAllText(path));

		if (document is null)
		{
			return new AutoStartResult(0, 0);
		}

		var result = ClearAutoStart(document);

		if (result.Cleared == 0)
		{
			return result;
		}

		File.WriteAllText(
			path,
			document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

		return result;
	}
}

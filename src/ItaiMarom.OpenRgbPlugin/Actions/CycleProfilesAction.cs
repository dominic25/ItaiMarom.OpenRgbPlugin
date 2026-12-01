using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Steps through a subset of profiles, wrapping at the end.</summary>
public sealed class CycleProfilesAction(OpenRgbConnectionManager connections) : OpenRgbAction(connections)
{
	public override string Id => "cycle-profiles";

	public override LocalizedText Name => Strings.Actions.CycleProfiles.Name();

	public override LocalizedText Description => Strings.Actions.CycleProfiles.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ActionParameter.MultiSelect(
			OpenRgbParameters.Profiles,
			[],
			label: Strings.Actions.CycleProfiles.Profiles.Label(),
			description: Strings.Actions.CycleProfiles.Profiles.Description(),
			required: false),
	];

	public override IActionExecutor CreateExecutor() => new Executor(Connections);

	private sealed class Executor(OpenRgbConnectionManager connections) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var connection = connections.Resolve(OpenRgbParameters.ServerAlias(context.Parameters));

			if (connection is null)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConfigured, Strings.Errors.NoServer());
			}

			if (!connection.IsConnected)
			{
				return ActionResult.Failed(
					ActionErrorCodes.NotConnected,
					Strings.Errors.ServerOffline(connection.Endpoint.Address));
			}

			var configured = ReadList(context.Parameters);

			// An empty selection means every profile the server knows, in the order OpenRGB lists them.
			var cycle = configured.Count > 0 ? configured : [.. connection.Profiles];

			if (cycle.Count == 0)
			{
				return ActionResult.Failed(ActionErrorCodes.NotFound, Strings.Actions.LoadProfile.NoProfile());
			}

			var current = cycle.FindIndex(profile =>
				string.Equals(profile, connection.ActiveProfile, StringComparison.OrdinalIgnoreCase));

			var next = current < 0 ? cycle[0] : cycle[(current + 1) % cycle.Count];

			try
			{
				await connections.LoadProfileAsync(connection.Endpoint.Alias, next, context.CancellationToken).ConfigureAwait(false);
				return ActionResult.Success();
			}
			catch (OpenRgbConnectionException exception)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConnected, exception.Message);
			}
		}

		private static List<string> ReadList(IReadOnlyDictionary<string, object> parameters)
		{
			if (!parameters.TryGetValue(OpenRgbParameters.Profiles, out var value) || value is null)
			{
				return [];
			}

			switch (value)
			{
				case IEnumerable<string> many:
					return [.. many.Where(item => !string.IsNullOrWhiteSpace(item))];

				case string single:
					return [.. single.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

				case System.Collections.IEnumerable list:
					return [.. list.Cast<object?>()
						.Select(item => item?.ToString())
						.Where(item => !string.IsNullOrWhiteSpace(item))
						.Select(item => item!)];

				default:
					return [];
			}
		}
	}
}

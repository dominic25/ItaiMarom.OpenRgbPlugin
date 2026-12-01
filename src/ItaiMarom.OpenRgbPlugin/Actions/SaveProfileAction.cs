using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Writes the current lighting state into a profile on the selected server.</summary>
public sealed class SaveProfileAction(OpenRgbConnectionManager connections) : OpenRgbAction(connections)
{
	public override string Id => "save-profile";

	public override LocalizedText Name => Strings.Actions.SaveProfile.Name();

	public override LocalizedText Description => Strings.Actions.SaveProfile.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ActionParameter.Autocomplete(
			OpenRgbParameters.ProfileName,
			label: Strings.Actions.SaveProfile.ProfileName.Label(),
			description: Strings.Actions.SaveProfile.ProfileName.Description(),
			options: [],
			placeholder: Strings.Actions.SaveProfile.ProfileName.Placeholder(),
			required: true),
	];

	public override IActionExecutor CreateExecutor() => new Executor(Connections);

	private sealed class Executor(OpenRgbConnectionManager connections) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var name = OpenRgbParameters.Text(context.Parameters, OpenRgbParameters.ProfileName)?.Trim();

			if (string.IsNullOrWhiteSpace(name))
			{
				return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Actions.SaveProfile.ProfileName.Label());
			}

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

			try
			{
				await connection.SaveProfileAsync(name, context.CancellationToken).ConfigureAwait(false);
				return ActionResult.Success();
			}
			catch (OpenRgbConnectionException exception)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConnected, exception.Message);
			}
		}
	}
}

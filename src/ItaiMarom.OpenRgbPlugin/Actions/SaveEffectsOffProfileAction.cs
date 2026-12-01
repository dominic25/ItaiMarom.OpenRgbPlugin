using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using ItaiMarom.OpenRgbPlugin.Protocol;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// Saves the profile that Stop OpenRGB effects falls back to when the effects plugin will not stop every
/// page by name. It has to be saved while nothing is running, so the action refuses to bake effects in.
/// </summary>
public sealed class SaveEffectsOffProfileAction(OpenRgbConnectionManager connections)
	: OpenRgbAction(connections)
{
	public override string Id => "save-effects-off-profile";

	public override LocalizedText Name => Strings.Actions.SaveEffectsOffProfile.Name();

	public override LocalizedText Description => Strings.Actions.SaveEffectsOffProfile.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } = [ServerParameter()];

	public override IActionExecutor CreateExecutor() => new Executor(Connections);

	private sealed class Executor(OpenRgbConnectionManager connections) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var serverAlias = OpenRgbParameters.ServerAlias(context.Parameters);
			var connection = connections.Resolve(serverAlias);

			if (connection is null)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConfigured, Strings.Errors.NoServer());
			}

			if (!connection.IsConnected)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConnected, Strings.Errors.ServerOffline(connection.Endpoint.Address));
			}

			try
			{
				// Saving stores the effects exactly as they run now; the file is then rewritten so that
				// loading it starts none of them. That profile is the plugin's only global stop.
				await connection.SaveProfileAsync(QuietProfile.Name, context.CancellationToken).ConfigureAwait(false);

				var path = QuietProfile.ProfilePath(QuietProfile.ProfileDirectory(), QuietProfile.Name);

				if (!File.Exists(path))
				{
					return ActionResult.Accepted(Strings.Actions.SaveEffectsOffProfile.FileMissing(path));
				}

				var result = QuietProfile.ClearAutoStartInFile(path);

				if (!result.HasEffects)
				{
					// No effects plugin data in the profile: loading it would clear the effects pages too.
					return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Actions.SaveEffectsOffProfile.NothingToClear());
				}

				// Nothing running when it was saved is the ideal case, not a failure.
				return ActionResult.Success();
			}
			catch (OpenRgbConnectionException exception)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConnected, exception.Message);
			}
		}
	}
}

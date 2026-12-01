using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using ItaiMarom.OpenRgbPlugin.Protocol;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// Writes the profile that Stop OpenRGB effects loads to stop every page. It is a copy of the profile that
/// is showing, with every effect marked as not starting: the effects plugin's own save records the page
/// selected in its editor, not the pages that run, so saving one that way loses the rest on the next load.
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

			var directory = QuietProfile.ProfileDirectory();
			var active = connection.ActiveProfile;

			if (string.IsNullOrWhiteSpace(active))
			{
				return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Actions.SaveEffectsOffProfile.NoActiveProfile());
			}

			var source = QuietProfile.ProfilePath(directory, active);

			if (!File.Exists(source))
			{
				return ActionResult.Accepted(Strings.Actions.SaveEffectsOffProfile.FileMissing(source));
			}

			try
			{
				var pages = QuietProfile.WriteQuietCopy(QuietProfile.ProfilePath(directory, QuietProfile.Name), source);

				if (pages == 0)
				{
					// Without the effects plugin section the copy would clear every page when loaded.
					return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Actions.SaveEffectsOffProfile.NothingToClear());
				}

				return ActionResult.Success();
			}
			catch (OpenRgbConnectionException exception)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConnected, exception.Message);
			}
		}
	}
}

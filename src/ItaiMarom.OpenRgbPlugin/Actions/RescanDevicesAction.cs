using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Asks OpenRGB to look for hardware that was plugged in after it started.</summary>
public sealed class RescanDevicesAction(OpenRgbConnectionManager connections) : OpenRgbAction(connections)
{
	public override string Id => "rescan-devices";

	public override LocalizedText Name => Strings.Actions.RescanDevices.Name();

	public override LocalizedText Description => Strings.Actions.RescanDevices.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } = [ServerParameter()];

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

			try
			{
				await connection.RescanAsync(context.CancellationToken).ConfigureAwait(false);
				return ActionResult.Success();
			}
			catch (OpenRgbConnectionException exception)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConnected, exception.Message);
			}
		}
	}
}

using ItaiMarom.OpenRgbPlugin.Ambient;
using ItaiMarom.OpenRgbPlugin.Connection;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Stops album art sync, leaving the lights where the last colour put them.</summary>
public sealed class StopAmbientAction(OpenRgbConnectionManager connections, AmbientSyncService ambient)
	: OpenRgbAction(connections)
{
	public override string Id => "stop-ambient";

	public override LocalizedText Name => Strings.Actions.StopAmbient.Name();

	public override LocalizedText Description => Strings.Actions.StopAmbient.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } = [];

	public override IActionExecutor CreateExecutor() => new Executor(ambient);

	private sealed class Executor(AmbientSyncService ambient) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			await ambient.StopAsync().ConfigureAwait(false);
			_ = context;
			return ActionResult.Success();
		}
	}
}

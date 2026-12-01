using ItaiMarom.OpenRgbPlugin.Ambient;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Lighting;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Starts following the playing track's artwork colour onto the chosen target.</summary>
public sealed class StartAmbientAction(OpenRgbConnectionManager connections, AmbientSyncService ambient)
	: OpenRgbAction(connections)
{
	public override string Id => "start-ambient";

	public override LocalizedText Name => Strings.Actions.StartAmbient.Name();

	public override LocalizedText Description => Strings.Actions.StartAmbient.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ScopeParameter(),
		DeviceParameter(),
		ZoneParameter(),
		SegmentParameter(),
		FadeParameter(
			Strings.Actions.StartAmbient.Fade.Label(),
			Strings.Actions.StartAmbient.Fade.Description(),
			600),
	];

	public override IActionExecutor CreateExecutor() => new Executor(Connections, ambient);

	private sealed class Executor(OpenRgbConnectionManager connections, AmbientSyncService ambient) : IActionExecutor
	{
		public Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			if (ambient.IsRunning)
			{
				// Restarting is a legitimate no-op: the user pressed the same button twice.
				return ActionResult.SucceededTask;
			}

			var device = OpenRgbParameters.FindDevice(connections, context.Parameters);

			ambient.Start(new AmbientTarget(
				OpenRgbParameters.ServerAlias(context.Parameters),
				OpenRgbParameters.ParseScope(context.Parameters),
				device?.Device.Index ?? -1,
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Zone, -1),
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Segment, -1),
				OpenRgbParameters.Milliseconds(context.Parameters, OpenRgbParameters.Fade, 600)));

			return ActionResult.SucceededTask;
		}
	}
}

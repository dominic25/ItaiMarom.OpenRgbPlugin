using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Lighting;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// A non-blocking alert: the deck stays usable while the lights pulse, because the work runs on the
/// transition engine and the executor returns as soon as the pulse sequence was handed over.
/// </summary>
public sealed class FlashAlertAction(OpenRgbConnectionManager connections, LightingService lighting)
	: OpenRgbAction(connections)
{
	public override string Id => "flash-alert";

	public override LocalizedText Name => Strings.Actions.FlashAlert.Name();

	public override LocalizedText Description => Strings.Actions.FlashAlert.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ScopeParameter(),
		DeviceParameter(),
		ZoneParameter(),
		SegmentParameter(),
		ActionParameter.Color(
			OpenRgbParameters.Color,
			label: Strings.Actions.FlashAlert.Color.Label(),
			description: Strings.Actions.FlashAlert.Color.Description(),
			defaultValue: "#ff2222",
			supportsReset: false),
		ActionParameter.Duration(
			OpenRgbParameters.Duration,
			label: Strings.Actions.FlashAlert.Duration.Label(),
			description: Strings.Actions.FlashAlert.Duration.Description(),
			min: 200,
			max: 30000,
			defaultMilliseconds: 1500),
		ActionParameter.Number(
			OpenRgbParameters.Pulses,
			label: Strings.Actions.FlashAlert.Pulses.Label(),
			description: Strings.Actions.FlashAlert.Pulses.Description(),
			min: 1,
			max: 20,
			step: 1,
			defaultValue: 3),
	];

	public override IActionExecutor CreateExecutor() => new Executor(lighting);

	private sealed class Executor(LightingService lighting) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			if (OpenRgbParameters.ParseColor(context.Parameters, OpenRgbParameters.Color) is not { } color)
			{
				return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Errors.NoColor());
			}

			var device = OpenRgbParameters.FindDevice(lighting.Connections, context.Parameters);

			var outcome = await lighting.FlashAsync(
				OpenRgbParameters.ServerAlias(context.Parameters),
				OpenRgbParameters.ParseScope(context.Parameters),
				device?.Device.Index ?? -1,
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Zone, -1),
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Segment, -1),
				color,
				OpenRgbParameters.Milliseconds(context.Parameters, OpenRgbParameters.Duration, 1500),
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Pulses, 3),
				context.CancellationToken).ConfigureAwait(false);

			return OpenRgbParameters.FromOutcome(outcome);
		}
	}
}

using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Paints one colour over the target, fading into it when the user asked for a fade.</summary>
public sealed class SetColorAction(OpenRgbConnectionManager connections, LightingService lighting)
	: OpenRgbAction(connections), IIconProviderActionDefinition
{
	public override string Id => "set-color";

	public override LocalizedText Name => Strings.Actions.SetColor.Name();

	public override LocalizedText Description => Strings.Actions.SetColor.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ScopeParameter(),
		DeviceParameter(),
		ZoneParameter(),
		SegmentParameter(),
		ActionParameter.Color(
			OpenRgbParameters.Color,
			label: Strings.Actions.SetColor.Color.Label(),
			description: Strings.Actions.SetColor.Color.Description(),
			defaultValue: "#ff8a00",
			supportsReset: false),
		FadeParameter(
			Strings.Actions.SetColor.Fade.Label(),
			Strings.Actions.SetColor.Fade.Description(),
			300),
	];

	public TimeSpan IconPollInterval => TimeSpan.FromSeconds(2);

	public override IActionExecutor CreateExecutor() => new Executor(lighting);

	public Task<ActionIconSnapshot?> GetActionIconAsync(
		IReadOnlyDictionary<string, object?> parameters,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(SwatchIcon.Snapshot(Resolve(OpenRgbParameters.Strict(parameters))));
	}

	public Task<ActionIconContent?> GetActionIconContentAsync(
		IReadOnlyDictionary<string, object?> parameters,
		string version,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		_ = parameters;
		return Task.FromResult(SwatchIcon.Content(version));
	}

	private IReadOnlyList<LedWindow> Resolve(IReadOnlyDictionary<string, object> parameters)
	{
		return lighting.Resolve(
			OpenRgbParameters.ServerAlias(parameters),
			OpenRgbParameters.ParseScope(parameters),
			OpenRgbParameters.FindDevice(Connections, parameters)?.Device.Index ?? -1,
			OpenRgbParameters.NumberOrDefault(parameters, OpenRgbParameters.Zone, -1),
			OpenRgbParameters.NumberOrDefault(parameters, OpenRgbParameters.Segment, -1));
	}

	private sealed class Executor(LightingService lighting) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			if (OpenRgbParameters.ParseColor(context.Parameters, OpenRgbParameters.Color) is not { } color)
			{
				return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Errors.NoColor());
			}

			var device = OpenRgbParameters.FindDevice(lighting.Connections, context.Parameters);

			var outcome = await lighting.SetColorAsync(
				OpenRgbParameters.ServerAlias(context.Parameters),
				OpenRgbParameters.ParseScope(context.Parameters),
				device?.Device.Index ?? -1,
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Zone, -1),
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Segment, -1),
				color,
				OpenRgbParameters.Milliseconds(context.Parameters, OpenRgbParameters.Fade, 300),
				context.CancellationToken).ConfigureAwait(false);

			return OpenRgbParameters.FromOutcome(outcome);
		}
	}
}

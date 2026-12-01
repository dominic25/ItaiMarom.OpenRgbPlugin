using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Lighting;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Activates a hardware effect mode and its optional parameters on one device.</summary>
public sealed class SetModeAction(OpenRgbConnectionManager connections, LightingService lighting)
	: OpenRgbAction(connections)
{
	private const string SetBrightness = "setBrightness";
	private const string SetSpeed = "setSpeed";

	public override string Id => "set-mode";

	public override LocalizedText Name => Strings.Actions.SetMode.Name();

	public override LocalizedText Description => Strings.Actions.SetMode.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ActionParameter.DynamicChoice(
			OpenRgbParameters.Device,
			label: Strings.Parameters.Device.Label(),
			description: Strings.Parameters.Device.Description(),
			placeholder: Strings.Parameters.Device.Placeholder(),
			required: true),
		ActionParameter.DynamicChoice(
			OpenRgbParameters.Mode,
			label: Strings.Actions.SetMode.Mode.Label(),
			description: Strings.Actions.SetMode.Mode.Description(),
			placeholder: Strings.Actions.SetMode.Mode.Placeholder(),
			required: true),

		// Each override is a separate switch: a slider that is always sent would silently reset a mode's
		// own brightness or speed the moment the action runs.
		ActionParameter.Toggle(
			SetBrightness,
			label: Strings.Actions.SetMode.Brightness.Label(),
			description: Strings.Actions.SetMode.Brightness.Description(),
			defaultValue: false),
		ActionParameter.Slider(
			OpenRgbParameters.Brightness,
			0,
			100,
			label: Strings.Actions.SetMode.Brightness.Label(),
			description: Strings.Actions.SetMode.Brightness.Description(),
			defaultValue: 100)
			.OnlyWhen(SetBrightness, "true"),
		ActionParameter.Toggle(
			SetSpeed,
			label: Strings.Actions.SetMode.Speed.Label(),
			description: Strings.Actions.SetMode.Speed.Description(),
			defaultValue: false),
		ActionParameter.Slider(
			OpenRgbParameters.Speed,
			0,
			100,
			label: Strings.Actions.SetMode.Speed.Label(),
			description: Strings.Actions.SetMode.Speed.Description(),
			defaultValue: 50)
			.OnlyWhen(SetSpeed, "true"),
		ActionParameter.Choice(
			OpenRgbParameters.Direction,
			[
				new ActionParameterOption { Value = "none", Label = Strings.Options.Direction.None() },
				new ActionParameterOption { Value = "left", Label = Strings.Options.Direction.Left() },
				new ActionParameterOption { Value = "right", Label = Strings.Options.Direction.Right() },
				new ActionParameterOption { Value = "up", Label = Strings.Options.Direction.Up() },
				new ActionParameterOption { Value = "down", Label = Strings.Options.Direction.Down() },
				new ActionParameterOption { Value = "horizontal", Label = Strings.Options.Direction.Horizontal() },
				new ActionParameterOption { Value = "vertical", Label = Strings.Options.Direction.Vertical() },
			],
			label: Strings.Actions.SetMode.Direction.Label(),
			description: Strings.Actions.SetMode.Direction.Description(),
			defaultValue: "none"),
		ActionParameter.Color(
			OpenRgbParameters.Color,
			label: Strings.Actions.SetMode.Color.Label(),
			description: Strings.Actions.SetMode.Color.Description(),
			defaultValue: "#ffffff",
			supportsReset: true),
	];

	public override IActionExecutor CreateExecutor() => new Executor(lighting);

	private sealed class Executor(LightingService lighting) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var device = OpenRgbParameters.FindDevice(lighting.Connections, context.Parameters);
			var mode = OpenRgbParameters.Number(context.Parameters, OpenRgbParameters.Mode);

			if (device is null)
			{
				return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Errors.NoDevice());
			}

			if (mode is null)
			{
				return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Errors.NoMode());
			}

			var brightness = OpenRgbParameters.Flag(context.Parameters, SetBrightness) == true
				? OpenRgbParameters.Number(context.Parameters, OpenRgbParameters.Brightness)
				: null;

			var speed = OpenRgbParameters.Flag(context.Parameters, SetSpeed) == true
				? OpenRgbParameters.Number(context.Parameters, OpenRgbParameters.Speed)
				: null;

			var direction = ParseDirection(OpenRgbParameters.Text(context.Parameters, OpenRgbParameters.Direction));
			var color = OpenRgbParameters.ParseColor(context.Parameters, OpenRgbParameters.Color);

			var outcome = await lighting.SetModeAsync(
				device.ServerAlias,
				device.Device.Index,
				mode.Value,
				brightness,
				speed,
				direction,
				color,
				context.CancellationToken).ConfigureAwait(false);

			return OpenRgbParameters.FromOutcome(outcome);
		}

		/// <summary>OpenRGB numbers directions left, right, up, down, horizontal, vertical from zero.</summary>
		private static int? ParseDirection(string? value)
		{
			return value switch
			{
				"left" => 0,
				"right" => 1,
				"up" => 2,
				"down" => 3,
				"horizontal" => 4,
				"vertical" => 5,
				_ => null,
			};
		}
	}
}

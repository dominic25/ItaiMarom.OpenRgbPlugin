using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Lighting;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// The blackout button. It reports the real state of the LEDs and shows them as its icon, so the tile
/// follows changes made in OpenRGB itself instead of remembering what it did last.
/// </summary>
public sealed class ToggleLightsAction(OpenRgbConnectionManager connections, LightingService lighting)
	: OpenRgbAction(connections), IStateProviderActionDefinition, IIconProviderActionDefinition
{
	public const string StateOn = "on";
	public const string StateOff = "off";
	public const string StateUnavailable = "unavailable";

	public override string Id => "toggle-lights";

	public override LocalizedText Name => Strings.Actions.ToggleLights.Name();

	public override LocalizedText Description => Strings.Actions.ToggleLights.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ScopeParameter(),
		DeviceParameter(),
		ZoneParameter(),
		SegmentParameter(),
		FadeParameter(
			Strings.Actions.ToggleLights.Fade.Label(),
			Strings.Actions.ToggleLights.Fade.Description(),
			250),
	];

	public TimeSpan StatePollInterval => TimeSpan.FromSeconds(2);

	public TimeSpan IconPollInterval => TimeSpan.FromSeconds(2);

	public override IActionExecutor CreateExecutor() => new Executor(lighting);

	public Task<ActionStateSnapshot?> GetActionStateAsync(
		IReadOnlyDictionary<string, object?> parameters,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		var windows = Resolve(OpenRgbParameters.Strict(parameters));
		var active = windows.Count == 0
			? StateUnavailable
			: SwatchIcon.IsLit(windows) ? StateOn : StateOff;

		ActionStateSnapshot snapshot = new(
			[
				new ActionStateDefinition(StateOn, MacroDeckStrings.States.On())
				{
					DefaultAppearance = new ActionStateAppearance { BackgroundColor = "#2f855a" },
				},
				new ActionStateDefinition(StateOff, MacroDeckStrings.States.Off())
				{
					DefaultAppearance = new ActionStateAppearance { BackgroundColor = "#2b2f38" },
				},
				new ActionStateDefinition(StateUnavailable, MacroDeckStrings.States.Unavailable())
				{
					DefaultAppearance = new ActionStateAppearance { BackgroundColor = "#4a5568", LabelColor = "#cbd5e0" },
				},
			],
			active);

		return Task.FromResult<ActionStateSnapshot?>(snapshot);
	}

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
			var fade = OpenRgbParameters.Milliseconds(context.Parameters, OpenRgbParameters.Fade, 250);
			var device = OpenRgbParameters.FindDevice(lighting.Connections, context.Parameters);

			var lightsOn = await lighting.ToggleLightsAsync(
				OpenRgbParameters.ServerAlias(context.Parameters),
				OpenRgbParameters.ParseScope(context.Parameters),
				device?.Device.Index ?? -1,
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Zone, -1),
				OpenRgbParameters.NumberOrDefault(context.Parameters, OpenRgbParameters.Segment, -1),
				fade,
				context.CancellationToken).ConfigureAwait(false);

			return ActionResult.Success(lightsOn ? StateOn : StateOff);
		}
	}
}

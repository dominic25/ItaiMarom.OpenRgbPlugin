using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// Stops every effect the OpenRGB Effects Plugin is running, so the deck owns the LEDs. The action reports
/// the effects it could not stop instead of claiming success: the plugin's SDK stops only the first page
/// with a given name, so a duplicated page keeps running.
/// </summary>
public sealed class StopEffectsAction(OpenRgbConnectionManager connections, EffectsService effects)
	: OpenRgbAction(connections)
{
	public override string Id => "stop-effects";

	public override LocalizedText Name => Strings.Actions.StopEffects.Name();

	public override LocalizedText Description => Strings.Actions.StopEffects.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ActionParameter.DynamicChoice(
			EffectsProfileParameter,
			label: Strings.Actions.StopEffects.Profile.Label(),
			description: Strings.Actions.StopEffects.Profile.Description(),
			placeholder: Strings.Actions.StopEffects.Profile.Placeholder(),
			required: false),
	];

	/// <summary>A lighting profile saved while no effect was running; loading it stops them all.</summary>
	public const string EffectsProfileParameter = "profile";

	public override IActionExecutor CreateExecutor() => new Executor(effects);

	private sealed class Executor(EffectsService effects) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var serverAlias = OpenRgbParameters.ServerAlias(context.Parameters);
			var profile = OpenRgbParameters.Text(context.Parameters, EffectsProfileParameter);

			var result = await effects
				.StopAllAsync(serverAlias, string.IsNullOrWhiteSpace(profile) ? null : profile, context.CancellationToken)
				.ConfigureAwait(false);

			if (!result.PluginFound)
			{
				return ActionResult.Accepted(Strings.Actions.StopEffects.NoPlugin());
			}

			return result.Complete
				? ActionResult.Success()
				: ActionResult.Accepted(Strings.Actions.StopEffects.Partial(string.Join(", ", result.Remaining.Distinct(StringComparer.Ordinal))));
		}
	}
}

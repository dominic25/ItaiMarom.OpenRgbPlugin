using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Starts the effects the plugin stopped, putting the lighting back the way it was.</summary>
public sealed class ResumeEffectsAction(OpenRgbConnectionManager connections, EffectsService effects)
	: OpenRgbAction(connections)
{
	public override string Id => "resume-effects";

	public override LocalizedText Name => Strings.Actions.ResumeEffects.Name();

	public override LocalizedText Description => Strings.Actions.ResumeEffects.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } = [ServerParameter()];

	public override IActionExecutor CreateExecutor() => new Executor(effects);

	private sealed class Executor(EffectsService effects) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var serverAlias = OpenRgbParameters.ServerAlias(context.Parameters);

			if (!effects.HasSuspended(serverAlias))
			{
				return ActionResult.Accepted(Strings.Actions.ResumeEffects.NothingToResume());
			}

			await effects.ResumeAsync(serverAlias, context.CancellationToken).ConfigureAwait(false);
			return ActionResult.Success();
		}
	}
}

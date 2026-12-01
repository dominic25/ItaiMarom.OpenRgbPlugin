using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>
/// Shared shape for every action here. Each one answers its own dynamic pickers from the connection
/// manager's cached state, so an offline server yields an empty list instead of a hung editor.
/// </summary>
public abstract class OpenRgbAction(OpenRgbConnectionManager connections) : IActionDefinition, IDynamicOptionsActionDefinition
{
	protected OpenRgbConnectionManager Connections { get; } = connections;

	public abstract string Id { get; }

	public abstract LocalizedText Name { get; }

	public abstract LocalizedText Description { get; }

	public abstract IReadOnlyList<ActionParameter> Parameters { get; }

	public MacroDeckPlatform Platforms => MacroDeckPlatform.All;

	public abstract IActionExecutor CreateExecutor();

	public Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(DynamicOptions.For(context.ParameterName, OpenRgbParameters.Strict(context.CurrentParameters), Connections));
	}

	protected static ActionParameter ServerParameter()
	{
		return ActionParameter.DynamicChoice(
			OpenRgbParameters.Server,
			label: Strings.Parameters.Server.Label(),
			description: Strings.Parameters.Server.Description(),
			required: false);
	}

	protected static ActionParameter ScopeParameter()
	{
		return ActionParameter.Choice(
			OpenRgbParameters.Scope,
			[
				new ActionParameterOption { Value = OpenRgbParameters.ScopeAll, Label = Strings.Options.Scope.All() },
				new ActionParameterOption { Value = OpenRgbParameters.ScopeDevice, Label = Strings.Options.Scope.Device() },
				new ActionParameterOption { Value = OpenRgbParameters.ScopeZone, Label = Strings.Options.Scope.Zone() },
				new ActionParameterOption { Value = OpenRgbParameters.ScopeSegment, Label = Strings.Options.Scope.Segment() },
			],
			label: Strings.Parameters.Scope.Label(),
			description: Strings.Parameters.Scope.Description(),
			defaultValue: OpenRgbParameters.ScopeAll);
	}

	protected static ActionParameter DeviceParameter()
	{
		return ActionParameter.DynamicChoice(
			OpenRgbParameters.Device,
			label: Strings.Parameters.Device.Label(),
			description: Strings.Parameters.Device.Description(),
			placeholder: Strings.Parameters.Device.Placeholder())
			.OnlyWhen(OpenRgbParameters.Scope, OpenRgbParameters.ScopeDevice, OpenRgbParameters.ScopeZone, OpenRgbParameters.ScopeSegment);
	}

	protected static ActionParameter ZoneParameter()
	{
		return ActionParameter.DynamicChoice(
			OpenRgbParameters.Zone,
			label: Strings.Parameters.Zone.Label(),
			description: Strings.Parameters.Zone.Description(),
			placeholder: Strings.Parameters.Zone.Placeholder())
			.OnlyWhen(OpenRgbParameters.Scope, OpenRgbParameters.ScopeZone, OpenRgbParameters.ScopeSegment);
	}

	protected static ActionParameter SegmentParameter()
	{
		return ActionParameter.DynamicChoice(
			OpenRgbParameters.Segment,
			label: Strings.Parameters.Segment.Label(),
			description: Strings.Parameters.Segment.Description(),
			placeholder: Strings.Parameters.Segment.Placeholder())
			.OnlyWhen(OpenRgbParameters.Scope, OpenRgbParameters.ScopeSegment);
	}

	protected static ActionParameter FadeParameter(LocalizedText label, LocalizedText description, int defaultMilliseconds)
	{
		return ActionParameter.Duration(
			OpenRgbParameters.Fade,
			label: label,
			description: description,
			min: 0,
			max: 5000,
			defaultMilliseconds: defaultMilliseconds);
	}
}

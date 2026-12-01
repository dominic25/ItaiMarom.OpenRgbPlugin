using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;

namespace ItaiMarom.OpenRgbPlugin.Actions;

/// <summary>Loads a saved .orp profile on the chosen server.</summary>
public sealed class LoadProfileAction(OpenRgbConnectionManager connections)
	: OpenRgbAction(connections), IStateProviderActionDefinition
{
	public override string Id => "load-profile";

	public override LocalizedText Name => Strings.Actions.LoadProfile.Name();

	public override LocalizedText Description => Strings.Actions.LoadProfile.Description();

	public override IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ServerParameter(),
		ActionParameter.DynamicChoice(
			OpenRgbParameters.Profile,
			label: Strings.Actions.LoadProfile.Profile.Label(),
			description: Strings.Actions.LoadProfile.Profile.Description(),
			placeholder: Strings.Actions.LoadProfile.Profile.Placeholder(),
			required: true),
	];

	/// <summary>The active profile can change inside OpenRGB too, so the button re-reads it often.</summary>
	public TimeSpan StatePollInterval => TimeSpan.FromSeconds(3);

	public override IActionExecutor CreateExecutor() => new Executor(Connections);

	/// <summary>Marks the button active while its profile is the one OpenRGB reports as loaded.</summary>
	public Task<ActionStateSnapshot?> GetActionStateAsync(
		IReadOnlyDictionary<string, object?> parameters,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		var values = OpenRgbParameters.Strict(parameters);
		var profile = OpenRgbParameters.Text(values, OpenRgbParameters.Profile);
		var connection = Connections.Resolve(OpenRgbParameters.ServerAlias(values));

		ActionStateSnapshot? snapshot = string.IsNullOrWhiteSpace(profile) || connection is null
			? null
			: connection.Profiles.Count == 0 && connection.ActiveProfile is null
				? null
				: new ActionStateSnapshot(
					[
						new ActionStateDefinition("active", MacroDeckStrings.States.Active())
						{
							DefaultAppearance = new ActionStateAppearance { BackgroundColor = "#2f855a" },
						},
						new ActionStateDefinition("idle", MacroDeckStrings.States.Inactive())
						{
							DefaultAppearance = new ActionStateAppearance { BackgroundColor = "#3a3f4b" },
						},
					],
					string.Equals(connection.ActiveProfile, profile, StringComparison.OrdinalIgnoreCase) ? "active" : "idle");

		return Task.FromResult(snapshot);
	}

	private sealed class Executor(OpenRgbConnectionManager connections) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			var profile = OpenRgbParameters.Text(context.Parameters, OpenRgbParameters.Profile);

			if (string.IsNullOrWhiteSpace(profile))
			{
				return ActionResult.Failed(ActionErrorCodes.InvalidParameter, Strings.Actions.LoadProfile.NoProfile());
			}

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
				await connections.LoadProfileAsync(connection.Endpoint.Alias, profile, context.CancellationToken).ConfigureAwait(false);
				return ActionResult.Success();
			}
			catch (OpenRgbConnectionException exception)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConnected, exception.Message);
			}
		}
	}
}

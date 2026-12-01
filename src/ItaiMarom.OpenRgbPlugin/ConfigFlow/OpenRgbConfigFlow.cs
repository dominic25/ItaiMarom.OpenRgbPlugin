using System.Globalization;
using MacroDeck.Localization;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Protocol;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.ConfigFlow;

/// <summary>
/// One step per server. The step verifies that OpenRGB actually answers before it saves, because a
/// configuration that only looks right turns into an integration issue the user cannot act on.
/// </summary>
public sealed class OpenRgbConfigFlow(ILogger logger) : IConfigFlow
{
	private const string ConnectionStepId = "connection";

	private readonly ILogger _logger = logger.ForContext<OpenRgbConfigFlow>();

	public Task<ConfigFlowResult> StartAsync(IConfigFlowContext context, CancellationToken cancellationToken)
	{
		_ = context;
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(ConfigFlowResult.Step(ConnectionStep()));
	}

	public async Task<ConfigFlowResult> SubmitAsync(
		string stepId,
		IReadOnlyDictionary<string, object?> input,
		IConfigFlowContext context,
		CancellationToken cancellationToken)
	{
		_ = context;
		cancellationToken.ThrowIfCancellationRequested();

		if (!string.Equals(stepId, ConnectionStepId, StringComparison.Ordinal))
		{
			return ConfigFlowResult.Error(ConnectionStep(), Strings.Setup.Server.CannotConnect(OpenRgbSettings.DefaultHost));
		}

		var endpoint = OpenRgbSettings.CreateEndpoint(
			Read(input, OpenRgbSettings.AliasKey),
			Read(input, OpenRgbSettings.HostKey),
			Read(input, OpenRgbSettings.PortKey),
			Read(input, OpenRgbSettings.AutoConnectKey));

		var unreachable = await ProbeAsync(endpoint, cancellationToken).ConfigureAwait(false);

		if (unreachable is not null)
		{
			_logger.Information("Setup could not reach OpenRGB at {Address}: {Reason}", endpoint.Address, unreachable);
			return ConfigFlowResult.Error(
				ConnectionStep(),
				Strings.Setup.Server.CannotConnect(endpoint.Address));
		}

		return ConfigFlowResult.Complete(
			$"{endpoint.Alias} ({endpoint.Address})",
			new Dictionary<string, ConfigFlowValue>(StringComparer.Ordinal)
			{
				[OpenRgbSettings.AliasKey] = ConfigFlowValue.Plain(endpoint.Alias),
				[OpenRgbSettings.HostKey] = ConfigFlowValue.Plain(endpoint.Host),
				[OpenRgbSettings.PortKey] = ConfigFlowValue.Plain(endpoint.Port.ToString(CultureInfo.InvariantCulture)),
				[OpenRgbSettings.AutoConnectKey] = ConfigFlowValue.Plain(endpoint.AutoConnect.ToString()),
			});
	}

	private async Task<string?> ProbeAsync(ServerEndpoint endpoint, CancellationToken cancellationToken)
	{
		using var client = new OpenRgbClient(endpoint.Host, endpoint.Port, "Macro Deck setup", TimeSpan.FromSeconds(3), _logger);

		try
		{
			await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
			return null;
		}
		catch (Exception exception) when (exception is OpenRgbConnectionException)
		{
			return exception.Message;
		}
	}

	private static string? Read(IReadOnlyDictionary<string, object?> input, string key)
	{
		return input.TryGetValue(key, out var value) ? value?.ToString() : null;
	}

	private static ConfigFlowStep ConnectionStep()
	{
		return new ConfigFlowStep
		{
			StepId = ConnectionStepId,
			Title = Strings.Setup.Server.Title(),
			Description = Strings.Setup.Server.Description(),
			Fields =
			[
				ActionParameter.Text(
					OpenRgbSettings.AliasKey,
					label: Strings.Setup.Server.Alias.Label(),
					description: Strings.Setup.Server.Alias.Description(),
					placeholder: Strings.Setup.Server.Alias.Placeholder(),
					defaultValue: OpenRgbSettings.DefaultAlias),
				ActionParameter.Text(
					OpenRgbSettings.HostKey,
					label: Strings.Setup.Server.Host.Label(),
					description: Strings.Setup.Server.Host.Description(),
					placeholder: Strings.Setup.Server.Host.Placeholder(),
					defaultValue: OpenRgbSettings.DefaultHost,
					required: true),
				ActionParameter.Number(
					OpenRgbSettings.PortKey,
					label: Strings.Setup.Server.Port.Label(),
					description: Strings.Setup.Server.Port.Description(),
					min: 1,
					max: 65535,
					step: 1,
					defaultValue: OpenRgbProtocol.DefaultPort,
					required: true),
				ActionParameter.Toggle(
					OpenRgbSettings.AutoConnectKey,
					label: Strings.Setup.Server.AutoConnect.Label(),
					description: Strings.Setup.Server.AutoConnect.Description(),
					defaultValue: true),
			],
		};
	}
}

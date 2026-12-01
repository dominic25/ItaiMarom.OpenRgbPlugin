using MacroDeck.Plugin.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ItaiMarom.OpenRgbPlugin.Ambient;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using ItaiMarom.OpenRgbPlugin.Lighting;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin;

/// <summary>
/// Wires the integration and the services it owns into the plugin host. Everything here is a singleton on
/// purpose: the connections and the device cache are the plugin's shared state, and the host dispatches
/// invocations concurrently against them.
/// </summary>
internal static class Composition
{
	public static PluginHostBuilder Register(PluginHostBuilder builder)
	{
		builder.Services.AddSingleton<DeviceStateCache>();

		builder.Services.AddSingleton(services => new OpenRgbConnectionManager(
			services.GetRequiredService<ILogger>()));

		builder.Services.AddSingleton(services => new TransitionEngine(
			services.GetRequiredService<ILogger>()));

		builder.Services.AddSingleton(services => new EffectsService(
			services.GetRequiredService<OpenRgbConnectionManager>(),
			services.GetRequiredService<ILogger>()));

		builder.Services.AddSingleton(services => new LightingService(
			services.GetRequiredService<OpenRgbConnectionManager>(),
			services.GetRequiredService<DeviceStateCache>(),
			services.GetRequiredService<TransitionEngine>(),
			services.GetRequiredService<EffectsService>(),
			services.GetRequiredService<ILogger>()));

		builder.Services.AddSingleton(services => new VariableThrottle(
			services.GetRequiredService<ILogger>()));

		builder.Services.AddSingleton(services => new AmbientSyncService(
			services.GetRequiredService<LightingService>(),
			services.GetRequiredService<ILogger>()));

		return builder.RegisterIntegration(services => new PluginIntegration(
			services.GetRequiredService<OpenRgbConnectionManager>(),
			services.GetRequiredService<LightingService>(),
			services.GetRequiredService<VariableThrottle>(),
			services.GetRequiredService<AmbientSyncService>(),
			services.GetRequiredService<EffectsService>(),
			services.GetRequiredService<ILogger>()));
	}
}

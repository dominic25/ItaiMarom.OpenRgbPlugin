using ItaiMarom.OpenRgbPlugin;
using ItaiMarom.OpenRgbPlugin.Actions;
using ItaiMarom.OpenRgbPlugin.Ambient;
using ItaiMarom.OpenRgbPlugin.Connection;
using ItaiMarom.OpenRgbPlugin.Effects;
using ItaiMarom.OpenRgbPlugin.Lighting;
using ItaiMarom.OpenRgbPlugin.Protocol;
using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using MacroDeck.Sdk.MusicPlayer;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ItaiMarom.OpenRgbPlugin.Tests;

/// <summary>
/// Album art sync is the one feature that depends on another integration being configured, so the host's
/// music player API is faked while the lighting side runs for real against the fake server.
/// </summary>
[TestFixture]
public sealed class AmbientTests
{
	[Test]
	public async Task Applying_once_paints_the_album_color()
	{
		await using var fixture = await AmbientFixture.StartAsync("#3366ff");

		var outcome = await fixture.Ambient.ApplyOnceAsync(
			new AmbientTarget("local", TargetScope.All, -1, -1, -1, TimeSpan.Zero),
			CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.True);
		Assert.That(await Wait.UntilAsync(() => fixture.Server.LedWrites.Count > 0, TimeSpan.FromSeconds(2)), Is.True);
		Assert.That(fixture.Server.LedWrites[^1][0], Is.EqualTo(new RgbColor(0x33, 0x66, 0xFF)));
	}

	[Test]
	public async Task Applying_once_without_a_music_player_fails_instead_of_writing_black()
	{
		await using var fixture = await AmbientFixture.StartAsync(null);

		var outcome = await fixture.Ambient.ApplyOnceAsync(
			new AmbientTarget("local", TargetScope.All, -1, -1, -1, TimeSpan.Zero),
			CancellationToken.None);

		Assert.That(outcome.Succeeded, Is.False);
		Assert.That(fixture.Server.LedWrites, Is.Empty);
	}

	[Test]
	public async Task Starting_and_stopping_reports_its_state()
	{
		await using var fixture = await AmbientFixture.StartAsync("#102030");

		fixture.Ambient.Start(new AmbientTarget("local", TargetScope.All, -1, -1, -1, TimeSpan.Zero));
		Assert.That(fixture.Ambient.IsRunning, Is.True);

		await fixture.Ambient.StopAsync();
		Assert.That(fixture.Ambient.IsRunning, Is.False);
	}

	[Test]
	public async Task The_running_sync_follows_a_track_change()
	{
		await using var fixture = await AmbientFixture.StartAsync("#ff0000");
		fixture.Ambient.Start(new AmbientTarget("local", TargetScope.All, -1, -1, -1, TimeSpan.Zero));

		Assert.That(
			await Wait.UntilAsync(
				() => fixture.Server.LedWrites.Count > 0 && fixture.Server.LedWrites[^1][0] == new RgbColor(255, 0, 0),
				TimeSpan.FromSeconds(5)),
			Is.True);

		fixture.Music.SetAlbumColor("fake", "#00ff00");

		Assert.That(
			await Wait.UntilAsync(
				() => fixture.Server.LedWrites[^1][0] == new RgbColor(0, 255, 0),
				TimeSpan.FromSeconds(8)),
			Is.True);
	}

	[Test]
	public async Task A_deck_button_starts_and_stops_the_sync()
	{
		await using var server = new FakeOpenRgbServer();
		server.AddDevice("Strip", 2);
		await using var harness = PluginTestHarness.Create(builder => Composition.Register(builder)
			.UseLocalization(Strings.LocalizationCatalog));

		var entry = harness.Context.Config.AddEntry("local");
		harness.Context.Config.SeedString(entry, OpenRgbPlugin.ConfigFlow.OpenRgbSettings.AliasKey, "local");
		harness.Context.Config.SeedString(entry, OpenRgbPlugin.ConfigFlow.OpenRgbSettings.HostKey, "127.0.0.1");
		harness.Context.Config.SeedString(
			entry,
			OpenRgbPlugin.ConfigFlow.OpenRgbSettings.PortKey,
			server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
		harness.Context.MusicPlayers.Set([new MusicPlayerInstanceSnapshot { Id = "fake", ProviderId = "fake", DisplayName = "Fake player" }]);
		harness.Context.MusicPlayers.SetAlbumColor("fake", "#8a2be2");

		await harness.InitializeIntegrationsAsync();
		Assert.That(
			await Wait.UntilAsync(
				() => harness.Services.GetRequiredService<OpenRgbConnectionManager>().IsConnected,
				TimeSpan.FromSeconds(5)),
			Is.True,
			"the plugin never connected to the fake server");

		var ambient = harness.Services.GetRequiredService<AmbientSyncService>();
		var started = await harness.Actions.ExecuteAsync(
			"start-ambient",
			new Dictionary<string, object?> { ["server"] = "local", ["scope"] = "all", ["fade"] = 0 });

		Assert.That(started.Succeeded, Is.True);
		Assert.That(ambient.IsRunning, Is.True);
		Assert.That(
			await Wait.UntilAsync(() => server.LedWrites.Count > 0, TimeSpan.FromSeconds(6)),
			Is.True);

		var stopped = await harness.Actions.ExecuteAsync("stop-ambient", new Dictionary<string, object?>());

		Assert.That(stopped.Succeeded, Is.True);
		Assert.That(ambient.IsRunning, Is.False);
	}

	private sealed class AmbientFixture : IAsyncDisposable
	{
		private AmbientFixture(FakeOpenRgbServer server, FakeMusicPlayerApi music, OpenRgbConnectionManager connections, AmbientSyncService ambient)
		{
			Server = server;
			Music = music;
			Connections = connections;
			Ambient = ambient;
		}

		public FakeOpenRgbServer Server { get; }

		public FakeMusicPlayerApi Music { get; }

		public OpenRgbConnectionManager Connections { get; }

		public AmbientSyncService Ambient { get; }

		public static async Task<AmbientFixture> StartAsync(string? albumColor)
		{
			var server = new FakeOpenRgbServer();
			server.AddDevice("Strip", 3);

			var log = TestLog.Create();
			var music = new FakeMusicPlayerApi();

			if (albumColor is not null)
			{
				music.Set([new MusicPlayerInstanceSnapshot { Id = "fake", ProviderId = "fake", DisplayName = "Fake player" }]);
				music.SetAlbumColor("fake", albumColor);
			}

			var connections = new OpenRgbConnectionManager(log);
			var transitions = new TransitionEngine(log);
			var effects = new EffectsService(connections, log);
			var lighting = new LightingService(connections, new DeviceStateCache(), transitions, effects, log);
			var ambient = new AmbientSyncService(lighting, log);
			ambient.Attach(music);

			await connections.ConfigureAsync(
				[new ServerEndpoint("local", "127.0.0.1", server.Port, true)],
				CancellationToken.None);

			if (!await Wait.UntilAsync(() => connections.IsConnected, TimeSpan.FromSeconds(5)))
			{
				throw new InvalidOperationException("The fake server never connected.");
			}

			return new AmbientFixture(server, music, connections, ambient);
		}

		public async ValueTask DisposeAsync()
		{
			await Ambient.DisposeAsync();
			await Connections.DisposeAsync();
			await Server.DisposeAsync();
		}
	}
}

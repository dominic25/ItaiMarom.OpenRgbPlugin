using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Serilog;

namespace ItaiMarom.OpenRgbPlugin.Protocol;

/// <summary>
/// One TCP connection to an OpenRGB SDK server. Requests are serialised because the protocol is a
/// request/reply stream with unsolicited pushes mixed in: the reader keeps reading until the packet id it
/// asked for arrives, and hands the pushes to the owner instead of mistaking them for the reply.
/// </summary>
public sealed class OpenRgbClient : IDisposable
{
	private readonly string _host;
	private readonly int _port;
	private readonly string _clientName;
	private readonly TimeSpan _timeout;
	private readonly ILogger _logger;
	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly List<Push> _pushes = [];

	private TcpClient? _tcp;
	private NetworkStream? _stream;
	private int _protocolVersion = OpenRgbProtocol.ClientProtocolVersion;

	public OpenRgbClient(string host, int port, string clientName, TimeSpan timeout, ILogger logger)
	{
		_host = host;
		_port = port;
		_clientName = clientName;
		_timeout = timeout;
		_logger = logger.ForContext<OpenRgbClient>();
	}

	/// <summary>The version both ends settled on; a device description only parses with the right one.</summary>
	public int ProtocolVersion => _protocolVersion;

	public bool IsConnected => _stream is not null;

	public string Host => _host;

	public int Port => _port;

	/// <summary>Raised when the server announces that devices were added, removed or rescanned.</summary>
	public event EventHandler? DeviceListUpdated;

	/// <summary>Raised when the server reports a different active profile, with its name if known.</summary>
	public event EventHandler<string>? ActiveProfileChanged;

	/// <summary>Raised when the socket died outside a request, so the owner can start its reconnect loop.</summary>
	public event EventHandler<string>? ConnectionLost;

	public async Task ConnectAsync(CancellationToken cancellationToken = default)
	{
		if (IsConnected)
		{
			return;
		}

		DisposeSocket();

		var tcp = new TcpClient { NoDelay = true };

		try
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(_timeout);
			await tcp.ConnectAsync(_host, _port, timeout.Token).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is SocketException or OperationCanceledException)
		{
			tcp.Dispose();
			throw new OpenRgbConnectionException(
				$"OpenRGB at {_host}:{_port} did not accept a connection.",
				exception);
		}

		_tcp = tcp;
		_stream = tcp.GetStream();

		try
		{
			await NegotiateAsync(cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			DisposeSocket();
			throw;
		}
	}

	public void Disconnect() => DisposeSocket();

	public async Task<int> GetControllerCountAsync(CancellationToken cancellationToken = default)
	{
		using var gate = await EnterAsync(cancellationToken).ConfigureAwait(false);
		return await ReadCountAsync(cancellationToken).ConfigureAwait(false);
	}

	public async Task<IReadOnlyList<OpenRgbDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
	{
		using var gate = await EnterAsync(cancellationToken).ConfigureAwait(false);
		var count = await ReadCountAsync(cancellationToken).ConfigureAwait(false);
		var devices = new List<OpenRgbDevice>(count);

		// A client below protocol 6 has to repeat its own version on every controller-data request, or the
		// server answers with a protocol 0 description that has no vendor string and no brightness.
		var version = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(version, (uint)_protocolVersion);

		for (var index = 0; index < count; index++)
		{
			var body = await RequestAsync(OpenRgbProtocol.PacketRequestControllerData, version, index, cancellationToken)
				.ConfigureAwait(false);
			devices.Add(OpenRgbProtocol.ReadDeviceDescription(body, index));
		}

		return devices;
	}

	/// <summary>The server-side plugins OpenRGB reports, e.g. the effects plugin.</summary>
	public async Task<IReadOnlyList<OpenRgbPluginInfo>> GetPluginsAsync(CancellationToken cancellationToken = default)
	{
		using var gate = await EnterAsync(cancellationToken).ConfigureAwait(false);
		var body = await RequestAsync(OpenRgbProtocol.PacketRequestPlugins, [], 0, cancellationToken).ConfigureAwait(false);
		return OpenRgbProtocol.ReadPluginList(body);
	}

	/// <summary>Asks a plugin a question; the reply carries the same packet id.</summary>
	public async Task<byte[]> RequestPluginAsync(int pluginIndex, byte[] payload, CancellationToken cancellationToken = default)
	{
		using var gate = await EnterAsync(cancellationToken).ConfigureAwait(false);
		return await RequestAsync(OpenRgbProtocol.PacketPluginSpecific, payload, pluginIndex, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Sends a plugin a command it does not answer, such as starting or stopping an effect.</summary>
	public Task SendPluginAsync(int pluginIndex, byte[] payload, CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildPacket(OpenRgbProtocol.PacketPluginSpecific, payload, pluginIndex), cancellationToken);
	}

	public async Task<IReadOnlyList<string>> GetProfilesAsync(CancellationToken cancellationToken = default)
	{
		using var gate = await EnterAsync(cancellationToken).ConfigureAwait(false);
		var body = await RequestAsync(OpenRgbProtocol.PacketGetProfileList, [], 0, cancellationToken).ConfigureAwait(false);
		return OpenRgbProtocol.ReadProfileList(body);
	}

	/// <summary>The profile the server currently has loaded, or null when it reports none.</summary>
	public async Task<string?> GetActiveProfileAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			using var gate = await EnterAsync(cancellationToken).ConfigureAwait(false);
			var body = await RequestAsync(OpenRgbProtocol.PacketGetActiveProfile, [], 0, cancellationToken)
				.ConfigureAwait(false);
			var name = Encoding.UTF8.GetString(body).TrimEnd('\0');
			return string.IsNullOrEmpty(name) ? null : name;
		}
		catch (OpenRgbConnectionException)
		{
			// A server that predates the packet answers nothing at all; an unknown profile is not an error.
			return null;
		}
	}

	public Task UpdateLedsAsync(int deviceIndex, ReadOnlySpan<RgbColor> colors, CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildUpdateLeds(colors, deviceIndex), cancellationToken);
	}

	public Task UpdateZoneLedsAsync(int deviceIndex, int zoneIndex, ReadOnlySpan<RgbColor> colors, CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildUpdateZoneLeds(zoneIndex, colors, deviceIndex), cancellationToken);
	}

	public Task SetCustomModeAsync(int deviceIndex, CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildPacket(OpenRgbProtocol.PacketSetCustomMode, [], deviceIndex), cancellationToken);
	}

	public Task UpdateModeAsync(int deviceIndex, int modeIndex, OpenRgbMode mode, uint? brightness = null, CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildUpdateMode(modeIndex, mode, deviceIndex, brightness), cancellationToken);
	}

	public Task LoadProfileAsync(string profileName, CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildStringPacket(OpenRgbProtocol.PacketLoadProfile, profileName), cancellationToken);
	}

	public Task SaveProfileAsync(string profileName, CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildStringPacket(OpenRgbProtocol.PacketSaveProfile, profileName), cancellationToken);
	}

	public Task RescanDevicesAsync(CancellationToken cancellationToken = default)
	{
		return SendAsync(OpenRgbProtocol.BuildPacket(OpenRgbProtocol.PacketRequestRescan, []), cancellationToken);
	}

	/// <summary>
	/// Raises the pushes collected while the gate was held. The owner calls this after an operation, never
	/// from inside one: a handler that called back into this client would deadlock on the gate.
	/// </summary>
	public void FlushPushes()
	{
		Push[] pushes;

		lock (_pushes)
		{
			if (_pushes.Count == 0)
			{
				return;
			}

			pushes = [.. _pushes];
			_pushes.Clear();
		}

		foreach (var push in pushes)
		{
			switch (push.Kind)
			{
				case PushKind.DeviceListUpdated:
					DeviceListUpdated?.Invoke(this, EventArgs.Empty);
					break;
				case PushKind.ActiveProfileChanged:
					ActiveProfileChanged?.Invoke(this, push.Message);
					break;
				case PushKind.ConnectionLost:
					ConnectionLost?.Invoke(this, push.Message);
					break;
			}
		}
	}

	public void Dispose()
	{
		DisposeSocket();
		_gate.Dispose();
	}

	private async Task NegotiateAsync(CancellationToken cancellationToken)
	{
		var payload = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(payload, OpenRgbProtocol.ClientProtocolVersion);

		var announced = await RequestAsync(OpenRgbProtocol.PacketRequestProtocolVersion, payload, 0, cancellationToken)
			.ConfigureAwait(false);

		// The server answers with its own maximum; anything newer than this client speaks is ignored.
		var announcedVersion = announced.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(announced) : 0;
		_protocolVersion = (int)Math.Min(announcedVersion, OpenRgbProtocol.ClientProtocolVersion);

		await WriteAsync(
			OpenRgbProtocol.BuildStringPacket(OpenRgbProtocol.PacketSetClientName, _clientName),
			cancellationToken).ConfigureAwait(false);

		_logger.Debug("Connected to OpenRGB at {Host}:{Port} on protocol {Version}.", _host, _port, _protocolVersion);
	}

	private async Task<int> ReadCountAsync(CancellationToken cancellationToken)
	{
		var body = await RequestAsync(OpenRgbProtocol.PacketRequestControllerCount, [], 0, cancellationToken)
			.ConfigureAwait(false);
		return body.Length >= 4 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(body) : 0;
	}

	private async Task SendAsync(byte[] packet, CancellationToken cancellationToken)
	{
		using var gate = await EnterAsync(cancellationToken).ConfigureAwait(false);
		await WriteAsync(packet, cancellationToken).ConfigureAwait(false);
		FlushPushes();
	}

	private async Task<byte[]> RequestAsync(uint packetId, byte[] payload, int deviceIndex, CancellationToken cancellationToken)
	{
		await WriteAsync(OpenRgbProtocol.BuildPacket(packetId, payload, deviceIndex), cancellationToken).ConfigureAwait(false);

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var packet = await ReadPacketAsync(cancellationToken).ConfigureAwait(false);

			if (packet.PacketId == packetId)
			{
				return packet.Body;
			}

			RecordPush(packet.PacketId, packet.Body);
		}
	}

	private async Task WriteAsync(byte[] packet, CancellationToken cancellationToken)
	{
		var stream = _stream ?? throw new OpenRgbConnectionException("The OpenRGB connection is closed.");

		try
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(_timeout);
			await stream.WriteAsync(packet, timeout.Token).ConfigureAwait(false);
			await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
		{
			Lose(exception);
			throw new OpenRgbConnectionException("Sending to OpenRGB failed.", exception);
		}
	}

	private async Task<Packet> ReadPacketAsync(CancellationToken cancellationToken)
	{
		var stream = _stream ?? throw new OpenRgbConnectionException("The OpenRGB connection is closed.");
		var header = new byte[OpenRgbProtocol.HeaderSize];

		try
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(_timeout);

			await ReadExactlyAsync(stream, header, timeout.Token).ConfigureAwait(false);

			if (!header.AsSpan(0, 4).SequenceEqual(OpenRgbProtocol.Magic))
			{
				throw new OpenRgbProtocolException("OpenRGB sent a packet without the SDK magic.");
			}

			var deviceIndex = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
			var packetId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
			var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));

			if (size is < 0 or > 8 * 1024 * 1024)
			{
				throw new OpenRgbProtocolException($"OpenRGB announced an unusable packet size of {size} bytes.");
			}

			var body = new byte[size];
			await ReadExactlyAsync(stream, body, timeout.Token).ConfigureAwait(false);
			return new Packet(packetId, deviceIndex, body);
		}
		catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
		{
			Lose(exception);
			throw new OpenRgbConnectionException("Reading from OpenRGB failed.", exception);
		}
	}

	private static async Task ReadExactlyAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken cancellationToken)
	{
		var offset = 0;

		while (offset < buffer.Length)
		{
			var read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
			if (read == 0)
			{
				throw new IOException("OpenRGB closed the connection.");
			}

			offset += read;
		}
	}

	private void RecordPush(uint packetId, byte[] body)
	{
		lock (_pushes)
		{
			if (packetId == OpenRgbProtocol.PacketDeviceListUpdated)
			{
				_pushes.Add(new Push(PushKind.DeviceListUpdated, string.Empty));
			}
			else if (packetId == OpenRgbProtocol.PacketActiveProfileChanged)
			{
				_pushes.Add(new Push(PushKind.ActiveProfileChanged, Encoding.UTF8.GetString(body).TrimEnd('\0')));
			}
			else if (packetId is OpenRgbProtocol.PacketDetectionStarted
				or OpenRgbProtocol.PacketDetectionProgress
				or OpenRgbProtocol.PacketDetectionComplete)
			{
				_logger.Debug("OpenRGB device detection reported packet {PacketId}.", packetId);
			}
			else
			{
				_logger.Verbose("Ignored OpenRGB push {PacketId}.", packetId);
			}
		}
	}

	private void Lose(Exception exception)
	{
		DisposeSocket();

		lock (_pushes)
		{
			_pushes.Add(new Push(PushKind.ConnectionLost, exception.Message));
		}
	}

	private async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
	{
		if (!IsConnected)
		{
			throw new OpenRgbConnectionException("The OpenRGB connection is closed.");
		}

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(_timeout);

		try
		{
			await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
		{
			throw new OpenRgbConnectionException("OpenRGB did not answer in time.", exception);
		}

		return new Gate(_gate);
	}

	private void DisposeSocket()
	{
		var stream = _stream;
		var tcp = _tcp;

		_stream = null;
		_tcp = null;

		try
		{
			stream?.Dispose();
		}
		catch (IOException)
		{
		}

		tcp?.Dispose();
	}

	private readonly record struct Packet(uint PacketId, int DeviceIndex, byte[] Body);

	private enum PushKind
	{
		DeviceListUpdated,
		ActiveProfileChanged,
		ConnectionLost,
	}

	private sealed record Push(PushKind Kind, string Message);

	private sealed class Gate(SemaphoreSlim gate) : IDisposable
	{
		private readonly SemaphoreSlim _gate = gate;

		public void Dispose() => _gate.Release();
	}
}

/// <summary>Raised when OpenRGB cannot be reached or the socket fails mid-request.</summary>
public sealed class OpenRgbConnectionException(string message, Exception? inner = null) : Exception(message, inner)
{
	public OpenRgbConnectionException(string message) : this(message, null)
	{
	}
}

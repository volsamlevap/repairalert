using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ServisLegko.V3.Core.Domain;
using ServisLegko.V3.Core.Security;

namespace ServisLegko.V3.Core.Network;

/// <summary>Cross-platform master listener for authenticated manager connections.</summary>
public sealed class MasterConnectionServer : IAsyncDisposable
{
    public const int DefaultPort = MasterConnectionClient.DefaultPort;
    private readonly Func<IReadOnlyList<ServiceRequest>> _getRequests;
    private readonly PlatformCredentialStore _credentialStore;
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _trustedPeers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PortablePeerConnection> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<PortablePeerConnection, string> _authorizedConnections = new();
    private readonly HashSet<PortablePeerConnection> _connections = new();
    private readonly CancellationTokenSource _stopping = new();
    private TcpListener? _listener;
    private string? _pairCode;
    private DateTimeOffset _pairExpiresAt;
    private int _pairFailures;

    public event Action<bool>? RunningChanged;
    public event Action<string, WireMessage>? AuthorizedMessageReceived;
    public event Action<string>? PeerConnected;
    public event Action<string>? PeerDisconnected;
    public event Action<string>? SecurityEvent;

    public bool IsRunning => _listener is not null;
    public string? CurrentPairingCode
    {
        get { lock (_gate) return _pairCode is not null && DateTimeOffset.UtcNow < _pairExpiresAt ? _pairCode : null; }
    }

    public MasterConnectionServer(Func<IReadOnlyList<ServiceRequest>> getRequests,
        PlatformCredentialStore? credentialStore = null)
    {
        _getRequests = getRequests ?? throw new ArgumentNullException(nameof(getRequests));
        _credentialStore = credentialStore ?? new PlatformCredentialStore();
    }

    public string BeginPairing()
    {
        lock (_gate)
        {
            _pairCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            _pairExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
            _pairFailures = 0;
            return _pairCode;
        }
    }

    public Task StartAsync(IPAddress? address = null, int port = DefaultPort)
    {
        if (_listener is not null) return Task.CompletedTask;
        var listener = new TcpListener(address ?? IPAddress.Any, port);
        listener.Start();
        _listener = listener;
        try { RunningChanged?.Invoke(true); } catch { }
        _ = AcceptLoopAsync(listener, _stopping.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var listener = Interlocked.Exchange(ref _listener, null);
        if (listener is null) return;
        try { listener.Stop(); } catch { }
        PortablePeerConnection[] connections;
        lock (_gate) connections = _connections.ToArray();
        foreach (var connection in connections) connection.Disconnect();
        try { RunningChanged?.Invoke(false); } catch { }
        await Task.CompletedTask;
    }

    public async Task SendToPeerAsync(string peerId, WireMessage message, CancellationToken cancellationToken = default)
    {
        PortablePeerConnection connection;
        lock (_gate)
            if (!_peers.TryGetValue(peerId, out connection!) || !connection.IsConnected)
                throw new IOException("Менеджер не подключён.");
        await connection.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                var connection = new PortablePeerConnection(client);
                lock (_gate) _connections.Add(connection);
                connection.MessageReceived += message => _ = HandleMessageAsync(connection, message);
                connection.Disconnected += () => RemoveConnection(connection);
                connection.SignatureViolation += () => NotifySecurity("Неверная подпись сообщения.");
                _ = CloseUnauthenticatedAfterTimeoutAsync(connection, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) when (cancellationToken.IsCancellationRequested || !ReferenceEquals(listener, _listener)) { }
        catch (Exception exception) { NotifySecurity("Сетевой сервер остановился: " + exception.Message); }
    }

    private async Task HandleMessageAsync(PortablePeerConnection connection, WireMessage message)
    {
        try
        {
            string? peerId;
            lock (_gate) _authorizedConnections.TryGetValue(connection, out peerId);
            if (peerId is null)
            {
                await HandleAuthenticationAsync(connection, message).ConfigureAwait(false);
                return;
            }
            try { AuthorizedMessageReceived?.Invoke(peerId, message); } catch { }
        }
        catch (Exception exception)
        {
            NotifySecurity("Ошибка обработки сетевого сообщения: " + exception.Message);
            connection.Disconnect();
        }
    }

    private async Task HandleAuthenticationAsync(PortablePeerConnection connection, WireMessage message)
    {
        if (message.ProtocolVersion != 2 || string.IsNullOrWhiteSpace(message.ClientId) ||
            (message.Type != "hello" && message.Type != "pair"))
        {
            await FailAsync(connection, "version").ConfigureAwait(false);
            return;
        }

        byte[]? secret;
        lock (_gate) _trustedPeers.TryGetValue(message.ClientId, out secret);
        secret ??= _credentialStore.Read(PeerSecretKey(message.ClientId));
        if (secret is null)
        {
            if (message.Type == "hello")
            {
                await connection.SendAsync(new WireMessage { Type = "pair_required" }).ConfigureAwait(false);
                return;
            }
            await TryPairAsync(connection, message).ConfigureAwait(false);
            return;
        }
        if (message.Type != "hello" || !FixedEquals(message.Sig,
                PairingCryptography.HelloProof(secret, message.ClientId, message.Nonce)))
        {
            await FailAsync(connection, "unknown_device").ConfigureAwait(false);
            return;
        }
        Authorize(connection, message.ClientId, secret);
        var serverNonce = PairingCryptography.NewNonce();
        await connection.SendAsync(new WireMessage
        {
            Type = "hello_ok", ClientId = message.ClientId, Nonce = serverNonce,
            Sig = PairingCryptography.ServerProof(secret, message.Nonce, serverNonce)
        }).ConfigureAwait(false);
        await SendSnapshotAsync(connection).ConfigureAwait(false);
    }

    private async Task TryPairAsync(PortablePeerConnection connection, WireMessage message)
    {
        byte[]? secret = null;
        string reason;
        lock (_gate)
        {
            if (_pairCode is null || DateTimeOffset.UtcNow >= _pairExpiresAt)
            {
                _pairCode = null;
                reason = "code_inactive";
            }
            else
            {
                var candidate = PairingCryptography.DeriveSecret(_pairCode, message.ClientId);
                var expected = PairingCryptography.PairProof(candidate, message.ClientId, message.Nonce);
                if (FixedEquals(message.Sig, expected))
                {
                    secret = candidate;
                    _pairCode = null;
                    _pairFailures = 0;
                    reason = "";
                }
                else
                {
                    _pairFailures++;
                    reason = _pairFailures >= 5 ? "code_locked" : "bad_code";
                    if (_pairFailures >= 5) _pairCode = null;
                }
            }
        }
        if (secret is null)
        {
            await FailAsync(connection, reason).ConfigureAwait(false);
            return;
        }
        try { _credentialStore.Write(PeerSecretKey(message.ClientId), secret); }
        catch (Exception exception)
        {
            NotifySecurity("Не удалось сохранить сопряжение в системном хранилище: " + exception.Message);
            await FailAsync(connection, "credential_store_unavailable").ConfigureAwait(false);
            return;
        }
        lock (_gate) _trustedPeers[message.ClientId] = (byte[])secret.Clone();
        Authorize(connection, message.ClientId, secret);
        await connection.SendAsync(new WireMessage
        {
            Type = "pair_ok", ClientId = message.ClientId, Nonce = message.Nonce,
            Sig = PairingCryptography.PairOkProof(secret, message.ClientId, message.Nonce)
        }).ConfigureAwait(false);
        await SendSnapshotAsync(connection).ConfigureAwait(false);
    }

    private void Authorize(PortablePeerConnection connection, string peerId, byte[] secret)
    {
        PortablePeerConnection? previous;
        lock (_gate)
        {
            _trustedPeers[peerId] = (byte[])secret.Clone();
            _authorizedConnections[connection] = peerId;
            _peers.TryGetValue(peerId, out previous);
            _peers[peerId] = connection;
        }
        connection.SetSignKey(secret);
        if (previous is not null && !ReferenceEquals(previous, connection)) previous.Disconnect();
        try { PeerConnected?.Invoke(peerId); } catch { }
    }

    private async Task SendSnapshotAsync(PortablePeerConnection connection)
    {
        try
        {
            await connection.SendAsync(new WireMessage { Type = "job_sync_begin" }).ConfigureAwait(false);
            foreach (var request in _getRequests().OrderBy(item => item.CreatedAt))
            {
                if (!connection.IsConnected) return;
                await connection.SendAsync(new WireMessage
                {
                    Type = "job_info", JobId = request.Id, Text = request.CustomerDescription,
                    Client = request.CustomerName, Device = request.DeviceModel,
                    Serial = request.SerialOrImei ?? "", ClientId = request.RemotePeerId ?? "",
                    UserName = request.AssignedTo ?? "", Urgent = request.Urgent,
                    Status = request.Status switch
                    {
                        RequestStatus.InProgress or RequestStatus.Accepted => "accepted",
                        RequestStatus.Ready => "awaiting_report",
                        RequestStatus.Completed => "done",
                        _ => "waiting"
                    },
                    SentAt = request.CreatedAt?.UtcDateTime ?? DateTime.UtcNow,
                    Reason = request.AccessCode ?? ""
                }).ConfigureAwait(false);
            }
            await connection.SendAsync(new WireMessage { Type = "job_sync_end" }).ConfigureAwait(false);
        }
        catch (Exception exception) { NotifySecurity("Не удалось отправить снимок заявок: " + exception.Message); }
    }

    private static bool FixedEquals(string supplied, string expected)
    {
        var left = Encoding.UTF8.GetBytes(supplied ?? "");
        var right = Encoding.UTF8.GetBytes(expected ?? "");
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static string PeerSecretKey(string peerId) => "ServisLegko.3.0.Peer." + peerId;

    private static async Task FailAsync(PortablePeerConnection connection, string reason)
    {
        try
        {
            await connection.SendAsync(new WireMessage { Type = "auth_fail", Reason = reason }).ConfigureAwait(false);
            await Task.Delay(120).ConfigureAwait(false);
        }
        catch { }
        connection.Disconnect();
    }

    private async Task CloseUnauthenticatedAfterTimeoutAsync(PortablePeerConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
            lock (_gate)
                if (_authorizedConnections.ContainsKey(connection)) return;
            connection.Disconnect();
        }
        catch (OperationCanceledException) { }
    }

    private void RemoveConnection(PortablePeerConnection connection)
    {
        string? peerId = null;
        var removedCurrentPeer = false;
        lock (_gate)
        {
            _connections.Remove(connection);
            if (_authorizedConnections.Remove(connection, out peerId) &&
                _peers.TryGetValue(peerId, out var current) && ReferenceEquals(current, connection))
            {
                _peers.Remove(peerId);
                removedCurrentPeer = true;
            }
        }
        if (peerId is not null && removedCurrentPeer) try { PeerDisconnected?.Invoke(peerId); } catch { }
        connection.Dispose();
    }

    private void NotifySecurity(string message) { try { SecurityEvent?.Invoke(message); } catch { } }

    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        await StopAsync().ConfigureAwait(false);
        _stopping.Dispose();
    }
}

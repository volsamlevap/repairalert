using System.Net.Sockets;
using System.Threading.Channels;

namespace ServisLegko.V3.Core.Network;

/// <summary>Manager-side authenticated client for a v2.48/v3 master.</summary>
public sealed class MasterConnectionClient : IAsyncDisposable
{
    public const int DefaultPort = 47891;
    private PortablePeerConnection? _connection;
    private Channel<WireMessage>? _handshakeMessages;
    private bool _authorized;

    public event Action<WireMessage>? MessageReceived;
    public event Action? Disconnected;

    public bool IsAuthorized => _authorized && _connection?.IsConnected == true;

    public async Task<byte[]> ConnectAsync(
        string address,
        string clientId,
        string userName,
        string machineName,
        byte[]? savedSecret,
        Func<CancellationToken, Task<string?>> requestPairingCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("Введите IP или имя мастера.", nameof(address));
        if (_connection is not null) throw new InvalidOperationException("Уже выполняется подключение.");

        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(7));
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(address.Trim(), DefaultPort, connectTimeout.Token).ConfigureAwait(false);
            var connection = new PortablePeerConnection(tcp);
            _connection = connection;
            _handshakeMessages = Channel.CreateUnbounded<WireMessage>();
            connection.MessageReceived += OnWireMessage;
            connection.Disconnected += OnDisconnected;
            using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            handshakeTimeout.CancelAfter(TimeSpan.FromMinutes(1));

            var clientNonce = PairingCryptography.NewNonce();
            var hello = WireMessage.Hello(clientId, userName, machineName);
            hello.Nonce = clientNonce;
            if (savedSecret is not null)
                hello.Sig = PairingCryptography.HelloProof(savedSecret, clientId, clientNonce);
            await connection.SendAsync(hello, handshakeTimeout.Token).ConfigureAwait(false);

            var response = await ReadHandshakeMessageAsync(handshakeTimeout.Token).ConfigureAwait(false);
            if (response.Type == "hello_ok")
            {
                if (savedSecret is null || response.Sig != PairingCryptography.ServerProof(savedSecret, clientNonce, response.Nonce))
                    throw new InvalidDataException("Мастер прислал неверное подтверждение безопасности. Повторите сопряжение.");
                connection.SetSignKey(savedSecret);
                _authorized = true;
                return (byte[])savedSecret.Clone();
            }

            if (response.Type == "auth_fail")
                throw new InvalidOperationException(AuthFailure(response.Reason));
            if (response.Type != "pair_required")
                throw new InvalidDataException("Неожиданный ответ мастера: " + response.Type);

            var code = await requestPairingCode(handshakeTimeout.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(code)) throw new OperationCanceledException("Сопряжение отменено.");
            var secret = PairingCryptography.DeriveSecret(code, clientId);
            var pairNonce = PairingCryptography.NewNonce();
            await connection.SendAsync(WireMessage.Pair(clientId, userName, machineName, pairNonce,
                PairingCryptography.PairProof(secret, clientId, pairNonce)), handshakeTimeout.Token).ConfigureAwait(false);

            response = await ReadHandshakeMessageAsync(handshakeTimeout.Token).ConfigureAwait(false);
            if (response.Type == "auth_fail") throw new InvalidOperationException(AuthFailure(response.Reason));
            if (response.Type != "pair_ok" || response.ClientId != clientId ||
                response.Sig != PairingCryptography.PairOkProof(secret, clientId, response.Nonce))
                throw new InvalidDataException("Не удалось подтвердить сопряжение с мастером.");

            connection.SetSignKey(secret);
            _authorized = true;
            return secret;
        }
        catch
        {
            if (_connection is null) tcp.Dispose();
            else
            {
                _connection.Disconnect();
                _connection.Dispose();
                _connection = null;
                _handshakeMessages = null;
            }
            _authorized = false;
            throw;
        }
    }

    public Task SendAsync(WireMessage message, CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized || _connection is null) throw new InvalidOperationException("Нет авторизованного соединения с мастером.");
        return _connection.SendAsync(message, cancellationToken);
    }

    public void Disconnect()
    {
        _authorized = false;
        _connection?.Disconnect();
    }

    private void OnWireMessage(WireMessage message)
    {
        if (_handshakeMessages is { } channel && !_authorized)
        {
            channel.Writer.TryWrite(message);
            return;
        }
        try { MessageReceived?.Invoke(message); } catch { }
    }

    private async Task<WireMessage> ReadHandshakeMessageAsync(CancellationToken cancellationToken)
    {
        var channel = _handshakeMessages ?? throw new InvalidOperationException("Подключение уже закрыто.");
        return await channel.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnDisconnected()
    {
        _authorized = false;
        _connection = null;
        _handshakeMessages?.Writer.TryComplete(new IOException("Мастер разорвал соединение."));
        try { Disconnected?.Invoke(); } catch { }
    }

    private static string AuthFailure(string reason) => reason switch
    {
        "version" => "Версия сетевого протокола мастера несовместима.",
        "bad_code" => "Код сопряжения неверный.",
        "code_inactive" or "code_locked" => "Код сопряжения больше не действует.",
        "unknown_device" => "Устройство не прошло проверку доступа.",
        _ => "Мастер отклонил подключение: " + reason
    };

    public ValueTask DisposeAsync()
    {
        _authorized = false;
        _connection?.Dispose();
        _connection = null;
        _handshakeMessages?.Writer.TryComplete();
        _handshakeMessages = null;
        return ValueTask.CompletedTask;
    }
}

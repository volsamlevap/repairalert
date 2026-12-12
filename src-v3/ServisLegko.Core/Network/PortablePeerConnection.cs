using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ServisLegko.V3.Core.Network;

public sealed record WireChunk(Guid MessageId, long Offset, byte[] Data);

/// <summary>
/// Cross-platform implementation of v2.48's length-prefixed TCP framing, HMAC signing,
/// heartbeat and optional file-chunk frame. It contains no UI or Windows API dependencies.
/// </summary>
public sealed class PortablePeerConnection : IDisposable
{
    private const byte JsonFrame = 1;
    private const byte ChunkFrame = 2;
    private const int HeaderBytes = 5;
    private const int MaximumControlBytes = 1024 * 1024;
    private const int MaximumChunkDataBytes = 256 * 1024;
    private const int MaximumChunkFrameBytes = MaximumChunkDataBytes + 64;

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _closedToken = new();
    private long _lastReceived = Environment.TickCount64;
    private int _closed;
    private byte[]? _signKey;

    public event Action<WireMessage>? MessageReceived;
    public event Action<WireChunk>? ChunkReceived;
    public event Action? Disconnected;
    public event Action? SignatureViolation;

    public PortablePeerConnection(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
        _ = ReceiveLoopAsync();
        _ = HeartbeatLoopAsync();
    }

    public bool IsConnected => Volatile.Read(ref _closed) == 0 && _client.Connected;
    public string RemoteAddress
    {
        get
        {
            try { return (_client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? ""; }
            catch { return ""; }
        }
    }

    public void SetSignKey(byte[]? secret) => _signKey = secret is null ? null : (byte[])secret.Clone();

    public async Task SendAsync(WireMessage message, CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();
        var key = _signKey;
        if (key is not null && message.Sig.Length == 0) message.Sig = PairingCryptography.Sign(key, message);
        var payload = Encoding.UTF8.GetBytes(message.ToJson());
        if (payload.Length > MaximumControlBytes) throw new InvalidDataException("Управляющее сообщение слишком большое.");
        await SendFrameAsync(JsonFrame, payload, cancellationToken).ConfigureAwait(false);
    }

    public async Task SendChunkAsync(Guid messageId, long offset, ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();
        if (data.Length > MaximumChunkDataBytes) throw new InvalidDataException("Чанк слишком большой.");
        var payload = new byte[24 + data.Length];
        messageId.TryWriteBytes(payload.AsSpan(0, 16));
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(16, 8), offset);
        data.Span.CopyTo(payload.AsSpan(24));
        await SendFrameAsync(ChunkFrame, payload, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendFrameAsync(byte frameType, byte[] payload, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfClosed();
            var header = new byte[HeaderBytes];
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), payload.Length + 1);
            header[4] = frameType;
            await _stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Close(true);
            throw;
        }
        finally { _writeLock.Release(); }
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            while (!_closedToken.IsCancellationRequested)
            {
                var header = await ReadExactAsync(HeaderBytes, _closedToken.Token).ConfigureAwait(false);
                if (header is null) break;
                var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(0, 4));
                var type = header[4];
                var maximum = type switch
                {
                    JsonFrame => MaximumControlBytes + 1,
                    ChunkFrame => MaximumChunkFrameBytes + 1,
                    _ => -1
                };
                if (length <= 1 || length > maximum) throw new InvalidDataException("Некорректный размер TCP-кадра.");
                var payload = await ReadExactAsync(length - 1, _closedToken.Token).ConfigureAwait(false);
                if (payload is null) break;
                Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);

                if (type == JsonFrame)
                {
                    var message = WireMessage.FromJson(Encoding.UTF8.GetString(payload));
                    if (message is null || message.Type == "ping") continue;
                    var key = _signKey;
                    if (key is not null && !PairingCryptography.Verify(key, message))
                    {
                        try { SignatureViolation?.Invoke(); } catch { }
                        break;
                    }
                    try { MessageReceived?.Invoke(message); } catch { }
                }
                else if (payload.Length >= 24)
                {
                    var id = new Guid(payload.AsSpan(0, 16));
                    var offset = BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(16, 8));
                    var data = payload.AsSpan(24).ToArray();
                    try { ChunkReceived?.Invoke(new WireChunk(id, offset, data)); } catch { }
                }
            }
        }
        catch (OperationCanceledException) when (_closedToken.IsCancellationRequested) { }
        catch { }
        finally { Close(true); }
    }

    private async Task<byte[]?> ReadExactAsync(int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await _stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0) return null;
            offset += read;
            Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);
        }
        return buffer;
    }

    private async Task HeartbeatLoopAsync()
    {
        try
        {
            while (!_closedToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), _closedToken.Token).ConfigureAwait(false);
                if (Environment.TickCount64 - Interlocked.Read(ref _lastReceived) > 25_000)
                {
                    Close(true);
                    return;
                }
                try { await SendAsync(new WireMessage { Type = "ping" }, _closedToken.Token).ConfigureAwait(false); }
                catch { return; }
            }
        }
        catch (OperationCanceledException) when (_closedToken.IsCancellationRequested) { }
    }

    private void ThrowIfClosed()
    {
        if (Volatile.Read(ref _closed) != 0) throw new InvalidOperationException("Соединение закрыто.");
    }

    public void Disconnect() => Close(true);

    private void Close(bool notify)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        try { _closedToken.Cancel(); } catch { }
        try { _client.Close(); } catch { }
        if (notify)
        {
            try { Disconnected?.Invoke(); } catch { }
        }
    }

    public void Dispose()
    {
        Close(false);
        _writeLock.Dispose();
        _closedToken.Dispose();
    }
}

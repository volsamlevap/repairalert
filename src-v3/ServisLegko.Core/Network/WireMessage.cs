using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ServisLegko.V3.Core.Network;

/// <summary>
/// Wire envelope kept field-for-field and in declaration order with v2.48 AppMessage.
/// This allows 3.0 to authenticate and exchange existing message types during migration.
/// </summary>
public sealed class WireMessage
{
    public string Type { get; set; } = "";
    public string JobId { get; set; } = "";
    public string Text { get; set; } = "";
    public string Sender { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string MessageId { get; set; } = "";
    public string UserName { get; set; } = "";
    public string MachineName { get; set; } = "";
    public bool Accepted { get; set; }
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public long Offset { get; set; }
    public string Sha256 { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Status { get; set; } = "";
    public string Client { get; set; } = "";
    public string Device { get; set; } = "";
    public string Serial { get; set; } = "";
    public bool Urgent { get; set; }
    public string Nonce { get; set; } = "";
    public string Sig { get; set; } = "";
    public int ProtocolVersion { get; set; } = 2;
    public string AppVersion { get; set; } = "3.0";
    public DateTime SentAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this);

    public static WireMessage? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<WireMessage>(json); }
        catch (JsonException) { return null; }
    }

    public static WireMessage Hello(string clientId, string userName, string machineName) => new()
    {
        Type = "hello", ClientId = clientId, UserName = userName,
        MachineName = machineName, Sender = userName
    };

    public static WireMessage Pair(string clientId, string userName, string machineName, string nonce, string proof) => new()
    {
        Type = "pair", ClientId = clientId, UserName = userName,
        MachineName = machineName, Sender = userName, Nonce = nonce, Sig = proof
    };

    public static WireMessage Checklist(string jobId, string phase, string json, string messageId) => new()
    {
        Type = phase == "final" ? "checklist_final" : "checklist_intake",
        JobId = jobId,
        Text = json,
        Sender = "Мастер",
        MessageId = messageId
    };

    public static WireMessage Ack(string jobId, string messageId) => new()
    {
        Type = "message_ack", JobId = jobId, MessageId = messageId, Sender = "Получатель"
    };
}

/// <summary>HMAC and pairing proofs compatible with v2.48's protocol v2.</summary>
public static class PairingCryptography
{
    public static string NewNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

    public static byte[] DeriveSecret(string pairingCode, string clientId) =>
        Rfc2898DeriveBytes.Pbkdf2(pairingCode.Trim(), Encoding.UTF8.GetBytes("servis-legko-pair|" + clientId),
            100_000, HashAlgorithmName.SHA256, 32);

    public static string HelloProof(byte[] secret, string clientId, string nonce) =>
        Hmac(secret, "client|" + clientId + "|" + nonce);

    public static string ServerProof(byte[] secret, string clientNonce, string serverNonce) =>
        Hmac(secret, "server|" + clientNonce + "|" + serverNonce);

    public static string PairProof(byte[] secret, string clientId, string nonce) =>
        Hmac(secret, "pair|" + clientId + "|" + nonce);

    public static string PairOkProof(byte[] secret, string clientId, string nonce) =>
        Hmac(secret, "pair-ok|" + clientId + "|" + nonce);

    public static string Sign(byte[] secret, WireMessage message)
    {
        var canonical = JsonSerializer.Deserialize<WireMessage>(JsonSerializer.Serialize(message))!;
        canonical.Sig = "";
        return Hmac(secret, JsonSerializer.Serialize(canonical));
    }

    public static bool Verify(byte[] secret, WireMessage message)
    {
        var expected = Encoding.UTF8.GetBytes(Sign(secret, message));
        var supplied = Encoding.UTF8.GetBytes(message.Sig);
        return expected.Length == supplied.Length && CryptographicOperations.FixedTimeEquals(expected, supplied);
    }

    private static string Hmac(byte[] secret, string data)
    {
        using var hmac = new HMACSHA256(secret);
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(data)));
    }
}

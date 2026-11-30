using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Coflnet.DiscordBot.Moderation;

/// <summary>
/// AES-256-GCM with a random nonce per message. Layout: version, nonce, tag, ciphertext. Version,
/// channel id, message id and message version are authenticated so a payload cannot be moved to another row.
/// </summary>
public sealed class RetentionCrypto
{
    public const int KeyLength = 32;
    private const byte Version = 1;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int HeaderLength = 1 + NonceLength + TagLength;

    private readonly byte[] key;

    public RetentionCrypto(byte[] key)
    {
        if (key.Length != KeyLength)
            throw new ArgumentException("Key must be 32 bytes", nameof(key));
        this.key = (byte[])key.Clone();
    }

    /// <summary>Null (never an exception) for a missing, non-base64 or wrong-length key; the reason carries no key material.</summary>
    public static RetentionCrypto? TryCreate(string? base64Key, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(base64Key))
        {
            reason = "not set";
            return null;
        }
        var bytes = new byte[KeyLength + 3];
        if (!Convert.TryFromBase64String(base64Key.Trim(), bytes, out var written))
            reason = "not valid base64 of exactly 32 bytes";
        else if (written != KeyLength)
            reason = "must decode to exactly 32 bytes";
        else
            return new RetentionCrypto(bytes[..KeyLength]);
        return null;
    }

    public byte[] Encrypt(ulong channelId, ulong messageId, long version, byte[] plaintext)
    {
        var result = new byte[HeaderLength + plaintext.Length];
        var nonce = result.AsSpan(1, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        result[0] = Version;
        using var aes = new AesGcm(key, TagLength);
        aes.Encrypt(nonce, plaintext, result.AsSpan(HeaderLength), result.AsSpan(1 + NonceLength, TagLength),
            AssociatedData(Version, channelId, messageId, version));
        return result;
    }

    /// <summary>Null when the blob is malformed, of an unknown version, tampered with, or the key or row does not match.</summary>
    public byte[]? Decrypt(ulong channelId, ulong messageId, long version, byte[]? blob)
    {
        if (blob == null || blob.Length < HeaderLength || blob[0] != Version)
            return null;
        var plaintext = new byte[blob.Length - HeaderLength];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(blob.AsSpan(1, NonceLength), blob.AsSpan(HeaderLength), blob.AsSpan(1 + NonceLength, TagLength),
                plaintext, AssociatedData(blob[0], channelId, messageId, version));
            return plaintext;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static byte[] AssociatedData(byte formatVersion, ulong channelId, ulong messageId, long messageVersion)
    {
        var data = new byte[25];
        data[0] = formatVersion;
        BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(17), messageVersion);
        BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(1), channelId);
        BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(9), messageId);
        return data;
    }
}

/// <summary>Turns a <see cref="RetainedMessage"/> into the encrypted payload column and back.</summary>
public class RetainedMessageProtector(RetentionCrypto crypto)
{
    public byte[] Protect(RetainedMessage message) =>
        crypto.Encrypt(message.ChannelId, message.MessageId, message.Version, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(message));

    public RetainedMessage? Unprotect(ulong channelId, ulong messageId, long version, byte[]? payload)
    {
        var json = crypto.Decrypt(channelId, messageId, version, payload);
        if (json == null)
            return null;
        try
        {
            var message = System.Text.Json.JsonSerializer.Deserialize<RetainedMessage>(json);
            if (message == null)
                return null;
            message.ChannelId = channelId;
            message.MessageId = messageId;
            message.Version = version;
            return message;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

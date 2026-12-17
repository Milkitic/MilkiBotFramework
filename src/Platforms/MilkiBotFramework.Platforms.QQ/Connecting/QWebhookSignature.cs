using System.Security.Cryptography;
using System.Text;
using NSec.Cryptography;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

internal sealed class QWebhookSignature(string secret) : IDisposable
{
    private static readonly SignatureAlgorithm Algorithm = SignatureAlgorithm.Ed25519;
    private readonly Key _key = ImportKey(secret);

    public void Dispose() => _key.Dispose();

    public bool Verify(string timestamp, ReadOnlySpan<byte> body, string signature)
    {
        Span<byte> bytes = stackalloc byte[Algorithm.SignatureSize];
        if (string.IsNullOrEmpty(timestamp) || signature.Length != bytes.Length * 2
            || Convert.FromHexString(signature, bytes, out _, out _) != System.Buffers.OperationStatus.Done)
            return false;

        var message = new byte[Encoding.UTF8.GetByteCount(timestamp) + body.Length];
        var offset = Encoding.UTF8.GetBytes(timestamp, message);
        body.CopyTo(message.AsSpan(offset));
        return Algorithm.Verify(_key.PublicKey, message, bytes);
    }

    public string Sign(string timestamp, string token)
    {
        return Convert.ToHexStringLower(Algorithm.Sign(_key, Encoding.UTF8.GetBytes(timestamp + token)));
    }

    private static Key ImportKey(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        // QQ 约定按 UTF-8 字节重复或截断，得到 32 字节 Ed25519 种子。
        var source = Encoding.UTF8.GetBytes(secret);
        Span<byte> seed = stackalloc byte[32];
        try
        {
            for (var i = 0; i < seed.Length; i++) seed[i] = source[i % source.Length];
            return Key.Import(Algorithm, seed, KeyBlobFormat.RawPrivateKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(source);
            CryptographicOperations.ZeroMemory(seed);
        }
    }
}

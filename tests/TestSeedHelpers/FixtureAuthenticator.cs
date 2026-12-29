using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace OpenIdentityStack.TestSupport;

internal static class FixtureAuthenticator
{
    // Independent fixture authenticator for the 30-second six-digit provisioning URI.
    internal static string Code(string key, int offset)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        byte[] secret = new byte[key.Length * 5 / 8];
        int bit = 0;
        foreach (char symbol in key)
        {
            int value = alphabet.IndexOf(symbol, StringComparison.Ordinal);
            for (int i = 4; i >= 0; i--, bit++)
            {
                secret[bit / 8] |= (byte)(((value >> i) & 1) << (7 - (bit % 8)));
            }
        }
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) + offset);
#pragma warning disable CA5350 // RFC 6238 interoperable authenticator test fixture
        byte[] hash = HMACSHA1.HashData(secret, counter);
#pragma warning restore CA5350
        int number = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15)) & int.MaxValue;
        return (number % 1000000).ToString("D6", CultureInfo.InvariantCulture);
    }
}

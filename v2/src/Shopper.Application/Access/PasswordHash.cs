using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Shopper.Application.Access;

/// <summary>
/// PINs and passwords as v1 stores them: "salt:key" in hex, scrypt with N=16384, r=16, p=1. .NET has no scrypt, so the
/// memory-hard core (RFC 7914) is here and is checked against the RFC's vectors.
/// </summary>
public static class PasswordHash
{
    private const int Cost = 16_384;
    private const int BlockSize = 16;
    private const int KeyBytes = 64;

    /// <summary>Compared against when the account is unknown, so both failures cost one run.</summary>
    public static readonly string Decoy = Create(Guid.NewGuid().ToString());

    public static string Create(string secret)
    {
        var salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        return $"{salt}:{Convert.ToHexStringLower(Derive(secret, salt))}";
    }

    public static bool Verify(string stored, string secret)
    {
        var parts = stored.Split(':');
        return parts.Length == 2
            && parts[1].Length == KeyBytes * 2
            && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(parts[1]), Derive(secret, parts[0]));
    }

    private static byte[] Derive(string secret, string salt) =>
        Scrypt(
            Encoding.UTF8.GetBytes(secret.Normalize(NormalizationForm.FormKC)),
            Encoding.UTF8.GetBytes(salt),
            Cost,
            BlockSize,
            1,
            KeyBytes
        );

    public static byte[] Scrypt(byte[] secret, byte[] salt, int cost, int blockSize, int parallel, int length)
    {
        var bytes = Rfc2898DeriveBytes.Pbkdf2(secret, salt, 1, HashAlgorithmName.SHA256, parallel * 128 * blockSize);
        for (var lane = 0; lane < parallel; lane++)
            Mix(bytes.AsSpan(lane * 128 * blockSize, 128 * blockSize), cost);
        return Rfc2898DeriveBytes.Pbkdf2(secret, bytes, 1, HashAlgorithmName.SHA256, length);
    }

    private static void Mix(Span<byte> lane, int cost)
    {
        var words = lane.Length / 4;
        var x = new uint[words];
        var spare = new uint[words];
        for (var i = 0; i < words; i++)
            x[i] = BinaryPrimitives.ReadUInt32LittleEndian(lane[(i * 4)..]);
        var memory = new uint[(long)words * cost];
        for (var i = 0; i < cost; i++)
        {
            x.CopyTo(memory.AsSpan(i * words));
            MixBlocks(ref x, ref spare);
        }
        for (var i = 0; i < cost; i++)
        {
            var pick = (int)(x[words - 16] & (uint)(cost - 1));
            Xor(x, memory.AsSpan(pick * words, words));
            MixBlocks(ref x, ref spare);
        }
        for (var i = 0; i < words; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(lane[(i * 4)..], x[i]);
    }

    private static void MixBlocks(ref uint[] block, ref uint[] spare)
    {
        var chunks = block.Length / 16;
        Span<uint> state = stackalloc uint[16];
        block.AsSpan((chunks - 1) * 16, 16).CopyTo(state);
        for (var i = 0; i < chunks; i++)
        {
            Xor(state, block.AsSpan(i * 16, 16));
            Salsa(state);
            state.CopyTo(spare.AsSpan((i / 2 + (i % 2 == 0 ? 0 : chunks / 2)) * 16));
        }
        (block, spare) = (spare, block);
    }

    private static void Xor(Span<uint> target, ReadOnlySpan<uint> other)
    {
        for (var i = 0; i < target.Length; i++)
            target[i] ^= other[i];
    }

    private static void Salsa(Span<uint> state)
    {
        Span<uint> x = stackalloc uint[16];
        state.CopyTo(x);
        for (var round = 0; round < 8; round += 2)
        {
            Quarter(x, 0, 4, 8, 12);
            Quarter(x, 5, 9, 13, 1);
            Quarter(x, 10, 14, 2, 6);
            Quarter(x, 15, 3, 7, 11);
            Quarter(x, 0, 1, 2, 3);
            Quarter(x, 5, 6, 7, 4);
            Quarter(x, 10, 11, 8, 9);
            Quarter(x, 15, 12, 13, 14);
        }
        for (var i = 0; i < 16; i++)
            state[i] += x[i];
    }

    private static void Quarter(Span<uint> x, int a, int b, int c, int d)
    {
        x[b] ^= BitOperations.RotateLeft(x[a] + x[d], 7);
        x[c] ^= BitOperations.RotateLeft(x[b] + x[a], 9);
        x[d] ^= BitOperations.RotateLeft(x[c] + x[b], 13);
        x[a] ^= BitOperations.RotateLeft(x[d] + x[c], 18);
    }
}

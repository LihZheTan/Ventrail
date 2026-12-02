using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Ventrail.Services.Implementations.Security;

/// <summary>
/// The 6-digit code both people compare when pairing two computers.
///
/// The code is made from both certificates and a random number from each side. The computer that
/// starts pairing first sends only a hash of its random number ("commit"), and shows the number
/// itself only after it has received the other side's. Someone in the middle of the connection
/// would end up with two different TLS connections and so two different codes, and because the
/// numbers are fixed in that order they cannot keep trying new ones until the codes happen to match.
/// </summary>
public static class PairingCode
{
    public const int NonceBytes = 32;

    public static byte[] NewNonce()
    {
        return RandomNumberGenerator.GetBytes(NonceBytes);
    }

    public static string Commit(byte[] nonce)
    {
        return Convert.ToHexString(SHA256.HashData(nonce)).ToLowerInvariant();
    }

    /// <summary>"123 456". Both sides get the same code only if they saw the same two certificates.</summary>
    public static string Compute(string serverFingerprint, string clientFingerprint, byte[] serverNonce, byte[] clientNonce)
    {
        byte[] text = Encoding.ASCII.GetBytes($"ventrail-pair|{serverFingerprint}|{clientFingerprint}|");
        byte[] all = new byte[text.Length + serverNonce.Length + clientNonce.Length];
        text.CopyTo(all, 0);
        serverNonce.CopyTo(all, text.Length);
        clientNonce.CopyTo(all, text.Length + serverNonce.Length);
        uint number = BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(all)) % 1_000_000;
        string digits = number.ToString("D6");
        return $"{digits[..3]} {digits[3..]}";
    }

    public static bool TryParseHex(string? hex, int bytes, out byte[] value)
    {
        value = Array.Empty<byte>();
        if (hex is null || hex.Length != bytes * 2)
        {
            return false;
        }

        try
        {
            value = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

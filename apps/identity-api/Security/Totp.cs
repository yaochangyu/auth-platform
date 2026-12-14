using System.Security.Cryptography;
using System.Text;

namespace IdentityApi.Security;

// RFC 6238 TOTP（HMAC-SHA1、30 秒、6 位數）。容許前後各 1 個區間的時間誤差。
public static class Totp
{
    public const int StepSeconds = 30;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string GenerateSecret() => EncodeBase32(RandomNumberGenerator.GetBytes(20));

    public static long StepOf(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    // 回傳比對到的區間編號；必須大於 lastUsedStep（同一區間或更早的碼不可重複使用），否則回傳 null。
    // 三個區間都會比完，不因提早命中而改變耗時。
    public static long? Validate(string base32Secret, string code, DateTimeOffset now, long lastUsedStep)
    {
        var key = DecodeBase32(base32Secret);
        var current = StepOf(now);
        var candidate = Encoding.ASCII.GetBytes(code);
        long? matched = null;

        for (var step = current - 1; step <= current + 1; step++)
        {
            var expected = Encoding.ASCII.GetBytes(CodeAt(key, step));
            if (CryptographicOperations.FixedTimeEquals(expected, candidate) && step > lastUsedStep)
            {
                matched = step;
            }
        }

        return matched;
    }

    public static string OtpAuthUri(string issuer, string account, string base32Secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}?secret={base32Secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period={StepSeconds}";

    private static string CodeAt(byte[] key, long step)
    {
        var message = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(message);
        }

        var hash = HMACSHA1.HashData(key, message);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private static string EncodeBase32(byte[] data)
    {
        var builder = new StringBuilder();
        var buffer = 0;
        var bits = 0;
        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                builder.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            builder.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return builder.ToString();
    }

    private static byte[] DecodeBase32(string value)
    {
        var result = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var character in value)
        {
            buffer = (buffer << 5) | Base32Alphabet.IndexOf(character);
            bits += 5;
            if (bits >= 8)
            {
                result.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. result];
    }
}

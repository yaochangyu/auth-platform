using System.Security.Cryptography;
using System.Text;

namespace IdentityApi.Security;

// 復原碼：10 碼 Crockford Base32（無 I、L、O、U）分成 5-5。只存雜湊（以會員 ID 加鹽），輸入時不分大小寫、可省略連字號、容許前後空白。
public static class RecoveryCodeGenerator
{
    public const int Count = 10;
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string Generate()
    {
        var bytes = RandomNumberGenerator.GetBytes(10);
        var characters = bytes.Select(value => Alphabet[value & 31]).ToArray();
        return $"{new string(characters[..5])}-{new string(characters[5..])}";
    }

    public static string Normalize(string code) => code.Trim().Replace("-", string.Empty).ToUpperInvariant();

    public static string Hash(Guid memberId, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{memberId:N}:{Normalize(code)}")));
}

using System.Security.Cryptography;

namespace IdentityApi.Security;

public static class VerificationTokenGenerator
{
    public static string Generate()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    }
}

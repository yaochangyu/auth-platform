using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace IdentityApi.OAuth;

public static class KeyStore
{
    private static readonly Lock FileLock = new();

    // ponytail: 私鑰以 PEM 落地於磁碟（僅擁有者可讀）；多實例同時首次啟動可能各自產生金鑰，
    // 需輪替、多實例或 Vault/KMS 注入時再換實作。
    public static RsaSecurityKey LoadOrCreateSigningKey(string directory)
    {
        var path = Path.Combine(directory, "auth-signing-key.pem");
        var pem = System.Text.Encoding.ASCII.GetString(ReadOrCreate(path, () =>
        {
            using var generated = RSA.Create(2048);
            return System.Text.Encoding.ASCII.GetBytes(generated.ExportPkcs8PrivateKeyPem());
        }));

        var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        var key = new RsaSecurityKey(rsa);
        key.KeyId = Base64UrlEncoder.Encode(key.ComputeJwkThumbprint());
        return key;
    }

    // 加密金鑰只用於 Authorization Code / Refresh Token 等內部票據，不會發布到 JWKS。
    public static SymmetricSecurityKey LoadOrCreateEncryptionKey(string directory)
    {
        var path = Path.Combine(directory, "auth-encryption.key");
        return new SymmetricSecurityKey(ReadOrCreate(path, () => RandomNumberGenerator.GetBytes(32)));
    }

    // 先寫獨立暫存檔再原子改名，避免多執行緒／多實例同時首次啟動互相覆蓋或搶刪暫存檔。
    private static byte[] ReadOrCreate(string path, Func<byte[]> create)
    {
        lock (FileLock)
        {
            if (File.Exists(path))
            {
                return File.ReadAllBytes(path);
            }

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            var content = create();
            File.WriteAllBytes(temp, content);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            try
            {
                File.Move(temp, path, overwrite: false);
                return content;
            }
            catch (IOException) when (File.Exists(path))
            {
                File.Delete(temp);
                return File.ReadAllBytes(path);
            }
        }
    }
}

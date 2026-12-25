using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace IdentityApi.OAuth;

public static class KeyStore
{
    // ponytail: 私鑰以 PEM 落地於磁碟（僅擁有者可讀）；共用目錄時同時啟動會讀回同一份金鑰，
    // 不共用目錄或需輪替／Vault／KMS 注入時再換實作。
    public static RsaSecurityKey LoadOrCreateSigningKey(string directory)
    {
        var pem = System.Text.Encoding.ASCII.GetString(ReadOrCreate(directory, "auth-signing-key.pem", () =>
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
    public static SymmetricSecurityKey LoadOrCreateEncryptionKey(string directory) =>
        new(ReadOrCreate(directory, "auth-encryption.key", () => RandomNumberGenerator.GetBytes(32)));

    // 先以 0600 權限寫獨立暫存檔再原子改名，避免多執行緒／多實例同時首次啟動互相覆蓋或搶刪暫存檔。
    private static byte[] ReadOrCreate(string directory, string fileName, Func<byte[]> create)
    {
        var path = Path.Combine(directory, fileName);
        if (File.Exists(path))
        {
            return File.ReadAllBytes(path);
        }

        System.IO.Directory.CreateDirectory(directory);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        var content = create();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temp, options))
        {
            stream.Write(content);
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

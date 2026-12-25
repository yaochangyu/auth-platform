using IdentityApi.Entities;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Directories;

public sealed class CompositeCredentialVerifier(
    IPasswordHasher<Member> passwordHasher,
    OpenLdapDirectoryService ldapDirectory) : ICredentialVerifier
{
    private static string? dummyHash;

    public Task<CredentialVerificationResult> VerifyAsync(
        Member member,
        string password,
        CancellationToken cancellationToken)
    {
        if (member.AuthSource == AuthSources.Ldap)
        {
            return ldapDirectory.VerifyUserAsync(member, password, cancellationToken);
        }

        // 無密碼（如社群登入建立）的會員仍執行一次假雜湊比對，防範以回應時間探測帳號是否設定密碼。
        var hasPassword = !string.IsNullOrEmpty(member.PasswordHash);
        var hash = hasPassword ? member.PasswordHash! : dummyHash ??= passwordHasher.HashPassword(null!, Guid.NewGuid().ToString("N"));
        var ok = passwordHasher.VerifyHashedPassword(member, hash, password) != PasswordVerificationResult.Failed && hasPassword;
        return Task.FromResult(new CredentialVerificationResult(ok));
    }
}

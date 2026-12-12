using Microsoft.AspNetCore.DataProtection;

namespace DemoHub.Infrastructure;

public sealed class SecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("DemoHub.ClientSecret.v1");

    public string Protect(string plaintext) => this._protector.Protect(plaintext);

    public string Unprotect(string protectedValue) => this._protector.Unprotect(protectedValue);
}

namespace IdentityApi.Domain;

public static class ReservedEmailDomains
{
    public const string VoidDomainSuffix = "@void.invalid";

    public static bool IsVoidInvalid(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Trim().EndsWith(VoidDomainSuffix, StringComparison.OrdinalIgnoreCase);

    public static string VoidAddressFor(Guid memberId) => $"{memberId:D}{VoidDomainSuffix}";
}

namespace IdentityApi.Directories;

public sealed class LdapOptions
{
    public const string SectionName = "Ldap";

    public string? Url { get; set; }

    public string BaseDn { get; set; } = "dc=auth,dc=1111,dc=com.tw";

    public string? ServiceDn { get; set; }

    public string? ServicePasswordFile { get; set; }

    public int TimeoutSeconds { get; set; } = 3;

    // 測試用：覆寫信任的 CA 目錄（產品環境使用 LDAPTLS_CACERT）。
    public string? TrustedCertificatesDirectory { get; set; }

    public bool ReconciliationEnabled { get; set; } = true;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(this.Url);
}

using System.DirectoryServices.Protocols;
using System.Formats.Asn1;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using IdentityApi.Entities;
using Microsoft.Extensions.Options;

namespace IdentityApi.Directories;

public sealed class OpenLdapDirectoryService(
    IOptionsMonitor<LdapOptions> optionsMonitor,
    ILogger<OpenLdapDirectoryService> logger) : IDirectoryAccounts
{
    private const string PasswordPolicyOid = "1.3.6.1.4.1.42.2.27.8.5.1";
    private const string PasswordModifyOid = "1.3.6.1.4.1.4203.1.11.1";
    private int _healthCheckInFlight;

    // #120 實測：libldap 等待回應被訊號中斷時預設回 81，建立連線前須設 LDAP_OPT_RESTART = on。
    static OpenLdapDirectoryService() => ldap_set_option(IntPtr.Zero, option: 0x0009, value: 1);

    [DllImport("libldap.so.2")]
    private static extern int ldap_set_option(IntPtr ld, int option, IntPtr value);

    [DllImport("libldap.so.2")]
    private static extern int ldap_set_option(IntPtr ld, int option, in NativeTimeval value);

    // struct timeval：64 位元 Linux 兩個欄位都是 C long。
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeTimeval
    {
        public CLong Seconds;
        public CLong Microseconds;
    }

    private static readonly Lock GlobalTimeoutLock = new();

    public async Task<CredentialVerificationResult> VerifyUserAsync(
        Member member,
        string password,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password))
        {
            return new CredentialVerificationResult(false);
        }

        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(member.Id, options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        // 1. 以本人身分 LDAPS simple bind。
        try
        {
            await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(userDn, password));
                    return true;
                },
                cancellationToken);
        }
        catch (LdapException ex) when (ex.ErrorCode == 49)
        {
            return new CredentialVerificationResult(false);
        }
        catch (DirectoryOperationException ex)
        {
            if ((int?)ex.Response?.ResultCode == 49)
            {
                return new CredentialVerificationResult(false);
            }

            throw new DirectoryUnavailableException("OpenLDAP 驗證操作失敗。", ex);
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex))
        {
            throw new DirectoryUnavailableException("OpenLDAP 驗證連線失敗或逾時。", ex);
        }

        // 2. Bind 成功後，以服務帳號讀取 entryUUID、pwdReset、pwdChangedTime（與 bind 共用同一個操作期限）。
        var state = await this.ReadStateCoreAsync(member, options, deadlineAt, cancellationToken);
        if (member.LdapEntryUuid != state.EntryUuid)
        {
            logger.LogWarning("LDAP entryUUID drift detected for member {MemberId}.", member.Id);
            return new CredentialVerificationResult(false, state, DriftDetected: true);
        }

        return new CredentialVerificationResult(true, state);
    }

    public async Task<DateTimeOffset?> ChangeOwnPasswordAsync(
        Member member,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(currentPassword))
        {
            throw new DirectoryInvalidCredentialsException("目前密碼不可為空。");
        }

        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(member.Id, options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        try
        {
            await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(userDn, currentPassword));
                    SendPasswordModify(connection, currentPassword, newPassword);
                    return true;
                },
                cancellationToken);
        }
        catch (LdapException ex) when (ex.ErrorCode == 49)
        {
            throw new DirectoryInvalidCredentialsException("目前密碼不正確。");
        }
        catch (DirectoryOperationException ex)
        {
            ThrowMappedOperationException(ex);
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex))
        {
            throw new DirectoryUnavailableException("OpenLDAP 變更密碼失敗或逾時。", ex);
        }

        // D2 + D9：改密碼已成功，與寫入共用同一期限讀回 pwdChangedTime；失敗仍不可回復，回 null 由呼叫端以目前時間作為鏡像。
        try
        {
            var state = await this.ReadStateCoreAsync(member, options, deadlineAt, cancellationToken);
            return state.PasswordChangedAt;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Password changed in LDAP for member {MemberId}, but failed to read back pwdChangedTime.", member.Id);
            return null;
        }
    }

    public async Task<DateTimeOffset?> SetPasswordAsync(
        Member member,
        string newPassword,
        bool mustChange,
        CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(member.Id, options);
        var servicePassword = ReadServicePassword(options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        try
        {
            await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    var request = new ModifyRequest(userDn, DirectoryAttributeOperation.Replace, "userPassword", newPassword);
                    if (mustChange)
                    {
                        request.Modifications.Add(new DirectoryAttributeModification
                        {
                            Name = "pwdReset",
                            Operation = DirectoryAttributeOperation.Replace,
                        });
                        request.Modifications[^1].Add("TRUE");
                    }

                    request.Controls.Add(new DirectoryControl(PasswordPolicyOid, null, isCritical: false, serverSide: true));
                    connection.SendRequest(request);
                    return true;
                },
                cancellationToken);
        }
        catch (DirectoryOperationException ex)
        {
            ThrowMappedOperationException(ex);
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException { ErrorCode: 49 })
        {
            throw new DirectoryUnavailableException("OpenLDAP 服務帳號寫入密碼失敗或逾時。", ex);
        }

        try
        {
            var state = await this.ReadStateCoreAsync(member, options, deadlineAt, cancellationToken);
            return state.PasswordChangedAt;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Password set in LDAP for member {MemberId}, but failed to read back pwdChangedTime.", member.Id);
            return null;
        }
    }

    public async Task<(Guid EntryUuid, DateTimeOffset? PasswordChangedAt)> CreateEmployeeAsync(
        Guid memberId,
        string email,
        string temporaryPassword,
        CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(memberId, options);
        var servicePassword = ReadServicePassword(options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        try
        {
            await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    var request = new AddRequest(
                        userDn,
                        new DirectoryAttribute("objectClass", "inetOrgPerson"),
                        new DirectoryAttribute("uid", memberId.ToString("D")),
                        new DirectoryAttribute("cn", email),
                        new DirectoryAttribute("sn", "Employee"),
                        new DirectoryAttribute("mail", email),
                        new DirectoryAttribute("userPassword", temporaryPassword),
                        new DirectoryAttribute("pwdReset", "TRUE"));
                    connection.SendRequest(request);
                    return true;
                },
                cancellationToken);
        }
        catch (DirectoryOperationException ex)
        {
            ThrowMappedOperationException(ex);
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException { ErrorCode: 49 })
        {
            throw new DirectoryUnavailableException("OpenLDAP 服務帳號建立員工條目失敗或逾時。", ex);
        }

        var stub = new Member { Id = memberId, Email = email, DisplayName = email, SecurityStamp = string.Empty };
        var state = await this.ReadStateCoreAsync(stub, options, deadlineAt, cancellationToken);
        return (state.EntryUuid, state.PasswordChangedAt);
    }

    public async Task DeleteEntryAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(memberId, options);
        var servicePassword = ReadServicePassword(options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        try
        {
            await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    connection.SendRequest(new DeleteRequest(userDn));
                    return true;
                },
                cancellationToken);
        }
        catch (DirectoryOperationException ex) when (ex.Response?.ResultCode == ResultCode.NoSuchObject)
        {
            // 條目已不存在視為補償完成。
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException or DirectoryOperationException)
        {
            throw new DirectoryUnavailableException("OpenLDAP 服務帳號刪除條目失敗或逾時。", ex);
        }
    }

    public async Task SetEndTimeAsync(Guid memberId, bool suspended, CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(memberId, options);
        var servicePassword = ReadServicePassword(options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        try
        {
            await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    var request = suspended
                        ? new ModifyRequest(userDn, DirectoryAttributeOperation.Replace, "pwdEndTime", "20000101000000Z")
                        : new ModifyRequest(userDn, DirectoryAttributeOperation.Delete, "pwdEndTime");
                    connection.SendRequest(request);
                    return true;
                },
                cancellationToken);
        }
        catch (DirectoryOperationException ex) when (!suspended && ex.Response?.ResultCode == ResultCode.NoSuchAttribute)
        {
            // 已無 pwdEndTime 視為清除完成。
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException or DirectoryOperationException)
        {
            throw new DirectoryUnavailableException("OpenLDAP 更新 pwdEndTime 失敗或逾時。", ex);
        }
    }

    public async Task UpdateMailAsync(Guid memberId, string email, CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(memberId, options);
        var servicePassword = ReadServicePassword(options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        try
        {
            await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    connection.SendRequest(new ModifyRequest(userDn, DirectoryAttributeOperation.Replace, "mail", email));
                    return true;
                },
                cancellationToken);
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException or DirectoryOperationException)
        {
            throw new DirectoryUnavailableException("OpenLDAP 更新 mail 失敗或逾時。", ex);
        }
    }

    public async Task<IReadOnlyList<DirectoryEntrySnapshot>> ListAllEntriesAsync(CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var servicePassword = ReadServicePassword(options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);
        var peopleDn = $"ou=people,{options.BaseDn}";

        try
        {
            return await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    var request = new SearchRequest(
                        peopleDn,
                        "(objectClass=inetOrgPerson)",
                        SearchScope.OneLevel,
                        "uid",
                        "entryUUID",
                        "mail",
                        "pwdChangedTime",
                        "pwdEndTime");
                    var response = (SearchResponse)connection.SendRequest(request);
                    var list = new List<DirectoryEntrySnapshot>(response.Entries.Count);
                    foreach (SearchResultEntry entry in response.Entries)
                    {
                        var rdnUid = ExtractRdnUid(entry.DistinguishedName);
                        if (!Guid.TryParse(rdnUid, out var memberId))
                        {
                            // Q6：uid 非 GUID 時記警告並略過，不中止整輪；僅記 DN 雜湊以免外洩姓名或 Email。
                            var dnHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(entry.DistinguishedName)))[..12];
                            logger.LogWarning("OpenLDAP 條目（DN 雜湊={DnHash}）的 RDN 不是有效 GUID，略過不處理。", dnHash);
                            continue;
                        }

                        list.Add(ParseSnapshot(entry, memberId));
                    }

                    return (IReadOnlyList<DirectoryEntrySnapshot>)list;
                },
                cancellationToken);
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException or DirectoryOperationException)
        {
            throw new DirectoryUnavailableException("無法列舉 OpenLDAP 員工條目。", ex);
        }
    }

    public async Task<DirectoryEntrySnapshot?> TryReadEntryAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var userDn = this.GetUserDn(memberId, options);
        var peopleDn = $"ou=people,{options.BaseDn}";
        var servicePassword = ReadServicePassword(options);
        var deadlineAt = DateTimeOffset.UtcNow + GetTimeout(options);

        try
        {
            return await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    var request = new SearchRequest(
                        userDn,
                        "(objectClass=*)",
                        SearchScope.Base,
                        "uid",
                        "entryUUID",
                        "mail",
                        "pwdChangedTime",
                        "pwdEndTime");
                    var response = (SearchResponse)connection.SendRequest(request);
                    return response.Entries.Count > 0 ? ParseSnapshot(response.Entries[0], memberId) : null;
                },
                cancellationToken);
        }
        catch (DirectoryOperationException ex) when (ex.Response?.ResultCode == ResultCode.NoSuchObject)
        {
            // I1：確認 ou=people 仍可讀取，才視為條目確實不存在。
            try
            {
                await this.RunWithDeadlineAsync(
                    options,
                    deadlineAt,
                    connection =>
                    {
                        connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                        connection.SendRequest(new SearchRequest(peopleDn, "(objectClass=*)", SearchScope.Base, "1.1"));
                        return true;
                    },
                    cancellationToken);
                return null;
            }
            catch (Exception probeEx)
            {
                throw new DirectoryUnavailableException("OpenLDAP 條目查詢失敗。", probeEx);
            }
        }
        catch (DirectoryUnavailableException)
        {
            throw;
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException or DirectoryOperationException)
        {
            throw new DirectoryUnavailableException("無法讀取 OpenLDAP 條目。", ex);
        }
    }

    private static string? ExtractRdnUid(string distinguishedName)
    {
        var comma = distinguishedName.IndexOf(',');
        var rdn = comma >= 0 ? distinguishedName[..comma] : distinguishedName;
        return rdn.StartsWith("uid=", StringComparison.OrdinalIgnoreCase) ? rdn[4..].Trim() : null;
    }

    private static DirectoryEntrySnapshot ParseSnapshot(SearchResultEntry entry, Guid memberId)
    {
        var uuidStr = GetSingleAttribute(entry, "entryUUID");
        if (!Guid.TryParse(uuidStr, out var entryUuid))
        {
            throw new DirectoryUnavailableException($"OpenLDAP 條目 {entry.DistinguishedName} 缺少有效的 entryUUID。");
        }

        return new DirectoryEntrySnapshot(
            memberId,
            entryUuid,
            GetSingleAttribute(entry, "mail"),
            ParseGeneralizedTime(GetSingleAttribute(entry, "pwdChangedTime")),
            ParseGeneralizedTime(GetSingleAttribute(entry, "pwdEndTime")));
    }

    public Task<DirectoryPasswordState> ReadStateAsync(Member member, CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        return this.ReadStateCoreAsync(member, options, DateTimeOffset.UtcNow + GetTimeout(options), cancellationToken);
    }

    private async Task<DirectoryPasswordState> ReadStateCoreAsync(
        Member member,
        LdapOptions options,
        DateTimeOffset deadlineAt,
        CancellationToken cancellationToken)
    {
        var userDn = this.GetUserDn(member.Id, options);
        var servicePassword = ReadServicePassword(options);

        try
        {
            return await this.RunWithDeadlineAsync(
                options,
                deadlineAt,
                connection =>
                {
                    connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
                    var request = new SearchRequest(
                        userDn,
                        "(objectClass=*)",
                        SearchScope.Base,
                        "entryUUID",
                        "pwdChangedTime",
                        "pwdReset",
                        "pwdEndTime");
                    var response = (SearchResponse)connection.SendRequest(request);
                    var entry = response.Entries.Count > 0 ? response.Entries[0] : null;
                    if (entry is null)
                    {
                        throw new DirectoryUnavailableException($"在 OpenLDAP 找不到條目 {userDn}。");
                    }

                    var uuidStr = GetSingleAttribute(entry, "entryUUID");
                    if (!Guid.TryParse(uuidStr, out var entryUuid))
                    {
                        throw new DirectoryUnavailableException("OpenLDAP 條目缺少有效的 entryUUID。");
                    }

                    var changedAt = ParseGeneralizedTime(GetSingleAttribute(entry, "pwdChangedTime"));
                    var pwdReset = string.Equals(GetSingleAttribute(entry, "pwdReset"), "TRUE", StringComparison.OrdinalIgnoreCase);
                    var endTime = ParseGeneralizedTime(GetSingleAttribute(entry, "pwdEndTime"));

                    return new DirectoryPasswordState(entryUuid, changedAt, pwdReset, endTime);
                },
                cancellationToken);
        }
        catch (DirectoryUnavailableException)
        {
            throw;
        }
        catch (Exception ex) when (IsDirectoryTransportFailure(ex) || ex is LdapException { ErrorCode: 49 } || ex is DirectoryOperationException)
        {
            throw new DirectoryUnavailableException("無法從 OpenLDAP 讀取帳號狀態。", ex);
        }
    }

    public async Task CheckHealthAsync(CancellationToken cancellationToken)
    {
        var options = this.RequireConfiguredOptions();
        var servicePassword = ReadServicePassword(options);

        if (Interlocked.CompareExchange(ref this._healthCheckInFlight, 1, 0) != 0)
        {
            throw new DirectoryUnavailableException("前一次 OpenLDAP 健康檢查尚未返回。");
        }

        var timeout = GetTimeout(options);
        var (host, port) = ParseUrl(options.Url!);
        var work = Task.Run(() =>
        {
            try
            {
                using var connection = CreateConnection(host, port, timeout, options);
                // #125 §7.1 ACL：服務帳號對 BaseDn 無讀取權限，以服務帳號 Bind 驗證目錄與憑證可用性即可。
                connection.Bind(new NetworkCredential(options.ServiceDn, servicePassword));
            }
            finally
            {
                Interlocked.Exchange(ref this._healthCheckInFlight, 0);
            }
        }, CancellationToken.None);

        try
        {
            await work.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new DirectoryUnavailableException("OpenLDAP 健康檢查逾時。", ex);
        }
    }

    private LdapOptions RequireConfiguredOptions()
    {
        var options = optionsMonitor.CurrentValue;
        if (!options.IsConfigured || string.IsNullOrWhiteSpace(options.ServiceDn))
        {
            throw new DirectoryUnavailableException("尚未設定 OpenLDAP 連線組態。");
        }

        return options;
    }

    private string GetUserDn(Guid memberId, LdapOptions options) =>
        $"uid={memberId:D},ou=people,{options.BaseDn}";

    private static string ReadServicePassword(LdapOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ServicePasswordFile) || !File.Exists(options.ServicePasswordFile))
        {
            throw new DirectoryUnavailableException("找不到 OpenLDAP 服務帳號密碼檔。");
        }

        try
        {
            return File.ReadAllText(options.ServicePasswordFile).TrimEnd('\r', '\n');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DirectoryUnavailableException("無法讀取 OpenLDAP 服務帳號密碼檔。", ex);
        }
    }

    private static TimeSpan GetTimeout(LdapOptions options) =>
        TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));

    private static LdapConnection CreateConnection(string host, int port, TimeSpan timeout, LdapOptions options)
    {
        // bind 是同步呼叫，不受 LdapConnection.Timeout 限制（#183），只有 libldap 的 LDAP_OPT_TIMEOUT 管得到。
        // .NET 不公開連線 handle，只能設全域值；建構子內的 ldap_initialize 當下複製進連線，故兩步一起上鎖。
        LdapConnection connection;
        var bindTimeout = new NativeTimeval { Seconds = new CLong((nint)timeout.TotalSeconds) };
        lock (GlobalTimeoutLock)
        {
            ldap_set_option(IntPtr.Zero, option: 0x5002, in bindTimeout);
            connection = new LdapConnection(new LdapDirectoryIdentifier(host, port));
        }

        connection.AuthType = AuthType.Basic;
        connection.AutoBind = false;
        connection.Timeout = timeout;
        connection.SessionOptions.ProtocolVersion = 3;
        connection.SessionOptions.SecureSocketLayer = true;
        if (!string.IsNullOrWhiteSpace(options.TrustedCertificatesDirectory))
        {
#pragma warning disable CA1416 // 只在 Linux 執行（正式環境與測試容器皆是），Windows 不支援這兩個 LDAP 選項
            connection.SessionOptions.TrustedCertificatesDirectory = options.TrustedCertificatesDirectory;
            connection.SessionOptions.StartNewTlsSessionContext();
#pragma warning restore CA1416
        }

        return connection;
    }

    private async Task<T> RunWithDeadlineAsync<T>(
        LdapOptions options,
        DateTimeOffset deadlineAt,
        Func<LdapConnection, T> action,
        CancellationToken cancellationToken)
    {
        var remaining = deadlineAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            throw new DirectoryUnavailableException("OpenLDAP 操作逾時。");
        }

        var (host, port) = ParseUrl(options.Url!);

        // 連線建立後若伺服器停止回應，LDAPNETWORK_TIMEOUT 無效（#120 實測）。bind 由 CreateConnection 設的 LDAP_OPT_TIMEOUT
        // 限制；bind 之後的操作靠 Timeout，但它不可靠（.NET 10 的 timeval 版面錯誤，dotnet/runtime#136587），可能遠超過設定值。
        // 因此仍須由應用程式設 WaitAsync 期限，且不可在背景呼叫返回前提前 Dispose 連線。
        // Timeout 準時生效時只取整數秒（不足 1 秒變 0，立即逾時），故向上取整，避免早於 WaitAsync 期限（#179）。
        var connectionTimeout = TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds));
        var work = Task.Run(() =>
        {
            using var connection = CreateConnection(host, port, connectionTimeout, options);
            return action(connection);
        });

        try
        {
            return await work.WaitAsync(remaining, cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new DirectoryUnavailableException("OpenLDAP 操作逾時。", ex);
        }
    }

    private static (string Host, int Port) ParseUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, "ldaps", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new DirectoryUnavailableException("OpenLDAP 僅支援 ldaps:// 連線組態。");
        }

        return (uri.Host, uri.Port > 0 ? uri.Port : 636);
    }

    private static void SendPasswordModify(LdapConnection connection, string currentPassword, string newPassword)
    {
        var writer = new AsnWriter(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            writer.WriteOctetString(Encoding.UTF8.GetBytes(currentPassword), new Asn1Tag(TagClass.ContextSpecific, 1));
            writer.WriteOctetString(Encoding.UTF8.GetBytes(newPassword), new Asn1Tag(TagClass.ContextSpecific, 2));
        }

        var request = new ExtendedRequest(PasswordModifyOid, writer.Encode());
        request.Controls.Add(new DirectoryControl(PasswordPolicyOid, null, isCritical: false, serverSide: true));
        connection.SendRequest(request);
    }

    private static void ThrowMappedOperationException(DirectoryOperationException ex)
    {
        var policyError = ParsePolicyError(ex.Response);
        if (policyError is 5 or 8)
        {
            throw new DirectoryPasswordPolicyException(policyError.Value, "新密碼不符合目錄密碼政策。");
        }

        if (ex.Response is { ResultCode: ResultCode.UnwillingToPerform } && policyError is null)
        {
            // 若沒有 ppolicy 控制項，可能是 olcReadOnly=TRUE 或伺服器拒絕寫入。
            throw new DirectoryUnavailableException("OpenLDAP 拒絕寫入操作。", ex);
        }

        throw new DirectoryUnavailableException("OpenLDAP 目錄操作失敗。", ex);
    }

    private static int? ParsePolicyError(DirectoryResponse? response)
    {
        var control = response?.Controls?.FirstOrDefault(c => c.Type == PasswordPolicyOid);
        if (control is null)
        {
            return null;
        }

        var sequence = new AsnReader(control.GetValue(), AsnEncodingRules.BER).ReadSequence();
        var errorTag = new Asn1Tag(TagClass.ContextSpecific, 1);
        while (sequence.HasData)
        {
            if (sequence.PeekTag().HasSameClassAndValue(errorTag))
            {
                return sequence.ReadEnumeratedBytes(errorTag).Span[0];
            }

            sequence.ReadEncodedValue();
        }

        return null;
    }

    private static bool IsDirectoryTransportFailure(Exception ex) =>
        ex is TimeoutException or IOException
        || (ex is LdapException ldap && ldap.ErrorCode != 49);

    private static string? GetSingleAttribute(SearchResultEntry entry, string name)
    {
        if (!entry.Attributes.Contains(name) || entry.Attributes[name].Count == 0)
        {
            return null;
        }

        return entry.Attributes[name][0]?.ToString();
    }

    private static DateTimeOffset? ParseGeneralizedTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string[] formats = ["yyyyMMddHHmmss'Z'", "yyyyMMddHHmmss.f'Z'", "yyyyMMddHHmmss.ffffff'Z'"];
        return DateTimeOffset.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }
}

using System.DirectoryServices.Protocols;
using System.Formats.Asn1;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace LdapProbe;

/// <summary>.NET on Linux 連 OpenLDAP 的最小呼叫法（#120 PoC，#125 參考）。</summary>
public static class Ldap
{
    public const string PasswordPolicyOid = "1.3.6.1.4.1.42.2.27.8.5.1";
    private const string PasswordModifyOid = "1.3.6.1.4.1.4203.1.11.1";

    // libldap 的等待被訊號中斷（如 .NET 結束子行程的 SIGCHLD）時預設回 81，而伺服器可能已完成操作。
    // LDAP_OPT_RESTART 讓它重試；.NET 沒有對應的 SessionOptions，也沒有環境變數，只能在建立連線前設全域值。
    static Ldap() => ldap_set_option(IntPtr.Zero, option: 0x0009, value: 1);

    [DllImport("libldap.so.2")]
    private static extern int ldap_set_option(IntPtr ld, int option, IntPtr value);

    /// <param name="caDirectory">只信任此目錄內的 CA；null 表示沿用 libldap 的設定（LDAPTLS_CACERT）。</param>
    public static LdapConnection Connect(string host, int port, string? caDirectory = null, bool tls = true)
    {
        var connection = new LdapConnection(new LdapDirectoryIdentifier(host, port))
        {
            AuthType = AuthType.Basic,
            AutoBind = false,
            // #179：須明顯大於案例的呼叫端期限（3 秒），否則兩者同時到，丟出的例外型別不固定。
            Timeout = TimeSpan.FromSeconds(10),
        };
        connection.SessionOptions.ProtocolVersion = 3;
        if (tls)
        {
            connection.SessionOptions.SecureSocketLayer = true;
            if (caDirectory is not null)
            {
#pragma warning disable CA1416 // 只在 Linux 執行（正式環境與測試容器皆是），Windows 不支援這兩個 LDAP 選項
                connection.SessionOptions.TrustedCertificatesDirectory = caDirectory;
                connection.SessionOptions.StartNewTlsSessionContext();
#pragma warning restore CA1416
            }
        }

        return connection;
    }

    public static void Bind(LdapConnection connection, string dn, string password) =>
        connection.Bind(new NetworkCredential(dn, password));

    /// <summary>
    /// 連線建立後伺服器停止回應時，Timeout 不可靠（dotnet/runtime#136587）、LDAPNETWORK_TIMEOUT 無效（#120 實測），
    /// 須由呼叫端設期限。逾時丟 TimeoutException；<paramref name="pending"/> 仍占著一條執行緒與連線，
    /// 它結束前不可 Dispose 連線。
    /// </summary>
    public static Task<DirectoryResponse> SendWithDeadlineAsync(
        LdapConnection connection, DirectoryRequest request, TimeSpan deadline, out Task pending)
    {
        var send = Task.Run(() => connection.SendRequest(request));
        pending = send;
        return send.WaitAsync(deadline);
    }

    /// <summary>RFC 3062 Password Modify（改目前身分的密碼）。</summary>
    public static void ChangePassword(LdapConnection connection, string? current, string next, bool policyControl = false)
    {
        var writer = new AsnWriter(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            if (current is not null)
            {
                writer.WriteOctetString(Encoding.UTF8.GetBytes(current), new Asn1Tag(TagClass.ContextSpecific, 1));
            }

            writer.WriteOctetString(Encoding.UTF8.GetBytes(next), new Asn1Tag(TagClass.ContextSpecific, 2));
        }

        var request = new ExtendedRequest(PasswordModifyOid, writer.Encode());
        if (policyControl)
        {
            request.Controls.Add(new DirectoryControl(PasswordPolicyOid, null, isCritical: false, serverSide: true));
        }

        connection.SendRequest(request);
    }

    /// <summary>密碼政策回應控制項的 error 欄位（5＝強度不足、8＝歷史）；沒有控制項或沒有錯誤回 null。</summary>
    public static int? PolicyError(DirectoryResponse? response)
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

    /// <summary>LDAP result code；TLS 失敗與連不上是 81，回應遺失（被拒但無 Response）回 null。</summary>
    public static int? ResultCode(Exception exception) => exception switch
    {
        LdapException ldap => ldap.ErrorCode,
        DirectoryOperationException { Response: { } response } => (int)response.ResultCode,
        _ => null,
    };
}

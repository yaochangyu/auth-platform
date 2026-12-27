using IdentityApi.Contracts;

namespace IdentityApi.Repositories;

// 已連結應用程式 = auth-server（OpenIddict）上該會員同意過的永久授權（type=permanent、status=valid）。
// 授權伺服器已併入同一服務（ADR 0013），經 OpenIddict Manager 存取。
public record ConnectedAppGrant(
    Guid Id,
    string AppName,
    string AppIdentifier,
    string[] Scopes,
    DateTimeOffset AuthorizedAt,
    DateTimeOffset? LastUsedAt,
    IReadOnlyList<ConsentedAppField> ConsentedFields);

public enum RevokeFieldOutcome
{
    Success,
    NotFound,
    RequiredFieldCannotBeRevoked,
}

public interface IConnectedAppRepository
{
    Task<List<ConnectedAppGrant>> FindActiveGrantsAsync(Guid memberId, CancellationToken cancellationToken);

    /// <summary>
    /// 撤銷該會員的某筆授權，並讓掛在其下的所有 Token（含 Refresh Token）失效。
    /// 同時以授權 Id 與擁有者 MemberId 比對，查無、已撤銷或非本人持有一律回傳 false，
    /// 讓呼叫端統一回應 404，防止 IDOR（不洩漏其他會員是否持有該筆授權）。
    /// </summary>
    Task<bool> RevokeGrantAsync(Guid grantId, Guid memberId, CancellationToken cancellationToken);

    Task<RevokeFieldOutcome> RevokeOptionalFieldAsync(Guid grantId, Guid memberId, string field, CancellationToken cancellationToken);

    /// <summary>撤銷該會員全部 Token（改密碼、重設密碼用），冪等。須在會員變更的交易內呼叫。</summary>
    Task RevokeAllTokensAsync(Guid memberId, CancellationToken cancellationToken);

    /// <summary>撤銷該會員全部授權與其 Token（登出所有裝置用），冪等。須在會員變更的交易內呼叫。</summary>
    Task RevokeAllGrantsAsync(Guid memberId, CancellationToken cancellationToken);
}

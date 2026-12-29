using IdentityApi.Entities;

namespace IdentityApi.Repositories;

// 角色異動的交易。沒有 CommitAsync 就釋放等於全部回復，角色鎖也隨交易釋放。
public interface IRoleChangeTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public record RoleChangeAudit(
    DateTimeOffset OccurredAt,
    Guid ActorId,
    string ClientIp,
    string Action,
    Guid TargetId,
    string BeforeJson,
    string AfterJson,
    string DetailsJson);

public interface IAdministratorRepository
{
    // 唯讀（不追蹤），依建立時間遞增。
    Task<List<Member>> ListAdministratorsAsync(CancellationToken cancellationToken);

    // email 須已轉小寫；不限角色，其餘同上。
    Task<List<Member>> ListByEmailAsync(string email, CancellationToken cancellationToken);

    // 回傳追蹤中的實體：直接改屬性即可，由 SaveRoleChangeAsync 寫入，不可呼叫 Update（整列覆寫會蓋掉別人同時改的欄位）。
    // 異動對象必須在取得角色鎖之後才讀。同一請求內已讀過的會員會拿到同一個實體與舊值，不可用來重新確認操作者權限。
    Task<Member?> FindByIdAsync(Guid memberId, CancellationToken cancellationToken);

    // 開交易並取得角色鎖。必須在密碼驗證之後呼叫（密碼驗證自帶交易）。
    Task<IRoleChangeTransaction> BeginRoleChangeAsync(CancellationToken cancellationToken);

    // 一律讀資料庫現值；鎖內重查操作者只能用它。
    Task<bool> IsActiveSuperAdminAsync(Guid memberId, CancellationToken cancellationToken);

    // 要排在狀態規則之後：表不存在時，不可異動的對象仍回該對象的錯誤。
    Task<bool> IsAuditReadyAsync(CancellationToken cancellationToken);

    // 送出這個 Scoped DbContext 上所有未存的變更（角色、戳記、SessionStore 暫存的撤銷、通知信），但不提交。
    // 失敗丟 DbUpdateException，不可接住，照實回 500。不在 BeginRoleChangeAsync 的交易內呼叫會丟例外。
    Task SaveRoleChangeAsync(OutboxMessage notification, CancellationToken cancellationToken);

    // 失敗丟 DbException，之後交易已不能用，只能返回、不可提交。不在 BeginRoleChangeAsync 的交易內呼叫會丟例外。
    // 不可改成 EF Add＋SaveChanges：丟出的 DbUpdateException 不是 DbException，會從 503 變 500。
    Task WriteRoleChangeAuditAsync(RoleChangeAudit entry, CancellationToken cancellationToken);
}

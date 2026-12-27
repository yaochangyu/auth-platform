using AuthShared;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.OAuth;

public record ApprovedAppField(string Field, bool Required, string Purpose);

public record FieldConsentDetail(string Field, string Label, bool Required, string Purpose, bool IsFilled);

public record ConsentedAppField(string Field, string Label, bool Required, string Purpose);

/// <summary>第三方會員資料欄位授權的共用查詢、過濾與同意紀錄管理服務。</summary>
public class FieldConsentService(IdentityApiDbContext db)
{
    private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [MemberConsentFields.Nickname] = "暱稱",
        [MemberConsentFields.Email] = "Email",
        [MemberConsentFields.Birthday] = "生日",
        [MemberConsentFields.Education] = "學歷",
        [MemberConsentFields.JobTitle] = "職稱",
        [MemberConsentFields.Address] = "通訊地址",
        [MemberConsentFields.PhoneNumber] = "手機號碼",
    };

    public static string GetLabel(string field) => Labels.GetValueOrDefault(field, field);

    public static bool IsValidField(string field) => Labels.ContainsKey(field);

    public static bool IsFieldFilled(Member member, string field) => field switch
    {
        MemberConsentFields.Nickname => !string.IsNullOrWhiteSpace(member.DisplayName),
        MemberConsentFields.Email => !string.IsNullOrWhiteSpace(member.Email),
        MemberConsentFields.Birthday => member.Birthday is not null,
        MemberConsentFields.Education => !string.IsNullOrWhiteSpace(member.Education),
        MemberConsentFields.JobTitle => !string.IsNullOrWhiteSpace(member.JobTitle),
        MemberConsentFields.Address => !string.IsNullOrWhiteSpace(member.Address),
        MemberConsentFields.PhoneNumber => member.PhoneVerifiedAt is not null && !string.IsNullOrWhiteSpace(member.PhoneNumber),
        _ => false,
    };

    public async Task<List<ApprovedAppField>> GetApprovedAppFieldsAsync(string clientId, CancellationToken ct)
    {
        return await db.Database
            .SqlQuery<ApprovedAppField>($"""
                select f.field as "Field", f.required as "Required", f.purpose as "Purpose"
                from developer_application_field_consents f
                inner join developer_applications a on a.id = f.application_id
                where a.client_id = {clientId} and f.stage = {MemberConsentFields.StageApproved}
                order by f.field
                """)
            .ToListAsync(ct);
    }

    public async Task<bool> NeedsReconsentAsync(
        string authorizationId,
        IReadOnlyList<ApprovedAppField> approvedFields,
        CancellationToken ct)
    {
        if (approvedFields.Count == 0)
        {
            return false;
        }

        var consents = await db.MemberFieldConsents
            .Where(x => x.AuthorizationId == authorizationId)
            .ToDictionaryAsync(x => x.Field, ct);

        foreach (var approved in approvedFields)
        {
            if (!consents.TryGetValue(approved.Field, out var consent))
            {
                return true;
            }

            if (consent.Purpose != approved.Purpose)
            {
                return true;
            }

            if (approved.Required && consent.RevokedAt is not null)
            {
                return true;
            }
        }

        return false;
    }

    public async Task SaveMemberConsentsAsync(
        string authorizationId,
        Guid memberId,
        string clientId,
        IReadOnlyList<ApprovedAppField> approvedFields,
        IReadOnlyCollection<string> selectedFields,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (approvedFields.Count == 0)
        {
            return;
        }

        var existing = await db.MemberFieldConsents
            .Where(x => x.AuthorizationId == authorizationId)
            .ToDictionaryAsync(x => x.Field, ct);

        foreach (var approved in approvedFields)
        {
            var isConsented = approved.Required || selectedFields.Contains(approved.Field);
            var revokedAt = isConsented ? (DateTimeOffset?)null : now;

            if (existing.TryGetValue(approved.Field, out var record))
            {
                record.Required = approved.Required;
                record.Purpose = approved.Purpose;
                record.RevokedAt = revokedAt;
                if (isConsented)
                {
                    record.ConsentedAt = now;
                }
            }
            else
            {
                db.MemberFieldConsents.Add(new MemberFieldConsent
                {
                    Id = Guid.NewGuid(),
                    AuthorizationId = authorizationId,
                    MemberId = memberId,
                    ClientId = clientId,
                    Field = approved.Field,
                    Required = approved.Required,
                    Purpose = approved.Purpose,
                    ConsentedAt = now,
                    RevokedAt = revokedAt,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// 依「應用生效核准」與「會員已同意且未收回」交集過濾資料。
    /// 若應用與會員皆無欄位授權設定（既有未遷移舊測試），回傳 null 代表沿用舊 Scope 邏輯。
    /// </summary>
    public async Task<Dictionary<string, object?>?> GetFilteredDataAsync(
        Member member,
        string clientId,
        string? authorizationId,
        bool forUserInfo,
        CancellationToken ct)
    {
        var approvedFields = await this.GetApprovedAppFieldsAsync(clientId, ct);
        var consents = string.IsNullOrEmpty(authorizationId)
            ? []
            : await db.MemberFieldConsents
                .Where(x => x.AuthorizationId == authorizationId)
                .ToListAsync(ct);

        if (approvedFields.Count == 0 && consents.Count == 0)
        {
            return null;
        }

        var activeConsented = consents
            .Where(x => x.RevokedAt is null)
            .Select(x => x.Field)
            .ToHashSet(StringComparer.Ordinal);

        var result = new Dictionary<string, object?>();
        if (forUserInfo)
        {
            result["sub"] = member.Id.ToString();
            result["account_type"] = member.AuthSource == AuthSources.Ldap ? "employee" : "general";
        }
        else
        {
            result["id"] = member.Id;
        }

        foreach (var approved in approvedFields)
        {
            if (!activeConsented.Contains(approved.Field))
            {
                continue;
            }

            switch (approved.Field)
            {
                case MemberConsentFields.Nickname:
                    result[MemberConsentFields.Nickname] = member.DisplayName;
                    break;
                case MemberConsentFields.Email:
                    result[MemberConsentFields.Email] = member.Email;
                    if (forUserInfo)
                    {
                        result["email_verified"] = !string.IsNullOrEmpty(member.Email) && member.EmailVerifiedAt is not null;
                    }
                    break;
                case MemberConsentFields.Birthday:
                    result[MemberConsentFields.Birthday] = member.Birthday?.ToString("yyyy-MM-dd");
                    break;
                case MemberConsentFields.Education:
                    result[MemberConsentFields.Education] = member.Education;
                    break;
                case MemberConsentFields.JobTitle:
                    result[MemberConsentFields.JobTitle] = member.JobTitle;
                    break;
                case MemberConsentFields.Address:
                    result[MemberConsentFields.Address] = member.Address;
                    break;
                case MemberConsentFields.PhoneNumber:
                    result[MemberConsentFields.PhoneNumber] =
                        member.PhoneVerifiedAt is not null ? member.PhoneNumber : null;
                    break;
            }
        }

        return result;
    }

    public async Task<List<ConsentedAppField>> GetConsentedFieldsForAuthorizationAsync(
        string authorizationId,
        string clientId,
        CancellationToken ct)
    {
        var approved = await this.GetApprovedAppFieldsAsync(clientId, ct);
        var approvedMap = approved.ToDictionary(x => x.Field, StringComparer.Ordinal);
        var consents = await db.MemberFieldConsents
            .Where(x => x.AuthorizationId == authorizationId && x.RevokedAt == null)
            .OrderBy(x => x.Field)
            .ToListAsync(ct);

        var result = new List<ConsentedAppField>();
        foreach (var c in consents)
        {
            if (approvedMap.TryGetValue(c.Field, out var current))
            {
                result.Add(new ConsentedAppField(current.Field, GetLabel(current.Field), current.Required, current.Purpose));
            }
        }

        return result;
    }
}

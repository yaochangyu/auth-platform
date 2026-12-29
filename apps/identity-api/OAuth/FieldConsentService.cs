using System.Security.Claims;
using AuthShared;
using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.OAuth;

public record ApprovedAppField(string Field, bool Required, string Purpose, DateTimeOffset? AddedAt = null);

public record FieldConsentDetail(string Field, string Label, bool Required, string Purpose, bool IsFilled);

/// <summary>第三方會員資料欄位授權的共用查詢、過濾與同意紀錄管理服務。</summary>
public class FieldConsentService(IdentityApiDbContext db, IOpenIddictApplicationManager applications)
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
                select f.field as "Field", f.required as "Required", f.purpose as "Purpose", f.added_at as "added_at"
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

            if ((consent.RevokedAt ?? consent.ConsentedAt) < approved.AddedAt)
            {
                return true;
            }

            if (approved.Required && (consent.RevokedAt is not null || !consent.Required))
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
    /// 判斷是否為第三方（非第一方 Cookie 與非 Implicit Client）的 UserInfo 請求；
    /// 若為第一方回傳 null，若為第三方則一律強制回傳過濾後字典（不 fail-open）。
    /// </summary>
    public async Task<Dictionary<string, object?>?> TryGetThirdPartyUserInfoAsync(
        ClaimsPrincipal user,
        Guid memberId,
        CancellationToken ct)
    {
        var clientId = await this.GetThirdPartyClientIdAsync(user, ct);
        if (clientId is null)
        {
            return null;
        }

        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(x => x.Id == memberId, ct);
        return member is null
            ? null
            : await this.BuildFilteredDataAsync(member, clientId, user.GetAuthorizationId(), forUserInfo: true, ct);
    }

    /// <summary>
    /// 判斷是否為第三方（非第一方 Cookie 與非 Implicit Client）的 Profile 請求；
    /// 若為第一方回傳 null，若為第三方則一律強制回傳過濾後字典（不 fail-open）。
    /// </summary>
    public async Task<(bool IsThirdParty, Dictionary<string, object?>? Profile)> TryGetThirdPartyProfileAsync(
        ClaimsPrincipal user,
        Guid memberId,
        CancellationToken ct)
    {
        var clientId = await this.GetThirdPartyClientIdAsync(user, ct);
        if (clientId is null)
        {
            return (false, null);
        }

        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(x => x.Id == memberId, ct);
        if (member is null)
        {
            return (true, null);
        }

        var filtered = await this.BuildFilteredDataAsync(member, clientId, user.GetAuthorizationId(), forUserInfo: false, ct);
        return (true, filtered);
    }

    private async Task<string?> GetThirdPartyClientIdAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme)
        {
            return null;
        }

        var clientId = user.FindFirstValue(Claims.ClientId);
        if (string.IsNullOrEmpty(clientId))
        {
            return null;
        }

        return await this.IsImplicitClientAsync(clientId, ct) ? null : clientId;
    }

    private async Task<bool> IsImplicitClientAsync(string? clientId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(clientId))
        {
            return false;
        }

        var application = await applications.FindByClientIdAsync(clientId, ct);
        return application is not null && await applications.GetConsentTypeAsync(application, ct) == ConsentTypes.Implicit;
    }

    public async Task<bool> CanReadFieldOrImplicitAsync(string? clientId, string? authorizationId, string field, CancellationToken ct)
    {
        if (await this.IsImplicitClientAsync(clientId, ct))
        {
            return true;
        }

        var readable = await this.GetReadableApprovedFieldsAsync(clientId, authorizationId, ct);
        return readable.Any(x => x.Field == field);
    }

    private async Task<List<ApprovedAppField>> GetReadableApprovedFieldsAsync(
        string? clientId,
        string? authorizationId,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(authorizationId))
        {
            return [];
        }

        var approvedFields = await this.GetApprovedAppFieldsAsync(clientId, ct);
        if (approvedFields.Count == 0)
        {
            return [];
        }

        var activeConsented = await db.MemberFieldConsents
            .Where(x => x.AuthorizationId == authorizationId && x.RevokedAt == null)
            .ToDictionaryAsync(x => x.Field, x => x.ConsentedAt, StringComparer.Ordinal, ct);

        return approvedFields
            .Where(x => activeConsented.TryGetValue(x.Field, out var consentedAt) && !(consentedAt < x.AddedAt))
            .ToList();
    }

    private async Task<Dictionary<string, object?>> BuildFilteredDataAsync(
        Member member,
        string clientId,
        string? authorizationId,
        bool forUserInfo,
        CancellationToken ct)
    {
        var readableFields = await this.GetReadableApprovedFieldsAsync(clientId, authorizationId, ct);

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

        foreach (var approved in readableFields)
        {

            switch (approved.Field)
            {
                case MemberConsentFields.Nickname:
                    result[MemberConsentFields.Nickname] = NullIfWhiteSpace(member.DisplayName);
                    break;
                case MemberConsentFields.Email:
                    var email = NullIfWhiteSpace(member.Email);
                    result[MemberConsentFields.Email] = email;
                    if (forUserInfo)
                    {
                        result["email_verified"] = email is not null && member.EmailVerifiedAt is not null;
                    }
                    break;
                case MemberConsentFields.Birthday:
                    result[MemberConsentFields.Birthday] = member.Birthday?.ToString("yyyy-MM-dd");
                    break;
                case MemberConsentFields.Education:
                    result[MemberConsentFields.Education] = NullIfWhiteSpace(member.Education);
                    break;
                case MemberConsentFields.JobTitle:
                    result[MemberConsentFields.JobTitle] = NullIfWhiteSpace(member.JobTitle);
                    break;
                case MemberConsentFields.Address:
                    result[MemberConsentFields.Address] = NullIfWhiteSpace(member.Address);
                    break;
                case MemberConsentFields.PhoneNumber:
                    result[MemberConsentFields.PhoneNumber] =
                        member.PhoneVerifiedAt is not null ? NullIfWhiteSpace(member.PhoneNumber) : null;
                    break;
            }
        }

        return result;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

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
            if (approvedMap.TryGetValue(c.Field, out var current) && !(c.ConsentedAt < current.AddedAt))
            {
                result.Add(new ConsentedAppField(c.Field, GetLabel(c.Field), c.Required && current.Required, c.Purpose));
            }
        }

        return result;
    }

    public async Task<Dictionary<string, List<ConsentedAppField>>> GetConsentedFieldsForAuthorizationsAsync(
        IReadOnlyCollection<(string AuthorizationId, string ClientId)> targets,
        CancellationToken ct)
    {
        var result = new Dictionary<string, List<ConsentedAppField>>(StringComparer.Ordinal);
        if (targets.Count == 0)
        {
            return result;
        }

        var authIds = targets.Select(t => t.AuthorizationId).Distinct(StringComparer.Ordinal).ToArray();
        var clientIds = targets.Select(t => t.ClientId).Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.Ordinal).ToArray();
        if (clientIds.Length == 0)
        {
            return result;
        }

        var approvedRows = await db.Database
            .SqlQuery<ApprovedAppFieldWithClientId>($"""
                select a.client_id as "client_id", f.field as "field", f.required as "required", f.purpose as "purpose", f.added_at as "added_at"
                from developer_application_field_consents f
                inner join developer_applications a on a.id = f.application_id
                where a.client_id = any({clientIds}) and f.stage = {MemberConsentFields.StageApproved}
                order by f.field
                """)
            .ToListAsync(ct);

        var approvedByClient = approvedRows
            .GroupBy(x => x.ClientId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.ToDictionary(x => x.Field, StringComparer.Ordinal),
                StringComparer.Ordinal);

        var consents = await db.MemberFieldConsents
            .AsNoTracking()
            .Where(x => authIds.Contains(x.AuthorizationId) && x.RevokedAt == null)
            .OrderBy(x => x.Field)
            .ToListAsync(ct);

        var consentsByAuth = consents
            .GroupBy(x => x.AuthorizationId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        foreach (var (authorizationId, clientId) in targets)
        {
            if (result.ContainsKey(authorizationId)
                || !approvedByClient.TryGetValue(clientId, out var approvedMap)
                || !consentsByAuth.TryGetValue(authorizationId, out var authConsents))
            {
                continue;
            }

            var fields = new List<ConsentedAppField>();
            foreach (var c in authConsents)
            {
                if (approvedMap.TryGetValue(c.Field, out var current) && !(c.ConsentedAt < current.AddedAt))
                {
                    fields.Add(new ConsentedAppField(c.Field, GetLabel(c.Field), c.Required && current.Required, c.Purpose));
                }
            }

            result[authorizationId] = fields;
        }

        return result;
    }

    private sealed record ApprovedAppFieldWithClientId(string ClientId, string Field, bool Required, string Purpose, DateTimeOffset? AddedAt);
}

using System.Collections.Concurrent;
using System.Text.Json;

namespace DemoHub.Infrastructure;

public sealed record PendingFlow(
    string State,
    string Kind,
    string Slug,
    string CodeVerifier,
    string CodeChallenge,
    string RedirectUri,
    string RequestedScopes,
    string AuthorizeUrl,
    DateTimeOffset CreatedAt);

public sealed record OAuthTraceStep(
    string Step,
    string Method,
    string Endpoint,
    int? StatusCode,
    DateTimeOffset Timestamp,
    object? Detail);

public sealed class SiteSessionState
{
    public required string SessionId { get; init; }

    public required string Slug { get; init; }

    public string? AccessToken { get; set; }

    public string? IdToken { get; set; }

    public string? RefreshToken { get; set; }

    public string? TokenType { get; set; }

    public string? Scope { get; set; }

    public int? ExpiresIn { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public JsonElement? UserInfo { get; set; }

    public string? LastError { get; set; }

    public string? LastCodeVerifier { get; set; }

    public string? LastCodeChallenge { get; set; }

    public string? LastAuthorizeUrl { get; set; }

    public List<OAuthTraceStep> Trace { get; } = [];
}

public sealed class DevSessionState
{
    public required string SessionId { get; init; }

    public required string AccessToken { get; set; }

    public string? Email { get; set; }

    public string? Sub { get; set; }

    public string? Nickname { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class OAuthFlowStore(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<string, PendingFlow> _pending = new();
    private readonly ConcurrentDictionary<string, SiteSessionState> _siteSessions = new();
    private readonly ConcurrentDictionary<string, DevSessionState> _devSessions = new();

    public void SavePending(PendingFlow flow)
    {
        this.PruneExpiredPending();
        this._pending[flow.State] = flow;
    }

    public PendingFlow? TakePending(string state, string expectedKind, string? expectedSlug = null)
    {
        if (!this._pending.TryRemove(state, out var flow))
        {
            return null;
        }

        if (timeProvider.GetUtcNow() - flow.CreatedAt > TimeSpan.FromMinutes(10))
        {
            return null;
        }

        if (flow.Kind != expectedKind)
        {
            return null;
        }

        if (expectedSlug is not null && flow.Slug != expectedSlug)
        {
            return null;
        }

        return flow;
    }

    public SiteSessionState GetOrCreateSiteSession(string? sessionId, string slug)
    {
        if (!string.IsNullOrWhiteSpace(sessionId)
            && this._siteSessions.TryGetValue(sessionId, out var existing)
            && existing.Slug == slug)
        {
            return existing;
        }

        var created = new SiteSessionState
        {
            SessionId = PkceHelper.GenerateRandom(24),
            Slug = slug,
        };
        this._siteSessions[created.SessionId] = created;
        return created;
    }

    public SiteSessionState? GetSiteSession(string? sessionId, string slug)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        return this._siteSessions.TryGetValue(sessionId, out var session) && session.Slug == slug
            ? session
            : null;
    }

    public void RemoveSiteSession(string? sessionId)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            this._siteSessions.TryRemove(sessionId, out _);
        }
    }

    public void RemoveSessionsForSlug(string slug)
    {
        foreach (var pair in this._siteSessions.Where(entry => entry.Value.Slug == slug).ToList())
        {
            this._siteSessions.TryRemove(pair.Key, out _);
        }
    }

    public DevSessionState SaveDevSession(DevSessionState session)
    {
        this._devSessions[session.SessionId] = session;
        return session;
    }

    public DevSessionState? GetDevSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        if (!this._devSessions.TryGetValue(sessionId, out var session))
        {
            return null;
        }

        if (session.ExpiresAt <= timeProvider.GetUtcNow())
        {
            this._devSessions.TryRemove(sessionId, out _);
            return null;
        }

        return session;
    }

    public void RemoveDevSession(string? sessionId)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            this._devSessions.TryRemove(sessionId, out _);
        }
    }

    private void PruneExpiredPending()
    {
        var cutoff = timeProvider.GetUtcNow() - TimeSpan.FromMinutes(10);
        foreach (var pair in this._pending)
        {
            if (pair.Value.CreatedAt < cutoff)
            {
                this._pending.TryRemove(pair.Key, out _);
            }
        }
    }
}

namespace AuthShared.Web;

/// <summary>
/// 容器環境中對外 Authority（例如 http://localhost:8091）與內部容器網路位址（例如 http://identity-api:8091）不同；
/// 保留 TokenValidationParameters.ValidIssuer 的對外位址，僅將 Discovery / JWKS 背後請求轉送到內部網路。
/// </summary>
public sealed class AuthorityBackchannelHandler(string publicAuthority, string internalAuthority) : HttpClientHandler
{
    private readonly Uri _publicUri = new(publicAuthority);
    private readonly Uri _internalUri = new(internalAuthority);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri
            && string.Equals(uri.Host, this._publicUri.Host, StringComparison.OrdinalIgnoreCase)
            && uri.Port == this._publicUri.Port)
        {
            var rewritten = new UriBuilder(uri)
            {
                Scheme = this._internalUri.Scheme,
                Host = this._internalUri.Host,
                Port = this._internalUri.Port,
            };
            request.RequestUri = rewritten.Uri;
        }

        return base.SendAsync(request, cancellationToken);
    }
}

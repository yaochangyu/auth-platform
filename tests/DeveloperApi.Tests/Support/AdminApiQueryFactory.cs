extern alias admin;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace DeveloperApi.Tests.Support;

/// <summary>供驗證 admin-api 能查到 developer-api 寫入的稽核紀錄。</summary>
public class AdminApiQueryFactory(string connectionString) : WebApplicationFactory<admin::Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:AdminApiDb", connectionString);
        builder.UseSetting("Admin:DeveloperWebPublicBaseUrl", "https://developer.test");

        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = TestJwtIssuer.Issuer };
                configuration.SigningKeys.Add(TestJwtIssuer.SigningKey);
                options.Authority = null;
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            });
        });
    }
}

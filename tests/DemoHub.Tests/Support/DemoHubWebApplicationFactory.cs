using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace DemoHub.Tests.Support;

public class DemoHubWebApplicationFactory(string connectionString) : WebApplicationFactory<Program>
{
    public List<IInterceptor> DbInterceptors { get; } = [];

    public HttpMessageHandler? DeveloperApiHandler { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:DemoHubDb", connectionString);

        builder.ConfigureServices(services =>
        {
            if (this.DbInterceptors.Count > 0)
            {
                services.AddSingleton<IDbContextOptionsConfiguration<DemoHub.Infrastructure.DemoHubDbContext>>(
                    new InterceptorDbContextOptionsConfiguration(this.DbInterceptors));
            }

            if (this.DeveloperApiHandler is not null)
            {
                services.PostConfigureAll<HttpClientFactoryOptions>(options =>
                    options.HttpMessageHandlerBuilderActions.Add(handler =>
                        handler.PrimaryHandler = this.DeveloperApiHandler));
            }
        });
    }

    private sealed class InterceptorDbContextOptionsConfiguration(IEnumerable<IInterceptor> interceptors)
        : IDbContextOptionsConfiguration<DemoHub.Infrastructure.DemoHubDbContext>
    {
        public void Configure(IServiceProvider serviceProvider, DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.AddInterceptors(interceptors);
    }
}

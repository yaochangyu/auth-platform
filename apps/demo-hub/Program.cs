using System.Text.Json.Serialization;
using DemoHub.Contracts;
using AuthShared.Web;
using DemoHub.Infrastructure;
using DemoHub.Validators;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<DemoHubOptions>(builder.Configuration.GetSection(DemoHubOptions.SectionName));

builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddPlatformProblemDetails();
builder.Services.AddDemoHubHealthChecks();
builder.Services.AddHttpClient();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddSingleton<OAuthFlowStore>();
builder.Services.AddScoped<IValidator<CreateDemoSiteRequest>, CreateDemoSiteValidator>();
builder.Services.AddScoped<IValidator<UpdateDemoSiteRequest>, UpdateDemoSiteValidator>();
builder.Services.AddScoped<IValidator<ProvisionDemoSiteRequest>, ProvisionDemoSiteValidator>();

var dataProtection = builder.Services.AddDataProtection().SetApplicationName("auth-platform");
if (builder.Configuration["Auth:DataProtectionKeyDirectory"] is { Length: > 0 } keyDirectory)
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
}

builder.Services.AddDbContext<DemoHubDbContext>(options =>
    options.UseNpgsql(
            builder.Configuration.GetConnectionString("DemoHubDb"),
            npgsql => npgsql.MigrationsHistoryTable(DemoHubDbContext.MigrationsHistoryTable))
        .UseSnakeCaseNamingConvention());

var app = builder.Build();

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapControllers();
app.MapDemoHubHealthChecks();
app.MapFallbackToFile("index.html");

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DemoHubDbContext>();
    await db.Database.MigrateAsync();
    await DemoSiteSeeder.SeedAsync(
        db,
        scope.ServiceProvider.GetRequiredService<SecretProtector>(),
        scope.ServiceProvider.GetRequiredService<IOptions<DemoHubOptions>>(),
        scope.ServiceProvider.GetRequiredService<TimeProvider>(),
        CancellationToken.None);
}

await app.RunAsync();

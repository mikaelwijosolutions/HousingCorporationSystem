using Fjallsatern.Core.Data;
using Fjallsatern.Core.Integrations;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Fjallsatern.Web.Components;
using Fjallsatern.Web.Components.Account;
using Fjallsatern.Web.Services;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using MudBlazor.Services;

SwedishCulture.ApplyAsDefault();
var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddMudServices();
builder.Services.AddTransient<MudBlazor.MudLocalizer, SwedishMudLocalizer>();

// ---- Database (MySQL) ----
var connectionString = config.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContextFactory<AppDbContext>(o => o.UseMySQL(connectionString));
builder.Services.AddScoped<ScopedDbContextFactory>();
builder.Services.AddScoped<MemberData>();
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

// ---- Encryption of personnummer and bank accounts ----
var fieldOptions = config.GetSection("Security").Get<FieldProtectorOptions>() ?? new();
builder.Services.AddSingleton<IFieldProtector>(_ => new AesGcmFieldProtector(fieldOptions));
builder.Services.AddScoped<MemberMatcher>();
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<ArrivalService>();
builder.Services.AddScoped<ShareMarket>();
builder.Services.AddScoped<MarketNotifier>();
// Systeminställningar (prices, notification addresses). "Stay" in appsettings only gives the defaults.
builder.Services.AddSingleton(sp => new SystemSettings(sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
    config.GetSection("Stay").Get<SettingsValues>() ?? new SettingsValues()));
builder.Services.AddSingleton<AdminInboxSignal>();
builder.Services.AddScoped<ArrivalNotifier>();
builder.Services.AddSingleton<CleaningReminderService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CleaningReminderService>());
builder.Services.AddScoped<StaffUsers>();
builder.Services.AddScoped<RentalWorkflow>();
builder.Services.AddScoped<SpirisMembers>();
builder.Services.AddScoped<SpirisMemberSync>();

// ---- External systems (OAuth2), e.g. Spiris ----
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<OAuth2Service>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient<SpirisClient>(c => c.Timeout = TimeSpan.FromSeconds(60));

// On shared IIS hosting there is no user profile to keep these keys in, so without a key folder every
// app-pool restart would log everyone out. A relative path is taken from the app's own folder.
if (config["DataProtection:KeyPath"] is { Length: > 0 } keyPath)
{
    var keyDir = Path.IsPathRooted(keyPath) ? keyPath : Path.Combine(builder.Environment.ContentRootPath, keyPath);
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keyDir)).SetApplicationName("Fjallsatern");
}

// ---- Authentication ----
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

var auth = builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    });
auth.AddIdentityCookies();

var bankId = config.GetSection("BankId").Get<BankIdOptions>() ?? new();
builder.Services.AddSingleton(bankId);
if (bankId.IsConfigured)
{
    auth.AddOpenIdConnect(BankIdOptions.Scheme, "BankID", o =>
    {
        o.Authority = bankId.Authority;
        o.ClientId = bankId.ClientId;
        o.ClientSecret = bankId.ClientSecret;
        o.ResponseType = OpenIdConnectResponseType.Code;
        o.UsePkce = true;
        o.Scope.Clear();
        o.Scope.Add("openid");
        o.CallbackPath = "/signin-bankid";
        o.SignInScheme = IdentityConstants.ExternalScheme;
        o.MapInboundClaims = false;           // keep "ssn", "name" etc. as Idura sends them
        o.GetClaimsFromUserInfoEndpoint = false;
        o.SaveTokens = false;
        o.Events.OnRedirectToIdentityProvider = ctx =>
        {
            ctx.ProtocolMessage.AcrValues = bankId.AcrValues;
            ctx.ProtocolMessage.UiLocales = "sv";
            return Task.CompletedTask;
        };
    });
}

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    o.SlidingExpiration = true;
});

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        // Version 3 adds passkeys, which need JSON columns the MySQL provider does not support.
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version2;
        options.Password.RequiredLength = 12;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.User.RequireUniqueEmail = false;  // BankID-only member accounts have no e-mail
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
    .AddErrorDescriber<Fjallsatern.Web.Components.Account.SwedishIdentityErrorDescriber>()
    .AddDefaultTokenProviders();

builder.Services.AddAuthorizationBuilder().AddAppPolicies();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, BoardAuthorizationHandler>();
builder.Services.AddScoped<TransferConfirmationSender>();

// ---- E-mail (invitations, password resets): Microsoft 365 via Graph ("GraphMail") or SMTP ("Smtp") ----
builder.Services.AddSingleton(config.GetSection("Smtp").Get<SmtpOptions>() ?? new());
builder.Services.AddSingleton(config.GetSection("GraphMail").Get<GraphMailOptions>() ?? new());
builder.Services.AddHttpClient<GraphMailClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<SmtpEmailSender>();
builder.Services.AddSingleton<IEmailSender<ApplicationUser>>(sp => sp.GetRequiredService<SmtpEmailSender>());

var app = builder.Build();

if (await AdminCommands.TryRunAsync(app, args) is int exitCode) return exitCode;

// New permission roles appear without a manual step. Harmless if the database isn't migrated yet.
try
{
    using var roleScope = app.Services.CreateScope();
    await AdminCommands.EnsureRolesAsync(roleScope.ServiceProvider);
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Could not create the permission roles at startup; run the migrate command.");
}

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// The host's Let's Encrypt renewal drops challenge files in <site folder>/.well-known and fetches them
// over plain HTTP. IIS hands every request to this app, so serve that folder here, before the HTTPS redirect.
var wellKnown = Path.Combine(app.Environment.ContentRootPath, ".well-known");
try { Directory.CreateDirectory(wellKnown); } catch (IOException) { } catch (UnauthorizedAccessException) { }
if (Directory.Exists(wellKnown))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(wellKnown),
        RequestPath = "/.well-known",
        ServeUnknownFileTypes = true,
        DefaultContentType = "text/plain",
    });
}

// One public address (App:PublicHost); other host names of the site redirect there.
app.UseCanonicalHost(config["App:PublicHost"]);

app.UseHttpsRedirection();
// Swedish only: dates yyyy-MM-dd and Swedish texts regardless of the browser's language.
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture(SwedishCulture.Culture),
    SupportedCultures = [SwedishCulture.Culture],
    SupportedUICultures = [SwedishCulture.Culture],
    RequestCultureProviders = [],
});

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "same-origin";
    await next();
});

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapAdditionalIdentityEndpoints();
app.MapIntegrationEndpoints();
app.MapExportEndpoints();
app.MapBrandingEndpoints();

app.Run();
return 0;

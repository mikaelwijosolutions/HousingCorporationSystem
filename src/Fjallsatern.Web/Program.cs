using Fjallsatern.Core.Data;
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
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddMudServices();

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

if (config["DataProtection:KeyPath"] is { Length: > 0 } keyPath)
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keyPath)).SetApplicationName("Fjallsatern");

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
    .AddDefaultTokenProviders();

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Staff, p => p.RequireRole(Roles.Admin, Roles.Board))
    .AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin))
    .AddPolicy(Policies.Member, p => p.RequireClaim(AppClaimTypes.MemberId));

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

var app = builder.Build();

if (await AdminCommands.TryRunAsync(app, args) is int exitCode) return exitCode;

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
app.UseHttpsRedirection();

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

app.Run();
return 0;

using OpenIdentityStack.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using OpenIdentityStack.Infrastructure;
using OpenIdentityStack.Application;
using OpenIdentityStack.Api.Configuration;
using OpenIdentityStack.Api.Authentication;
using Scalar.AspNetCore;
using OpenIdentityStack.Api.Diagnostics;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Admin;
using OpenIdentityStack.Api.Provisioning;
using OpenIdentityStack.Api.Applications;
using OpenIdentityStack.Api.Audit;
using OpenIdentityStack.Api.CurrentUser;
using OpenIdentityStack.Api.Users;
using OpenIdentityStack.Api.Groups;
using OpenIdentityStack.Api.Sessions;
using OpenIdentityStack.Api.Federation;
using OpenIdentityStack.Api.Settings;
using OpenIdentityStack.Infrastructure.Identity;
using Microsoft.Extensions.Hosting.WindowsServices;
using OpenIdentityStack.Infrastructure.Persistence;
 
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

if (WindowsServiceHelpers.IsWindowsService())
{
    builder.Host.UseWindowsService(options => options.ServiceName = "OpenIdentityStack");
    builder.Host.UseContentRoot(AppContext.BaseDirectory);
}

// Add Aspire service defaults (health checks, OpenTelemetry, resilience)
builder.AddServiceDefaults();

// Add PostgreSQL health check for readiness
builder.AddPostgreSqlHealthCheck("openidentitystack");

// Add Application services
builder.Services.AddApplication();
builder.Services.AddScoped<ProvisioningApi>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AdministrativeMfaPolicy>();
builder.Services.AddScoped<OpenIdentityStack.Application.Abstractions.IAdministrativeActorContext, AdministrativeActorContext>();

// Add Infrastructure services (DbContext, OpenIddict, etc.)
builder.Services.AddInfrastructureWithAspire(builder.Configuration, builder.Environment);

if (builder.Configuration.GetValue<bool>("ForwardedHeaders:Enabled"))
{
    builder.Services.AddConfiguredForwardedHeaders(builder.Configuration);
}

// Add API services with camelCase JSON serialization for frontend compatibility
builder.Services.AddControllersWithViews()
    .AddDefaultJsonOptions();
builder.Services.AddDefaultHttpJsonOptions(); // Also configure Minimal API JSON serialization
builder.Services.AddRazorPages();
builder.Services.AddOpenApi(options => options.AddOperationTransformer<AdministrativeApprovalOpenApiTransformer>());
builder.Services.AddConfiguredRateLimiting(builder.Environment);
builder.Services.AddConfiguredProblemDetails();

builder.Services.AddDataProtection()
    .SetApplicationName("OpenIdentityStack")
    .PersistKeysToDbContext<OpenIdentityStackDbContext>();

builder.Services.AddScoped<IOpenIddictRequestService, OpenIddictRequestService>();
builder.Services.AddScoped<ITokenClaimProjectionService, TokenClaimProjectionService>();
builder.Services.AddScoped<ISessionMonitoringCookieService, SessionMonitoringCookieService>();

// Add authentication and authorization
builder.Services.AddAccountPasskeys(builder.Configuration);
builder.Services.AddOidcPlayground(builder.Configuration);
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = "Cookies";
    options.DefaultChallengeScheme = "Cookies";
})
.AddCookie("Cookies", options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.ExpireTimeSpan = TimeSpan.FromHours(1);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = SessionCookieValidation.ValidateAsync;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
})
.AddExternalCookie(builder.Environment); // Add external cookie for OAuth callback flow

builder.Services.AddCredentialValidation();

// Add dynamic external authentication (loads providers from database at startup)
builder.Services.AddDynamicExternalAuthentication();

builder.Services.AddAuthorization(options =>
{
    options.AddPermissionPolicies();
});
builder.Services.AddScoped<AdministrativeRequestAuthorization>();
builder.Services.AddScoped<AccessReviewsApi>();
builder.Services.AddScoped<HealthFindings>();
builder.Services.AddScoped<HealthCollector>();
builder.Services.AddHostedService<HealthWorker>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
builder.Services.AddScoped<IAuthorizationHandler, AdministrativeAccessAuthorizationHandler>();
builder.Services.AddScoped<IAuthorizationHandler, AdministrativeGrantRevisionHandler>();

// T043: Configure CORS for Management Web
// In development/testing, allow dynamic origins (Aspire assigns random ports)
// In production, configure specific allowed origins
builder.Services.AddCors(options =>
{
    options.AddPolicy("ManagementWeb", policy =>
    {
        if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
        {
            // Allow any origin in development for flexibility with dynamic ports
            policy.SetIsOriginAllowed(_ => true)
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials();
        }
        else
        {
            // In production, configure specific origins from environment variable
            string? allowedOrigins = builder.Configuration["AllowedCorsOrigins"];
            if (!string.IsNullOrEmpty(allowedOrigins))
            {
                policy.WithOrigins(allowedOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries))
                      .AllowAnyMethod()
                      .AllowAnyHeader()
                      .AllowCredentials();
            }
        }
    });
});

WebApplication app = builder.Build();
// Reject malformed deployment trust settings before accepting authentication traffic.
_ = app.Services.GetRequiredService<AdministrativeMfaPolicy>();

// Database migrations and seeding are performed by external tools.

if (app.Configuration.GetValue<bool>("ForwardedHeaders:Enabled"))
{
    app.UseForwardedHeaders();
}

// ProblemDetails middleware for consistent error responses
app.UseExceptionHandler();
app.UseStatusCodePages(static context =>
    context.HttpContext.Response.StatusCode == StatusCodes.Status403Forbidden
        ? Results.Problem(statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context.HttpContext)
        : Task.CompletedTask);

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// Serve static files
app.UseStaticFiles();

// Routing
app.UseRouting();

// Enable CORS for Management Web
app.UseCors("ManagementWeb");

// Add security headers
// Keep the default CSP until Razor/OpenIddict pages that require inline scripts
// are refactored to use CSP nonces or hashes.
app.UseSecurityHeaders();

app.UseRateLimiter();

app.UseMiddleware<AuthorizationErrorRedirectMiddleware>();

// Development request diagnostics record header presence without credential values.
if (app.Environment.IsDevelopment())
{
    app.UseMiddleware<DevelopmentRequestDiagnosticsMiddleware>();
}

// Authentication and Authorization middleware
app.UseAuthentication();
app.Use(AssistedRecovery.AuditDenialsAsync);
app.Use(OnboardingEndpoints.AuditDeniedAsync);
app.Use(ProvisioningApi.AuditManagementDenialAsync);
app.Use(EffectiveAccessApi.AuditExportDenialAsync);
app.Use(AccessReviewsApi.AuditDenialsAsync);
app.Use(HealthAlertsApi.AuditAsync);
app.Use(ConfigurationApi.AuditDenialsAsync);
app.UseAuthorization();
app.UseMiddleware<AdministrativeApprovalOutcomeMiddleware>();

// Map MVC Controllers for authentication endpoints (/connect/*, /Account/*)
// These handle OpenIddict OAuth2/OIDC flows and login UI
app.MapControllers();

// Map Minimal API endpoints
app.MapCurrentUserApi();
app.MapApplicationsApi();
app.MapAdministrativeAccessApi();
app.MapUsersApi();
app.MapPublicProfilesApi();
app.MapRolesApi();
app.MapIdentityHealthApi();
HealthAlertsApi.Map(app);
ProvisioningApi.Map(app);
ProvisioningApi.MapManagement(app);
app.MapAccessRequestsApi();
AccessReviewsApi.Map(app);
ConfigurationApi.Map(app);
app.MapGroupsApi();
app.MapSessionsApi();
app.MapPermissionsApi();
app.MapApplicationPermissionsApi();
app.MapProvidersApi();
app.MapAuthenticationSettingsApi();
app.MapEmailSettingsApi();
app.MapAuditEntriesApi();

// Map Razor Pages for login UI
app.MapRazorPages();

// Map Aspire default endpoints (health, alive)
app.MapDefaultEndpoints();

app.MapGet("/", () => "OpenIdentityStack API is running")
    .WithName("Root");

await app.RunAsync();

public partial class Program;

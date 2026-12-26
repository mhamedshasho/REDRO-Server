using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http.Features;
using Redro.Server.ControlPlane.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(options =>
{
    options.ServiceName = "REDRO Server Control Plane";
});

var defaultDataDirectory = OperatingSystem.IsWindows()
    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "REDRO", "Server", "Data")
    : Path.Combine(builder.Environment.ContentRootPath, "data");
var databasePath = builder.Configuration["REDRO_CONTROL_PLANE_DB"]
    ?? Path.Combine(defaultDataDirectory, "redro-control-plane.db");
var databaseDirectory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
if (!string.IsNullOrWhiteSpace(databaseDirectory))
{
    Directory.CreateDirectory(databaseDirectory);
}
var enrollmentToken = builder.Configuration["REDRO_ENROLLMENT_TOKEN"];

builder.Services.AddSingleton(new NodeRepository(databasePath));
builder.Services.AddSingleton(new AdminAccountRepository(databasePath));
builder.Services.AddSingleton<IngressSiteConfigurationStore>();
builder.Services.AddSingleton<CloudflareTunnelCredentialStore>();
builder.Services.AddSingleton<EnrollmentChallengeStore>();
builder.Services.AddSingleton<IPasswordHasher<AdminAccount>, PasswordHasher<AdminAccount>>();
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "__Host-REDRO.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = async context =>
        {
            var userId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var role = context.Principal?.FindFirstValue(ClaimTypes.Role);
            if (string.IsNullOrWhiteSpace(userId))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var accountRepository = context.HttpContext.RequestServices
                .GetRequiredService<AdminAccountRepository>();
            var account = await accountRepository.FindByIdAsync(
                userId,
                context.HttpContext.RequestAborted);

            // Account disablement or role changes take effect on the next request.
            if (account is null || !account.IsEnabled || !string.Equals(account.Role, role, StringComparison.Ordinal))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "__Host-REDRO.CSRF";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
});
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("enrollment", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));

    options.AddPolicy("heartbeat", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 120,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));

    options.AddPolicy("admin", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));

    options.AddPolicy("login", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(15),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

var app = builder.Build();

// Bound request bodies before JSON deserialization. The limit accommodates
// normal telemetry snapshots while preventing unbounded API request bodies.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1"))
    {
        const long maxApiRequestBytes = 256 * 1024;
        var bodySizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySizeFeature is { IsReadOnly: false })
        {
            bodySizeFeature.MaxRequestBodySize = maxApiRequestBytes;
        }

        if (context.Request.ContentLength > maxApiRequestBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
    }

    await next();
});

// Enforce HTTPS for every versioned API route, including authenticated
// management endpoints that do not each declare their own transport check.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1") && !context.Request.IsHttps)
    {
        context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
        return;
    }

    await next();
});

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    if (context.Request.Path.StartsWithSegments("/api/v1"))
    {
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Pragma"] = "no-cache";
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

var repository = app.Services.GetRequiredService<NodeRepository>();
var adminAccounts = app.Services.GetRequiredService<AdminAccountRepository>();
await repository.InitializeAsync();
await adminAccounts.InitializeAsync();

var bootstrapUsername = builder.Configuration["REDRO_BOOTSTRAP_ADMIN_USERNAME"]?.Trim();
var bootstrapPassword = builder.Configuration["REDRO_BOOTSTRAP_ADMIN_PASSWORD"];
if (!string.IsNullOrWhiteSpace(bootstrapUsername) &&
    Regex.IsMatch(bootstrapUsername, @"^[A-Za-z0-9._-]{3,32}$") &&
    !string.IsNullOrEmpty(bootstrapPassword) &&
    bootstrapPassword.Length >= 14 &&
    bootstrapPassword.Length <= 256)
{
    var bootstrapAccount = new AdminAccount(
        string.Empty,
        bootstrapUsername,
        bootstrapUsername.ToUpperInvariant(),
        string.Empty,
        "Owner",
        true,
        DateTimeOffset.UtcNow);
    var hasher = app.Services.GetRequiredService<IPasswordHasher<AdminAccount>>();
    var passwordHash = hasher.HashPassword(bootstrapAccount, bootstrapPassword);
    var created = await adminAccounts.CreateInitialOwnerAsync(
        bootstrapUsername,
        passwordHash,
        DateTimeOffset.UtcNow);
    if (created)
    {
        await adminAccounts.WriteAuditAsync(
            null,
            "bootstrap_owner_created",
            bootstrapUsername,
            null,
            DateTimeOffset.UtcNow);
        app.Logger.LogInformation("Initial REDRO owner account was created from bootstrap configuration");
    }
}
else
{
    app.Logger.LogWarning(
        "No valid bootstrap owner credentials were provided. Configure REDRO_BOOTSTRAP_ADMIN_USERNAME and REDRO_BOOTSTRAP_ADMIN_PASSWORD (14-256 characters) for first-time setup.");
}

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "REDRO Server Control Plane",
    status = "healthy",
    utc = DateTimeOffset.UtcNow
}));

app.MapGet("/api/v1/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
{
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new { requestToken = tokens.RequestToken });
});

app.MapPost("/api/v1/auth/login", async (
    AdminLoginRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    AdminAccountRepository accountRepository,
    IPasswordHasher<AdminAccount> passwordHasher,
    CancellationToken cancellationToken) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(context);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest(new { error = "csrf_validation_failed" });
    }

    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (string.IsNullOrWhiteSpace(request.Username) ||
        string.IsNullOrEmpty(request.Password) ||
        request.Username.Length > 32 ||
        request.Password.Length > 256)
    {
        return Results.Unauthorized();
    }

    var account = await accountRepository.FindByUsernameAsync(request.Username, cancellationToken);
    var verification = account is { IsEnabled: true }
        ? passwordHasher.VerifyHashedPassword(account, account.PasswordHash, request.Password)
        : PasswordVerificationResult.Failed;

    if (account is null || !account.IsEnabled ||
        verification == PasswordVerificationResult.Failed)
    {
        await accountRepository.WriteAuditAsync(
            null,
            "login_failed",
            request.Username,
            context.Connection.RemoteIpAddress?.ToString(),
            DateTimeOffset.UtcNow,
            cancellationToken);
        return Results.Unauthorized();
    }

    if (verification == PasswordVerificationResult.SuccessRehashNeeded)
    {
        var upgradedHash = passwordHasher.HashPassword(account, request.Password);
        await accountRepository.UpdatePasswordHashAsync(
            account.UserId,
            upgradedHash,
            cancellationToken);
    }

    var claims = new[]
    {
        new Claim(ClaimTypes.NameIdentifier, account.UserId),
        new Claim(ClaimTypes.Name, account.Username),
        new Claim(ClaimTypes.Role, account.Role)
    };
    var principal = new ClaimsPrincipal(
        new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    await context.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        principal,
        new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8),
            AllowRefresh = false
        });

    await accountRepository.WriteAuditAsync(
        account.UserId,
        "login_succeeded",
        account.Username,
        context.Connection.RemoteIpAddress?.ToString(),
        DateTimeOffset.UtcNow,
        cancellationToken);

    return Results.Ok(new
    {
        user = new { account.UserId, account.Username, account.Role },
        expiresAtUtc = DateTimeOffset.UtcNow.AddHours(8)
    });
}).RequireRateLimiting("login");

app.MapPost("/api/v1/auth/logout", async (
    HttpContext context,
    IAntiforgery antiforgery,
    AdminAccountRepository accountRepository,
    CancellationToken cancellationToken) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(context);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest(new { error = "csrf_validation_failed" });
    }

    var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    await accountRepository.WriteAuditAsync(
        userId,
        "logout",
        context.User.Identity?.Name,
        context.Connection.RemoteIpAddress?.ToString(),
        DateTimeOffset.UtcNow,
        cancellationToken);
    return Results.NoContent();
}).RequireAuthorization();

app.MapGet("/api/v1/auth/me", (HttpContext context) => Results.Ok(new
{
    userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier),
    username = context.User.Identity?.Name,
    role = context.User.FindFirstValue(ClaimTypes.Role)
})).RequireAuthorization();

app.MapGet("/api/v1/nodes", async (
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    var now = DateTimeOffset.UtcNow;
    var nodes = await nodeRepository.ListDashboardAsync(cancellationToken);
    var response = nodes.Select(node => new
    {
        node.NodeId,
        node.EnrolledAtUtc,
        node.LastSeenUtc,
        status = node.LastSeenUtc is null
            ? "never_connected"
            : now - node.LastSeenUtc <= TimeSpan.FromSeconds(90)
                ? "online"
                : "offline",
        telemetry = node.Telemetry
    });

    return Results.Ok(new
    {
        generatedAtUtc = now,
        total = nodes.Count,
        nodes = response
    });
}).RequireAuthorization().RequireRateLimiting("admin");

app.MapGet("/api/v1/nodes/{nodeId}", async (
    string nodeId,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!Guid.TryParseExact(nodeId, "N", out _))
    {
        return Results.BadRequest(new { error = "invalid_node_id" });
    }

    var nodes = await nodeRepository.ListAsync(cancellationToken);
    var node = nodes.FirstOrDefault(item => item.NodeId == nodeId);
    if (node is null)
    {
        return Results.NotFound();
    }

    var telemetry = await nodeRepository.GetTelemetryAsync(nodeId, cancellationToken);
    var now = DateTimeOffset.UtcNow;
    var status = node.LastSeenUtc is null
        ? "never_connected"
        : now - node.LastSeenUtc <= TimeSpan.FromSeconds(90)
            ? "online"
            : "offline";

    return Results.Ok(new
    {
        node.NodeId,
        node.EnrolledAtUtc,
        node.LastSeenUtc,
        status,
        telemetry
    });
}).RequireAuthorization().RequireRateLimiting("admin");

app.MapGet("/api/v1/admin/users", async (
    AdminAccountRepository accountRepository,
    CancellationToken cancellationToken) =>
{
    var accounts = await accountRepository.ListAsync(cancellationToken);
    return Results.Ok(accounts.Select(account => new
    {
        account.UserId,
        account.Username,
        account.Role,
        account.IsEnabled,
        account.CreatedAtUtc
    }));
}).RequireAuthorization(policy => policy.RequireRole("Owner"));

app.MapPost("/api/v1/admin/users", async (
    AdminCreateUserRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    AdminAccountRepository accountRepository,
    IPasswordHasher<AdminAccount> passwordHasher,
    CancellationToken cancellationToken) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(context);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest(new { error = "csrf_validation_failed" });
    }

    if (string.IsNullOrWhiteSpace(request.Username) ||
        !Regex.IsMatch(request.Username, @"^[A-Za-z0-9._-]{3,32}$") ||
        string.IsNullOrEmpty(request.Password) ||
        request.Password.Length is < 14 or > 256 ||
        request.Role is not ("Admin" or "Operator" or "Viewer"))
    {
        return Results.BadRequest(new { error = "invalid_account_details" });
    }

    var account = new AdminAccount(
        Guid.NewGuid().ToString("N"),
        request.Username.Trim(),
        request.Username.Trim().ToUpperInvariant(),
        string.Empty,
        request.Role,
        true,
        DateTimeOffset.UtcNow);
    var hash = passwordHasher.HashPassword(account, request.Password);
    var created = await accountRepository.CreateAsync(
        account.UserId,
        account.Username,
        hash,
        account.Role,
        DateTimeOffset.UtcNow,
        cancellationToken);

    if (!created)
    {
        return Results.Conflict(new { error = "username_already_exists" });
    }

    await accountRepository.WriteAuditAsync(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier),
        "admin_user_created",
        account.Username,
        context.Connection.RemoteIpAddress?.ToString(),
        DateTimeOffset.UtcNow,
        cancellationToken);

    return Results.Created($"/api/v1/admin/users/{account.UserId}", new
    {
        account.UserId,
        account.Username,
        account.Role,
        account.IsEnabled
    });
}).RequireAuthorization(policy => policy.RequireRole("Owner"));

app.MapPost("/api/v1/admin/users/{userId}/disable", async (
    string userId,
    HttpContext context,
    IAntiforgery antiforgery,
    AdminAccountRepository accountRepository,
    CancellationToken cancellationToken) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(context);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest(new { error = "csrf_validation_failed" });
    }

    var disabled = await accountRepository.SetEnabledAsync(userId, false, cancellationToken);
    if (!disabled)
    {
        return Results.NotFound();
    }

    await accountRepository.WriteAuditAsync(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier),
        "admin_user_disabled",
        userId,
        context.Connection.RemoteIpAddress?.ToString(),
        DateTimeOffset.UtcNow,
        cancellationToken);

    return Results.NoContent();
}).RequireAuthorization(policy => policy.RequireRole("Owner"));

app.MapGet("/api/v1/admin/ingress/sites", async (
    IngressSiteConfigurationStore store,
    CancellationToken cancellationToken) =>
{
    var sites = await store.ReadAsync(cancellationToken);
    return sites is null
        ? Results.Problem("Ingress configuration is not configured. Set REDRO_INGRESS_CONFIG_PATH for both services.", statusCode: StatusCodes.Status503ServiceUnavailable)
        : Results.Ok(sites);
}).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin")).RequireRateLimiting("admin");

app.MapPut("/api/v1/admin/ingress/sites", async (
    IngressSiteUpdateRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    IngressSiteConfigurationStore store,
    AdminAccountRepository accountRepository,
    CancellationToken cancellationToken) =>
{
    try { await antiforgery.ValidateRequestAsync(context); }
    catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "csrf_validation_failed" }); }

    var sites = request.Sites;
    if (sites is null || sites.Count > 100)
        return Results.BadRequest(new { error = "invalid_site_collection" });

    if (sites.Any(site => site is null))
        return Results.BadRequest(new { error = "invalid_site_configuration" });

    var enabled = sites.Where(site => site.Enabled).ToArray();
    if (enabled.GroupBy(site => site.Slug, StringComparer.Ordinal).Any(group => group.Count() > 1))
        return Results.BadRequest(new { error = "duplicate_enabled_slug" });

    foreach (var site in sites)
    {
        if (site is null || !Regex.IsMatch(site.Slug ?? string.Empty, "^[a-z0-9][a-z0-9-]{0,46}[a-z0-9]$", RegexOptions.CultureInvariant) ||
            site.AccessMode is not ("PublicReadOnly" or "ProtectedApi") ||
            !Uri.TryCreate(site.UpstreamBaseUrl, UriKind.Absolute, out var upstream) ||
            upstream.Scheme != Uri.UriSchemeHttp ||
            !IPAddress.TryParse(upstream.Host.Trim('[', ']'), out var address) ||
            !IPAddress.IsLoopback(address) || upstream.Port is < 1024 or > 65535 ||
            upstream.UserInfo.Length != 0 || upstream.Query.Length != 0 || upstream.Fragment.Length != 0 || upstream.AbsolutePath != "/")
            return Results.BadRequest(new { error = "invalid_site_configuration" });

        if (site.Enabled && site.AccessMode == "ProtectedApi")
        {
            if (string.IsNullOrWhiteSpace(site.AccessTokenEnvironmentVariable) ||
                !Regex.IsMatch(site.AccessTokenEnvironmentVariable, "^[A-Za-z_][A-Za-z0-9_]{0,127}$") ||
                Encoding.UTF8.GetByteCount(Environment.GetEnvironmentVariable(site.AccessTokenEnvironmentVariable) ?? string.Empty) < 32)
                return Results.BadRequest(new { error = "protected_site_token_not_configured" });
        }
    }

    if (!await store.WriteAsync(sites, cancellationToken))
        return Results.Problem("Ingress configuration path is unavailable. Set REDRO_INGRESS_CONFIG_PATH.", statusCode: StatusCodes.Status503ServiceUnavailable);

    await accountRepository.WriteAuditAsync(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier),
        "ingress_sites_updated",
        $"count:{sites.Count};enabled:{enabled.Length}",
        context.Connection.RemoteIpAddress?.ToString(),
        DateTimeOffset.UtcNow,
        cancellationToken);

    return Results.Ok(new { saved = true, siteCount = sites.Count, enabledCount = enabled.Length });
}).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin")).RequireRateLimiting("admin");

app.MapGet("/api/v1/admin/cloudflare-tunnel", (CloudflareTunnelCredentialStore store) =>
    Results.Ok(new { configured = store.IsConfigured, connectorStatus = store.IsConfigured ? "not_connected" : "not_configured", connectorImplemented = false }))
    .RequireAuthorization(policy => policy.RequireRole("Owner"))
    .RequireRateLimiting("admin");

app.MapPut("/api/v1/admin/cloudflare-tunnel", async (
    CloudflareTunnelTokenRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    CloudflareTunnelCredentialStore store,
    AdminAccountRepository accountRepository,
    CancellationToken cancellationToken) =>
{
    try { await antiforgery.ValidateRequestAsync(context); }
    catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "csrf_validation_failed" }); }

    var token = request.Token;
    if (string.IsNullOrWhiteSpace(token) || token.Length is < 64 or > 4096 ||
        token.Any(character => character < 0x21 || character > 0x7e))
        return Results.BadRequest(new { error = "invalid_tunnel_token" });

    try
    {
        await store.SaveAsync(token, cancellationToken);
    }
    catch (PlatformNotSupportedException)
    {
        return Results.Problem("Cloudflare Tunnel credential storage is supported on Windows hosts only.", statusCode: StatusCodes.Status501NotImplemented);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
    {
        return Results.Problem("The Tunnel token could not be stored securely. Check REDRO service account permissions.", statusCode: StatusCodes.Status500InternalServerError);
    }

    await accountRepository.WriteAuditAsync(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier),
        "cloudflare_tunnel_token_saved",
        "customer_owned_tunnel",
        context.Connection.RemoteIpAddress?.ToString(),
        DateTimeOffset.UtcNow,
        cancellationToken);

    return Results.Ok(new { saved = true, connectorStatus = "not_connected", connectorImplemented = false });
}).RequireAuthorization(policy => policy.RequireRole("Owner")).RequireRateLimiting("admin");

app.MapDelete("/api/v1/admin/cloudflare-tunnel", async (
    HttpContext context,
    IAntiforgery antiforgery,
    CloudflareTunnelCredentialStore store,
    AdminAccountRepository accountRepository,
    CancellationToken cancellationToken) =>
{
    try { await antiforgery.ValidateRequestAsync(context); }
    catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "csrf_validation_failed" }); }

    try { await store.DeleteAsync(cancellationToken); }
    catch (PlatformNotSupportedException)
    {
        return Results.Problem("Cloudflare Tunnel credential storage is supported on Windows hosts only.", statusCode: StatusCodes.Status501NotImplemented);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        return Results.Problem("The saved Tunnel token could not be removed. Check REDRO service account permissions.", statusCode: StatusCodes.Status500InternalServerError);
    }

    await accountRepository.WriteAuditAsync(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier),
        "cloudflare_tunnel_disconnected",
        "customer_owned_tunnel",
        context.Connection.RemoteIpAddress?.ToString(),
        DateTimeOffset.UtcNow,
        cancellationToken);

    return Results.NoContent();
}).RequireAuthorization(policy => policy.RequireRole("Owner")).RequireRateLimiting("admin");

app.MapGet("/api/v1/admin/audit", async (
    int? limit,
    AdminAccountRepository accountRepository,
    CancellationToken cancellationToken) =>
{
    var entries = await accountRepository.GetRecentAuditAsync(limit ?? 100, cancellationToken);
    return Results.Ok(entries);
}).RequireAuthorization(policy => policy.RequireRole("Owner", "Admin"));

app.MapPost("/api/v1/enrollment/challenge", async (
    EnrollmentChallengeRequest request,
    HttpContext context,
    EnrollmentChallengeStore challengeStore,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (!HasValidBootstrapToken(context, enrollmentToken))
    {
        return Results.Unauthorized();
    }

    if (!Guid.TryParseExact(request.NodeId, "N", out _) ||
        string.IsNullOrWhiteSpace(request.PublicKeyPem) ||
        request.PublicKeyPem.Length > 4096)
    {
        return Results.BadRequest(new { error = "invalid_node_identity" });
    }

    if (!IsValidP256PublicKey(request.PublicKeyPem))
    {
        return Results.BadRequest(new { error = "invalid_public_key" });
    }

    try
    {
        var challenge = challengeStore.Create(request.NodeId, request.PublicKeyPem, DateTimeOffset.UtcNow);
        return Results.Ok(new EnrollmentChallengeResponse(
            challenge.ChallengeId,
            challenge.ChallengeBase64,
            challenge.ExpiresAtUtc));
    }
    catch (InvalidOperationException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireRateLimiting("enrollment");

app.MapPost("/api/v1/enrollment/complete", async (
    EnrollmentCompleteRequest request,
    HttpContext context,
    EnrollmentChallengeStore challengeStore,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (string.IsNullOrWhiteSpace(request.ChallengeId) ||
        request.ChallengeId.Length > 64 ||
        string.IsNullOrWhiteSpace(request.SignatureBase64) ||
        request.SignatureBase64.Length > 1024)
    {
        return Results.BadRequest(new { error = "invalid_enrollment_proof" });
    }

    if (!challengeStore.TryConsume(request.ChallengeId, DateTimeOffset.UtcNow, out var pending))
    {
        return Results.Unauthorized();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.SignatureBase64);
    }
    catch (FormatException)
    {
        CryptographicOperations.ZeroMemory(pending.Challenge);
        return Results.BadRequest(new { error = "invalid_signature_encoding" });
    }

    try
    {
        using var publicKey = ECDsa.Create();
        publicKey.ImportFromPem(pending.PublicKeyPem);

        if (!publicKey.VerifyData(pending.Challenge, signature, HashAlgorithmName.SHA256))
        {
            return Results.Unauthorized();
        }

        var enrolled = await nodeRepository.EnsureEnrolledAsync(
            pending.NodeId,
            pending.PublicKeyPem,
            DateTimeOffset.UtcNow,
            cancellationToken);
        if (!enrolled)
        {
            return Results.Conflict(new { error = "node_identity_mismatch" });
        }

        return Results.Created($"/api/v1/nodes/{pending.NodeId}", new
        {
            nodeId = pending.NodeId,
            status = "enrolled"
        });
    }
    catch (CryptographicException)
    {
        return Results.BadRequest(new { error = "invalid_public_key" });
    }
    finally
    {
        CryptographicOperations.ZeroMemory(signature);
        CryptographicOperations.ZeroMemory(pending.Challenge);
    }
}).RequireRateLimiting("enrollment");

app.MapPost("/api/v1/nodes/{nodeId}/heartbeat", async (
    string nodeId,
    HeartbeatRequest request,
    HttpContext context,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (!Guid.TryParseExact(nodeId, "N", out _) ||
        request.TimestampUnixSeconds <= 0 ||
        string.IsNullOrWhiteSpace(request.Nonce) ||
        request.Nonce.Length is < 32 or > 96 ||
        string.IsNullOrWhiteSpace(request.SignatureBase64) ||
        request.SignatureBase64.Length > 1024 ||
        request.Telemetry is null ||
        !IsValidTelemetry(request.Telemetry, DateTimeOffset.UtcNow))
    {
        return Results.BadRequest(new { error = "invalid_heartbeat" });
    }

    var now = DateTimeOffset.UtcNow;
    DateTimeOffset sentAt;
    try
    {
        sentAt = DateTimeOffset.FromUnixTimeSeconds(request.TimestampUnixSeconds);
    }
    catch (ArgumentOutOfRangeException)
    {
        return Results.BadRequest(new { error = "invalid_timestamp" });
    }

    if (Math.Abs((now - sentAt).TotalMinutes) > 2)
    {
        return Results.Unauthorized();
    }

    var publicKeyPem = await nodeRepository.GetPublicKeyAsync(nodeId, cancellationToken);
    if (publicKeyPem is null)
    {
        return Results.Unauthorized();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.SignatureBase64);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { error = "invalid_signature_encoding" });
    }

    try
    {
        var telemetryJson = JsonSerializer.SerializeToUtf8Bytes(
            request.Telemetry,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var telemetryHash = Convert.ToHexString(SHA256.HashData(telemetryJson));
        CryptographicOperations.ZeroMemory(telemetryJson);
        var signedPayload = Encoding.UTF8.GetBytes(
            $"{nodeId}|{request.TimestampUnixSeconds}|{request.Nonce}|{telemetryHash}");
        using var publicKey = ECDsa.Create();
        publicKey.ImportFromPem(publicKeyPem);
        if (!publicKey.VerifyData(signedPayload, signature, HashAlgorithmName.SHA256))
        {
            return Results.Unauthorized();
        }

        var nonceAccepted = await nodeRepository.TryConsumeHeartbeatNonceAsync(
            nodeId,
            request.Nonce,
            now.AddMinutes(3),
            now,
            cancellationToken);
        if (!nonceAccepted)
        {
            return Results.Unauthorized();
        }

        await nodeRepository.UpdateHeartbeatAsync(nodeId, now, cancellationToken);
        await nodeRepository.SaveTelemetryAsync(nodeId, request.Telemetry, now, cancellationToken);
        return Results.Ok(new { nodeId, status = "online", receivedAtUtc = now });
    }
    catch (CryptographicException)
    {
        return Results.Unauthorized();
    }
    finally
    {
        CryptographicOperations.ZeroMemory(signature);
    }
}).RequireRateLimiting("heartbeat");

app.Run();

static bool IsValidTelemetry(NodeTelemetrySnapshot telemetry, DateTimeOffset now)
{
    if (telemetry.CapturedAtUtc > now.AddMinutes(2) ||
        telemetry.CapturedAtUtc < now.AddMinutes(-10) ||
        string.IsNullOrWhiteSpace(telemetry.MachineName) ||
        telemetry.MachineName.Length > 128 ||
        string.IsNullOrWhiteSpace(telemetry.OperatingSystem) ||
        telemetry.OperatingSystem.Length > 128 ||
        string.IsNullOrWhiteSpace(telemetry.OperatingSystemVersion) ||
        telemetry.OperatingSystemVersion.Length > 128 ||
        string.IsNullOrWhiteSpace(telemetry.AgentVersion) ||
        telemetry.AgentVersion.Length > 64 ||
        telemetry.UptimeSeconds < 0 ||
        telemetry.Disks is null || telemetry.Disks.Count > 64 ||
        telemetry.Networks is null || telemetry.Networks.Count > 64)
    {
        return false;
    }

    if (telemetry.CpuUsagePercent is < 0 or > 100 ||
        telemetry.MemoryUsagePercent is < 0 or > 100 ||
        telemetry.TotalMemoryBytes is < 0 ||
        telemetry.AvailableMemoryBytes is < 0 ||
        (telemetry.TotalMemoryBytes.HasValue &&
         telemetry.AvailableMemoryBytes > telemetry.TotalMemoryBytes))
    {
        return false;
    }

    if (telemetry.Disks.Any(disk =>
            disk is null ||
            string.IsNullOrWhiteSpace(disk.Name) || disk.Name.Length > 128 ||
            string.IsNullOrWhiteSpace(disk.Format) || disk.Format.Length > 32 ||
            disk.TotalBytes < 0 || disk.AvailableBytes < 0 ||
            disk.AvailableBytes > disk.TotalBytes))
    {
        return false;
    }

    return !telemetry.Networks.Any(network =>
        network is null ||
        string.IsNullOrWhiteSpace(network.Name) || network.Name.Length > 128 ||
        string.IsNullOrWhiteSpace(network.NetworkInterfaceType) ||
        network.NetworkInterfaceType.Length > 64 ||
        network.SpeedBitsPerSecond < -1 ||
        network.BytesReceived < 0 || network.BytesSent < 0);
}

static bool HasValidBootstrapToken(HttpContext context, string? configuredToken)
{
    if (string.IsNullOrWhiteSpace(configuredToken) || configuredToken.Length < 32)
    {
        return false;
    }

    var suppliedToken = context.Request.Headers["X-REDRO-Enrollment-Token"].ToString();
    if (string.IsNullOrEmpty(suppliedToken) || suppliedToken.Length > 512)
    {
        return false;
    }

    var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredToken));
    var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken));
    return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
}

 
static bool IsValidP256PublicKey(string pem)
{
    // ImportFromPem also accepts private-key PEMs. Only accept the public
    // SubjectPublicKeyInfo format so a caller cannot accidentally persist a
    // private key in the node registry.
    var normalized = pem.Trim();
    if (!normalized.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
        !normalized.EndsWith("-----END PUBLIC KEY-----", StringComparison.Ordinal) ||
        normalized.Contains("PRIVATE KEY", StringComparison.Ordinal))
    {
        return false;
    }

    try
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(normalized);
        return key.KeySize == 256;
    }
    catch (CryptographicException)
    {
        return false;
    }
}

public sealed record CloudflareTunnelTokenRequest(string Token);
public sealed record AdminLoginRequest(string Username, string Password);
public sealed record AdminCreateUserRequest(string Username, string Password, string Role);
public sealed record EnrollmentChallengeRequest(string NodeId, string PublicKeyPem);
public sealed record EnrollmentChallengeResponse(string ChallengeId, string ChallengeBase64, DateTimeOffset ExpiresAtUtc);
public sealed record EnrollmentCompleteRequest(string ChallengeId, string SignatureBase64);
public sealed record HeartbeatRequest(
    long TimestampUnixSeconds,
    string Nonce,
    NodeTelemetrySnapshot Telemetry,
    string SignatureBase64);
public sealed record NodeOverviewResponse(
    string NodeId,
    DateTimeOffset EnrolledAtUtc,
    DateTimeOffset? LastSeenUtc,
    string Status);

public partial class Program { }

using System.Security.Claims;
using System.Threading.RateLimiting;
using Google.GenAI;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Events.Handlers;
using LibraryManagementSystem.Web.Hubs;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

var builder = WebApplication.CreateBuilder(args);

// Configure structured console and debug logging.
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "HH:mm:ss ";
});
builder.Logging.AddDebug();

// Bind settings from configuration (MongoDbSettings:ConnectionString & Seed:Password come from User Secrets).
builder.Services.Configure<MongoDbSettings>(
    builder.Configuration.GetSection(MongoDbSettings.SectionName));
builder.Services.Configure<SeedSettings>(
    builder.Configuration.GetSection(SeedSettings.SectionName));
builder.Services.Configure<FineSettings>(
    builder.Configuration.GetSection(FineSettings.SectionName));
builder.Services.Configure<ReservationSettings>(
    builder.Configuration.GetSection(ReservationSettings.SectionName));
builder.Services.Configure<AiAssistantSettings>(
    builder.Configuration.GetSection(AiAssistantSettings.SectionName));
builder.Services.Configure<PaymentSettings>(
    builder.Configuration.GetSection(PaymentSettings.SectionName));

builder.Services.AddSingleton(TimeProvider.System);

// Register a single MongoClient instance for the lifetime of the application.
builder.Services.AddSingleton<IMongoClient>(sp =>
{
    var settings = sp.GetRequiredService<IOptions<MongoDbSettings>>().Value;
    if (string.IsNullOrWhiteSpace(settings.ConnectionString))
    {
        throw new InvalidOperationException(
            "MongoDB connection string is missing. Set 'MongoDbSettings:ConnectionString' using .NET User Secrets.");
    }

    return new MongoClient(settings.ConnectionString);
});

builder.Services.AddSingleton<MongoDbContext>();
builder.Services.AddSingleton<MongoDbIndexInitializer>();

// Register ASP.NET Core PasswordHasher, async MongoDB repositories, and application services.
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IBookRepository, BookRepository>();
builder.Services.AddScoped<ICategoryRepository, CategoryRepository>();
builder.Services.AddScoped<IBorrowRequestRepository, BorrowRequestRepository>();
builder.Services.AddScoped<IReservationRepository, ReservationRepository>();
builder.Services.AddScoped<IFineRepository, FineRepository>();
builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<IActivityLogRepository, ActivityLogRepository>();
builder.Services.AddScoped<IDigitalResourceRepository, DigitalResourceRepository>();
builder.Services.AddScoped<IPurchaseRepository, PurchaseRepository>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserManagementService, UserManagementService>();
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<IBookService, BookService>();
builder.Services.AddScoped<IDigitalFileStorage, MongoGridFsFileStorage>();
builder.Services.AddScoped<IDigitalResourceService, DigitalResourceService>();
RegisterPaymentProvider(builder.Services, builder.Configuration);
builder.Services.AddScoped<IPurchaseService, PurchaseService>();
builder.Services.AddScoped<IBorrowService, BorrowService>();
builder.Services.AddScoped<IReservationService, ReservationService>();
builder.Services.AddScoped<IReturnAndFineService, ReturnAndFineService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<ISidebarBadgeService, SidebarBadgeService>();
builder.Services.AddScoped<IDashboardAndReportService, DashboardAndReportService>();
builder.Services.AddSingleton<IAiRateLimiter, SlidingWindowAiRateLimiter>();
builder.Services.AddScoped<ILibraryAssistantService, LibraryAssistantService>();
RegisterAiChatClient(builder.Services, builder.Configuration);
builder.Services.AddSingleton<INotificationRealtimePublisher, SignalRNotificationPublisher>();
builder.Services.AddSingleton<ICoverImageService, CoverImageService>();
builder.Services.AddHostedService<OverdueLoanBackgroundService>();
builder.Services.AddHostedService<ReservationExpiryBackgroundService>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<DomainEventTelemetry>();
builder.Services.AddScoped<IEventPublisher, InProcessEventPublisher>();

// Register in-process domain event handlers (multiple handlers can subscribe to each event).
builder.Services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredWelcomeNotificationHandler>();
builder.Services.AddScoped<IEventHandler<BookAdded>, BookAddedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<BookAdded>, BookAddedStaffNotificationHandler>();
builder.Services.AddScoped<IEventHandler<BookRequested>, BookRequestedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<BookRequested>, BookRequestedLibrarianNotificationHandler>();
builder.Services.AddScoped<IEventHandler<RequestApproved>, RequestApprovedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<RequestApproved>, RequestApprovedNotificationHandler>();
builder.Services.AddScoped<IEventHandler<RequestRejected>, RequestRejectedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<RequestRejected>, RequestRejectedNotificationHandler>();
builder.Services.AddScoped<IEventHandler<DueDateExtended>, DueDateExtendedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<DueDateExtended>, DueDateExtendedNotificationHandler>();
builder.Services.AddScoped<IEventHandler<ReturnRequested>, ReturnRequestedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<ReturnRequested>, ReturnRequestedNotificationHandler>();
builder.Services.AddScoped<IEventHandler<BookReturned>, BookReturnedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<BookReturned>, BookReturnedNotificationHandler>();
builder.Services.AddScoped<IEventHandler<BookOverdue>, BookOverdueActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<BookOverdue>, BookOverdueNotificationHandler>();
builder.Services.AddScoped<IEventHandler<FineCreated>, FineCreatedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<FineCreated>, FineCreatedNotificationHandler>();
builder.Services.AddScoped<IEventHandler<DigitalFileUploaded>, DigitalFileUploadedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<DigitalFileDownloaded>, DigitalFileDownloadedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<DigitalResourceFirstOpened>, DigitalResourceFirstOpenedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<DigitalLinkAdded>, DigitalLinkAddedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<DigitalResourceRemoved>, DigitalResourceRemovedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<ReservationCreated>, ReservationCreatedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<ReservationCreated>, ReservationCreatedNotificationHandler>();
builder.Services.AddScoped<IEventHandler<ReservationReady>, ReservationReadyActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<ReservationReady>, ReservationReadyNotificationHandler>();
builder.Services.AddScoped<IEventHandler<ReservationFulfilled>, ReservationFulfilledActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<ReservationFulfilled>, ReservationFulfilledNotificationHandler>();
builder.Services.AddScoped<IEventHandler<ReservationCancelled>, ReservationCancelledActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<ReservationCancelled>, ReservationCancelledNotificationHandler>();
builder.Services.AddScoped<IEventHandler<ReservationExpired>, ReservationExpiredActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<ReservationExpired>, ReservationExpiredNotificationHandler>();
builder.Services.AddScoped<IEventHandler<PaymentCompleted>, PaymentCompletedActivityLogHandler>();
builder.Services.AddScoped<IEventHandler<PaymentCompleted>, PaymentCompletedNotificationHandler>();

builder.Services.AddScoped<DevelopmentDataSeeder>();

// Configure cookie-based authentication (without ASP.NET Identity) with immediate deactivation check.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "LibraryAuth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var userId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (string.IsNullOrWhiteSpace(userId))
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }

                var userRepository = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
                var user = await userRepository.GetByIdAsync(userId, context.HttpContext.RequestAborted);
                if (user is null || !user.IsActive)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        await context.HttpContext.Response.WriteAsync(
            "Too many authentication attempts. Please wait a minute and try again.",
            cancellationToken);
    };

    options.AddPolicy("auth-post", httpContext =>
    {
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var path = httpContext.Request.Path.Value ?? string.Empty;
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"{ip}:{path}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 12,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});

builder.Services.AddHealthChecks()
    .AddCheck<MongoDbHealthCheck>("mongodb");

var app = builder.Build();

// Subscribe to the C# event delegate on DomainEventTelemetry for live event logging.
var eventTelemetry = app.Services.GetRequiredService<DomainEventTelemetry>();
eventTelemetry.EventPublished += (_, args) =>
{
    app.Logger.LogInformation(
        "Domain event {EventName} ({EventId}) processed by {HandlerCount} handler(s) with {FailureCount} failure(s).",
        args.Snapshot.EventName,
        args.Snapshot.EventId,
        args.Snapshot.HandlerCount,
        args.Snapshot.FailureCount);
};

// Ensure indexes and run development-only seeding when MongoDB is configured.
await InitializeDatabaseAsync(app);

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/Home/Error", "?statusCode={0}");
app.UseHttpsRedirection();

// Add defensive security headers on all HTTP responses.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline'; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
        "font-src 'self' https://fonts.gstatic.com; " +
        "img-src 'self' data: https://covers.openlibrary.org https://*.archive.org; " +
        "connect-src 'self' ws: wss:; " +
        "frame-ancestors 'none'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'";

    await next();
});

app.UseRouting();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (httpContext, report) =>
    {
        httpContext.Response.ContentType = "application/json";
        var isDevelopment = app.Environment.IsDevelopment();

        object payload = isDevelopment
            ? new
            {
                status = report.Status == HealthStatus.Healthy ? "healthy" : "unhealthy",
                totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
                checkedAtUtc = DateTimeOffset.UtcNow,
                checks = report.Entries.Select(entry => new
                {
                    name = entry.Key,
                    status = entry.Value.Status == HealthStatus.Healthy ? "healthy" : "unhealthy",
                    description = entry.Value.Description,
                    error = entry.Value.Exception?.Message,
                    data = entry.Value.Data
                })
            }
            : new
            {
                status = report.Status == HealthStatus.Healthy ? "healthy" : "unhealthy",
                totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
                checkedAtUtc = DateTimeOffset.UtcNow
            };

        await httpContext.Response.WriteAsJsonAsync(payload);
    }
});

app.MapHub<NotificationHub>("/hubs/notifications");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

var databaseName = builder.Configuration
    .GetSection(MongoDbSettings.SectionName)
    .GetValue<string>(nameof(MongoDbSettings.DatabaseName)) ?? "library_db";

app.Logger.LogInformation(
    "Starting LibraryManagementSystem.Web in {Environment} mode (MongoDB database: {DatabaseName}).",
    app.Environment.EnvironmentName,
    databaseName);

app.Run();

static void RegisterPaymentProvider(IServiceCollection services, IConfiguration configuration)
{
    var paymentSettings = configuration.GetSection(PaymentSettings.SectionName).Get<PaymentSettings>()
        ?? new PaymentSettings();

    var provider = (paymentSettings.Provider ?? "Fake").Trim();
    if (string.Equals(provider, "Fake", StringComparison.OrdinalIgnoreCase))
    {
        services.AddScoped<IPaymentProvider, FakePaymentProvider>();
        return;
    }

    throw new InvalidOperationException(
        $"Payment provider '{provider}' is not registered. Set 'PaymentSettings:Provider' to 'Fake' or register a custom IPaymentProvider.");
}

static void RegisterAiChatClient(IServiceCollection services, IConfiguration configuration)
{
    var aiSettings = configuration.GetSection(AiAssistantSettings.SectionName).Get<AiAssistantSettings>()
        ?? new AiAssistantSettings();

    if (!aiSettings.Enabled
        || string.Equals(aiSettings.Provider, "Disabled", StringComparison.OrdinalIgnoreCase)
        || string.IsNullOrWhiteSpace(aiSettings.ApiKey))
    {
        return;
    }

    if (string.Equals(aiSettings.Provider, "Gemini", StringComparison.OrdinalIgnoreCase))
    {
        services.AddSingleton<IChatClient>(_ =>
        {
            var googleClient = new Client(apiKey: aiSettings.ApiKey);
            return googleClient
                .AsIChatClient(aiSettings.Model)
                .AsBuilder()
                .UseFunctionInvocation()
                .Build();
        });
    }
}

static async Task InitializeDatabaseAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var mongoSettings = scope.ServiceProvider.GetRequiredService<IOptions<MongoDbSettings>>().Value;

    if (string.IsNullOrWhiteSpace(mongoSettings.ConnectionString))
    {
        app.Logger.LogWarning(
            "Skipping MongoDB index creation and development seeding because 'MongoDbSettings:ConnectionString' is not configured.");
        return;
    }

    try
    {
        var indexInitializer = scope.ServiceProvider.GetRequiredService<MongoDbIndexInitializer>();
        await indexInitializer.EnsureIndexesAsync();

        if (app.Environment.IsDevelopment())
        {
            var seeder = scope.ServiceProvider.GetRequiredService<DevelopmentDataSeeder>();
            await seeder.SeedAsync();
        }

        var categoryService = scope.ServiceProvider.GetRequiredService<ICategoryService>();
        await categoryService.MigrateExistingCategoriesAsync();
    }
    catch (InvalidOperationException ex)
    {
        app.Logger.LogWarning(ex, "Database initialization skipped a step due to missing configuration.");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Failed to initialize MongoDB indexes or development seed data at startup.");
    }
}

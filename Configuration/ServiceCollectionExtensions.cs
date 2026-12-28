using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Infrastructure.Persistence;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Jellywatch.Api.Infrastructure.BackgroundJobs;
using Microsoft.Data.Sqlite;
using System.Threading.RateLimiting;

namespace Jellywatch.Api.Configuration;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddJellywatchDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var databaseSettings = configuration.GetSection(DatabaseSettings.SectionName).Get<DatabaseSettings>() ?? new DatabaseSettings();

        var databasePath = databaseSettings.DatabasePath;
        if (!Path.IsPathRooted(databasePath))
        {
            databasePath = Path.GetFullPath(databasePath);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            DefaultTimeout = 30,
            Pooling = true,
        }.ToString();

        services.AddDbContext<JellywatchDbContext>(options =>
        {
            options.UseSqlite(connectionString);
            if (databaseSettings.EnableSensitiveDataLogging)
            {
                options.EnableSensitiveDataLogging();
            }
        });

        // Beside the database, so the encrypted keys can still be read after an update.
        services.AddDataProtection()
            .SetApplicationName("Jellywatch")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(databasePath)!, "data-protection-keys")));

        return services;
    }

    public static IServiceCollection AddJellywatchServices(this IServiceCollection services)
    {
        services.AddSingleton<LoginThrottle>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IJellyfinApiClient, JellyfinApiClient>();
        services.AddScoped<IStateCalculationService, StateCalculationService>();
        services.AddScoped<IPropagationService, PropagationService>();
        services.AddScoped<ISyncOrchestrationService, SyncOrchestrationService>();
        services.AddHostedService<JellyfinPollingService>();

        services.AddScoped<ITmdbApiClient, TmdbApiClient>();
        services.AddScoped<IOmdbApiClient, OmdbApiClient>();
        services.AddScoped<ITvMazeApiClient, TvMazeApiClient>();
        services.AddScoped<IMetadataResolutionService, MetadataResolutionService>();
        services.AddHostedService<ImportQueueWorker>();
        services.AddScoped<IPushNotificationService, PushNotificationService>();
        services.AddSingleton<IWebPushSender, WebPushSender>();
        services.AddSingleton<MetadataWriteGate>();
        services.AddScoped<BulkMetadataService>();
        services.AddHostedService<BulkMetadataWorker>();
        services.AddHostedService<PushNotificationWorker>();

        services.AddScoped<IAssetCacheService, AssetCacheService>();

        services.AddScoped<IWatchStateService, WatchStateService>();
        services.AddScoped<IHouseholdIntegrationAccess, HouseholdIntegrationAccess>();
        services.AddScoped<IHouseholdOAuthService, HouseholdOAuthService>();

        services.AddScoped<IWatchlistService, WatchlistService>();
        services.AddScoped<IJellyfinPlaylistSyncService, JellyfinPlaylistSyncService>();

        services.AddScoped<IMediaQueryService, MediaQueryService>();
        services.AddScoped<IActivityHistoryService, ActivityHistoryService>();
        services.AddScoped<IStatsService, StatsService>();

        services.AddScoped<IDataImportExportService, DataImportExportService>();

        services.AddScoped<IAdminService, AdminService>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<IBackupScheduleManagementService, BackupScheduleManagementService>();
        services.AddScoped<INoteService, NoteService>();

        services.AddSingleton<Jellywatch.Api.Infrastructure.BackgroundJobs.BackupScheduleService>();
        services.AddHostedService(sp => sp.GetRequiredService<Jellywatch.Api.Infrastructure.BackgroundJobs.BackupScheduleService>());

        services.AddScoped<RadarrApiClient>();
        services.AddScoped<SonarrApiClient>();

        services.AddMemoryCache();
        services.AddScoped<LibrarySourceClient>();
        services.AddScoped<LibraryImportService>();

        return services;
    }

    public static IServiceCollection AddJellywatchHttpClients(this IServiceCollection services)
    {
        services.AddHttpClient("JellyfinClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30));

        services.AddHttpClient("TmdbClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(15));

        services.AddHttpClient("OmdbClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(10));

        services.AddHttpClient("TvMazeClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(15));

        services.AddHttpClient("AssetClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30));

        services.AddHttpClient("CoverClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false // Prevent redirect-based SSRF
            });

        services.AddHttpClient(LibrarySourceClient.HttpClientName)
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false // The key must not follow a redirect to another server
            });

        services.AddHttpClient("RadarrClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(10));

        services.AddHttpClient("SonarrClient")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(10));

        services.AddHttpContextAccessor();

        return services;
    }

    public static IServiceCollection AddJellywatchCors(this IServiceCollection services, IConfiguration configuration, ILoggerFactory? loggerFactory = null)
    {
        var corsSettings = configuration.GetSection(CorsSettings.SectionName).Get<CorsSettings>() ?? new CorsSettings();

        if (!corsSettings.AllowedOrigins.Any())
        {
            var logger = loggerFactory?.CreateLogger("Jellywatch.Cors");
            logger?.LogWarning("CORS is configured with AllowAnyOrigin because no specific origins are set. " +
                "Configure CorsSettings:AllowedOrigins or CORS_ALLOWED_ORIGINS for production use.");
        }

        services.AddCors(options =>
        {
            options.AddPolicy("AllowSpecificOrigins", policy =>
            {
                if (corsSettings.AllowedOrigins.Any())
                {
                    policy.WithOrigins(corsSettings.AllowedOrigins.ToArray())
                          .AllowAnyHeader()
                          .AllowAnyMethod()
                          .AllowCredentials();
                }
                else
                {
                    policy.AllowAnyOrigin()
                          .AllowAnyHeader()
                          .AllowAnyMethod();
                }
            });

            options.AddPolicy("AllowAll", policy =>
            {
                policy.AllowAnyOrigin()
                      .AllowAnyHeader()
                      .AllowAnyMethod();
            });
        });

        return services;
    }

    public static IServiceCollection AddJellywatchAuth(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        var jwtSettings = configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>() ?? new JwtSettings();

        if (environment.IsProduction())
        {
            var knownDefaults = new[]
            {
                "ThisIsAVerySecureSecretKeyThatShouldBeChangedInProduction123456789",
                "CHANGE_THIS_TO_A_SECURE_KEY_IN_PRODUCTION",
                "YourSecretKeyHere-MustBeAtLeast32Characters!",
                "JellywatchDefaultDevKeyChangeInProduction2025!"
            };

            if (knownDefaults.Any(d => string.Equals(d, jwtSettings.SecretKey, StringComparison.Ordinal)))
            {
                using var loggerFactory = LoggerFactory.Create(b => b.AddConsole());
                loggerFactory.CreateLogger<JwtSettings>().LogWarning(
                    "JWT_SECRET_KEY still has an example value. Anyone who knows it can sign in as any user: set a unique one.");
            }
        }

        services.AddAuthentication(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtSettings.Issuer,
                    ValidAudience = jwtSettings.Audience,
                    IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(
                        System.Text.Encoding.UTF8.GetBytes(jwtSettings.SecretKey))
                };

                options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        // Tokens issued before sessions existed carry no session and simply run out.
                        var sessionId = context.Principal?.FindFirst(AuthService.SessionClaim)?.Value;
                        if (sessionId is null) return;

                        var auth = context.HttpContext.RequestServices.GetRequiredService<IAuthService>();
                        if (!int.TryParse(context.Principal!.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId)
                            || !await auth.IsSessionActiveAsync(sessionId, userId))
                            context.Fail("The session was closed.");
                    },
                    OnAuthenticationFailed = context =>
                    {
                        var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<JwtSettings>>();

                        if (context.Exception.Message.Contains("expired") || context.Exception.Message.Contains("IDX10223"))
                        {
                            logger.LogWarning("Token has expired — client needs to re-authenticate");
                        }
                        else
                        {
                            logger.LogError("Authentication failed: {Message}", context.Exception.Message);
                        }
                        return Task.CompletedTask;
                    }
                };
            });

        services.AddAuthorization();

        return services;
    }

    public static IServiceCollection AddJellywatchSwagger(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new()
            {
                Title = "Jellywatch API",
                Version = "v0.1.0",
                Description = "API for tracking Jellyfin watch activity with metadata enrichment"
            });

            c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Description = "JWT Authorization header using the Bearer scheme. Example: \"Bearer {token}\"",
                Name = "Authorization",
                In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT"
            });

            c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
            {
                {
                    new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                    {
                        Reference = new Microsoft.OpenApi.Models.OpenApiReference
                        {
                            Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                            Id = "Bearer"
                        }
                    },
                    Array.Empty<string>()
                }
            });
        });

        return services;
    }

    public static IServiceCollection AddJellywatchRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                ClientAddress(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
            options.AddPolicy("household-authorize", context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
            options.AddPolicy("household-token", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });
        return services;
    }

    // Behind the web container every request shares its address. These two headers are overwritten by the
    // proxies on the way in, unlike X-Forwarded-For, which keeps whatever the client sent.
    private static string ClientAddress(HttpContext context)
    {
        foreach (var header in new[] { "CF-Connecting-IP", "X-Real-IP" })
            if (context.Request.Headers[header].ToString() is { Length: > 0 } address)
                return address;
        return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    public static void LoadEnvironmentFile(this WebApplicationBuilder builder)
    {
        var envFilePath = Path.Combine(Directory.GetCurrentDirectory(), ".env");
        if (!File.Exists(envFilePath)) return;

        foreach (var line in File.ReadAllLines(envFilePath))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                continue;

            var parts = line.Split('=', 2);
            if (parts.Length == 2)
            {
                Environment.SetEnvironmentVariable(parts[0].Trim(), parts[1].Trim());
            }
        }
    }

    public static void ApplyEnvironmentOverrides(this WebApplicationBuilder builder)
    {
        builder.Configuration["JellyfinSettings:BaseUrl"] = Environment.GetEnvironmentVariable("JELLYFIN_BASE_URL")
            ?? builder.Configuration["JellyfinSettings:BaseUrl"];
        var allowedUrls = Environment.GetEnvironmentVariable("JELLYFIN_ALLOWED_URLS");
        if (!string.IsNullOrWhiteSpace(allowedUrls))
        {
            var urls = allowedUrls.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < urls.Length; i++)
                builder.Configuration[$"JellyfinSettings:AllowedUrls:{i}"] = urls[i];
        }
        builder.Configuration["JellyfinSettings:ApiKey"] = Environment.GetEnvironmentVariable("JELLYFIN_API_KEY")
            ?? builder.Configuration["JellyfinSettings:ApiKey"];
        builder.Configuration["JellyfinSettings:WebhookSecret"] = Environment.GetEnvironmentVariable("JELLYFIN_WEBHOOK_SECRET")
            ?? builder.Configuration["JellyfinSettings:WebhookSecret"];

        builder.Configuration["JwtSettings:SecretKey"] = Environment.GetEnvironmentVariable("JWT_SECRET_KEY")
            ?? builder.Configuration["JwtSettings:SecretKey"];
        builder.Configuration["JwtSettings:Issuer"] = Environment.GetEnvironmentVariable("JWT_ISSUER")
            ?? builder.Configuration["JwtSettings:Issuer"];
        builder.Configuration["JwtSettings:Audience"] = Environment.GetEnvironmentVariable("JWT_AUDIENCE")
            ?? builder.Configuration["JwtSettings:Audience"];
        if (int.TryParse(Environment.GetEnvironmentVariable("JWT_EXPIRATION_MINUTES"), out var expMinutes))
        {
            builder.Configuration["JwtSettings:ExpirationMinutes"] = expMinutes.ToString();
        }

        builder.Configuration["TmdbSettings:ApiKey"] = Environment.GetEnvironmentVariable("TMDB_API_KEY")
            ?? builder.Configuration["TmdbSettings:ApiKey"];
        builder.Configuration["OmdbSettings:ApiKey"] = Environment.GetEnvironmentVariable("OMDB_API_KEY")
            ?? builder.Configuration["OmdbSettings:ApiKey"];

        builder.Configuration["SonarrSettings:BaseUrl"] = Environment.GetEnvironmentVariable("SONARR_BASE_URL")
            ?? Environment.GetEnvironmentVariable("SONARR_URL")
            ?? builder.Configuration["SonarrSettings:BaseUrl"];
        builder.Configuration["SonarrSettings:ApiKey"] = Environment.GetEnvironmentVariable("SONARR_API_KEY")
            ?? builder.Configuration["SonarrSettings:ApiKey"];
        builder.Configuration["RadarrSettings:BaseUrl"] = Environment.GetEnvironmentVariable("RADARR_BASE_URL")
            ?? Environment.GetEnvironmentVariable("RADARR_URL")
            ?? builder.Configuration["RadarrSettings:BaseUrl"];
        builder.Configuration["RadarrSettings:ApiKey"] = Environment.GetEnvironmentVariable("RADARR_API_KEY")
            ?? builder.Configuration["RadarrSettings:ApiKey"];

        builder.Configuration["HouseholdIntegration:ClientId"] = Environment.GetEnvironmentVariable("HOUSEHOLD_CLIENT_ID")
            ?? builder.Configuration["HouseholdIntegration:ClientId"];
        var householdRedirectUris = Environment.GetEnvironmentVariable("HOUSEHOLD_REDIRECT_URIS");
        if (!string.IsNullOrWhiteSpace(householdRedirectUris))
        {
            var redirects = householdRedirectUris.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < redirects.Length; i++)
                builder.Configuration[$"HouseholdIntegration:RedirectUris:{i}"] = redirects[i];
        }
        ApplyPositiveIntOverride(builder, "HOUSEHOLD_ACCESS_TOKEN_MINUTES", "HouseholdIntegration:AccessTokenMinutes");
        ApplyPositiveIntOverride(builder, "HOUSEHOLD_REFRESH_TOKEN_DAYS", "HouseholdIntegration:RefreshTokenDays");
        ApplyPositiveIntOverride(builder, "HOUSEHOLD_AUTHORIZATION_CODE_MINUTES", "HouseholdIntegration:AuthorizationCodeMinutes");

        builder.Configuration["WebPush:Enabled"] = Environment.GetEnvironmentVariable("JELLYWATCH_WEBPUSH_ENABLED")
            ?? builder.Configuration["WebPush:Enabled"];
        builder.Configuration["WebPush:MetadataRefreshEnabled"] = Environment.GetEnvironmentVariable("JELLYWATCH_METADATA_REFRESH_ENABLED")
            ?? builder.Configuration["WebPush:MetadataRefreshEnabled"];
        builder.Configuration["WebPush:PublicKey"] = Environment.GetEnvironmentVariable("JELLYWATCH_WEBPUSH_PUBLIC_KEY")
            ?? builder.Configuration["WebPush:PublicKey"];
        builder.Configuration["WebPush:PrivateKey"] = Environment.GetEnvironmentVariable("JELLYWATCH_WEBPUSH_PRIVATE_KEY")
            ?? builder.Configuration["WebPush:PrivateKey"];
        builder.Configuration["WebPush:Subject"] = Environment.GetEnvironmentVariable("JELLYWATCH_WEBPUSH_SUBJECT")
            ?? builder.Configuration["WebPush:Subject"];
        ApplyPositiveIntOverride(builder, "JELLYWATCH_WEBPUSH_WORKER_INTERVAL_SECONDS", "WebPush:WorkerIntervalSeconds");
        builder.Configuration["WebPush:MetadataTimeZoneId"] = Environment.GetEnvironmentVariable("JELLYWATCH_METADATA_TIMEZONE")
            ?? builder.Configuration["WebPush:MetadataTimeZoneId"];
        if (int.TryParse(Environment.GetEnvironmentVariable("JELLYWATCH_METADATA_DAILY_HOUR"), out var dailyHour) && dailyHour is >= 0 and <= 23)
            builder.Configuration["WebPush:MetadataDailyHour"] = dailyHour.ToString();
        ApplyPositiveIntOverride(builder, "JELLYWATCH_METADATA_ITEM_DELAY_SECONDS", "WebPush:MetadataItemDelaySeconds");

        builder.Configuration["DatabaseSettings:DatabasePath"] = Environment.GetEnvironmentVariable("DATABASE_PATH")
            ?? builder.Configuration["DatabaseSettings:DatabasePath"];

        var corsOriginsRaw = Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS");
        if (!string.IsNullOrWhiteSpace(corsOriginsRaw))
        {
            var origins = corsOriginsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < origins.Length; i++)
            {
                builder.Configuration[$"CorsSettings:AllowedOrigins:{i}"] = origins[i];
            }
        }
    }

    public static void BindConfigurationSections(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<JellyfinSettings>(configuration.GetSection(JellyfinSettings.SectionName));
        services.Configure<JwtSettings>(configuration.GetSection(JwtSettings.SectionName));
        services.Configure<CorsSettings>(configuration.GetSection(CorsSettings.SectionName));
        services.Configure<DatabaseSettings>(configuration.GetSection(DatabaseSettings.SectionName));
        services.Configure<TmdbSettings>(configuration.GetSection(TmdbSettings.SectionName));
        services.Configure<OmdbSettings>(configuration.GetSection(OmdbSettings.SectionName));
        services.Configure<SonarrSettings>(configuration.GetSection(SonarrSettings.SectionName));
        services.Configure<RadarrSettings>(configuration.GetSection(RadarrSettings.SectionName));
        services.Configure<HouseholdIntegrationSettings>(configuration.GetSection(HouseholdIntegrationSettings.SectionName));
        services.Configure<WebPushSettings>(configuration.GetSection(WebPushSettings.SectionName));
    }

    private static void ApplyPositiveIntOverride(WebApplicationBuilder builder, string environmentName, string configurationName)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable(environmentName), out var value) && value > 0)
            builder.Configuration[configurationName] = value.ToString();
    }
}

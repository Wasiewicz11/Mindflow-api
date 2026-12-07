using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Mindflow.Api.Services.Notes;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Authentication;
using Mindflow.Api.Data;
using Mindflow.Api.Hubs;
using Mindflow.Api.Middleware;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;
using Mindflow.Api.Services;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.Ai.Agent;
using Mindflow.Api.Services.Ai.Dictation;
using Mindflow.Api.Services.Ai.Providers;
using Mindflow.Api.Services.GoogleCalendar;
using Mindflow.Api.Services.Integrations;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Services.Reminders;
using Mindflow.Api.Services.Telegram;

namespace Mindflow.Api.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMindflowDatabase(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<MindflowDbContext>(opt =>
            opt.UseNpgsql(config.GetConnectionString("Database"))
               .UseSnakeCaseNamingConvention());
        return services;
    }

    public static IServiceCollection AddMindflowAuth(this IServiceCollection services, IConfiguration config)
    {
        var schemes = new List<string>();

        var authBuilder = services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = "Mindflow";
            options.DefaultChallengeScheme = "Mindflow";
        });

        authBuilder.AddGoogleJwt(config, schemes);
        authBuilder.AddMindflowJwt(config, schemes);
        // Deliberately absent from `schemes`: an integration key must not satisfy the default policy.
        authBuilder.AddScheme<AuthenticationSchemeOptions, IntegrationTokenAuthenticationHandler>(
            IntegrationTokenAuthenticationDefaults.Scheme,
            _ => { });

        services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder()
                .AddAuthenticationSchemes([.. schemes])
                .RequireAuthenticatedUser()
                .Build();
        });

        return services;
    }

    private static AuthenticationBuilder AddMindflowJwt(
        this AuthenticationBuilder builder,
        IConfiguration config,
        List<string> schemes)
    {
        const string scheme = "Mindflow";
        schemes.Add(scheme);

        return builder.AddJwtBearer(scheme, options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = config["Jwt:Issuer"],
                ValidateAudience = true,
                ValidAudience = config["Jwt:Audience"],
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(config["Jwt:Secret"]
                        ?? throw new InvalidOperationException("Jwt:Secret is not configured."))),
                ValidateLifetime = true
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;

                    if (!string.IsNullOrEmpty(accessToken) &&
                        path.StartsWithSegments("/hubs"))
                    {
                        context.Token = accessToken;
                    }

                    return Task.CompletedTask;
                }
            };
        });
    }

    private static AuthenticationBuilder AddGoogleJwt(
        this AuthenticationBuilder builder,
        IConfiguration config,
        List<string> schemes)
    {
        const string scheme = "Google";
        schemes.Add(scheme);

        return builder.AddJwtBearer(scheme, options =>
        {
            options.Authority = "https://accounts.google.com";
            var audiences = new List<string>();
            var webClientId = config["Google:ClientId"];
            var iosClientId = config["Google:IosClientId"];
            if (!string.IsNullOrWhiteSpace(webClientId)) audiences.Add(webClientId);
            if (!string.IsNullOrWhiteSpace(iosClientId)) audiences.Add(iosClientId);
            options.TokenValidationParameters.ValidAudiences = audiences;

            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    if (context.Principal?.Identity is ClaimsIdentity identity &&
                        !identity.HasClaim(c => c.Type == "auth_provider"))
                    {
                        identity.AddClaim(new Claim("auth_provider", nameof(AuthProvider.Google)));
                    }

                    return Task.CompletedTask;
                },
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;

                    if (!string.IsNullOrEmpty(accessToken) &&
                        path.StartsWithSegments("/hubs"))
                    {
                        context.Token = accessToken;
                    }

                    return Task.CompletedTask;
                }
            };
        });
    }

    public static IServiceCollection AddMindflowRepositories(this IServiceCollection services)
    {
        services.AddScoped<ISpaceRepository, SpaceRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IProjectTagRepository, ProjectTagRepository>();
        services.AddScoped<IProjectStatusTemplateRepository, ProjectStatusTemplateRepository>();
        services.AddScoped<ITaskStatusTemplateRepository, TaskStatusTemplateRepository>();
        services.AddScoped<IProgressEntryRepository, ProgressEntryRepository>();
        services.AddScoped<ITaskRepository, TaskRepository>();
        services.AddScoped<ITaskSubtaskRepository, TaskSubtaskRepository>();
        services.AddScoped<ITaskTimeEntryRepository, TaskTimeEntryRepository>();
        services.AddScoped<ICalendarBlockRepository, CalendarBlockRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IIntegrationTokenRepository, IntegrationTokenRepository>();
        services.AddScoped<IIntegrationAuthorizationCodeRepository, IntegrationAuthorizationCodeRepository>();
        services.AddScoped<IPomodoroSessionRepository, PomodoroSessionRepository>();
        services.AddScoped<IBrainGraphRepository, BrainGraphRepository>();
        services.AddScoped<IGoalDayRepository, GoalDayRepository>();
        return services;
    }

    public static IServiceCollection AddMindflowServices(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<IPomodoroEventBroker, PomodoroEventBroker>();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IIntegrationSpaceScope, IntegrationSpaceScope>();
        services.AddScoped<IAccessService, AccessService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IStorageService, SupabaseStorageService>();
        services.AddScoped<ISpaceService, SpaceService>();
        services.AddScoped<IProjectService, ProjectService>();
        services.AddScoped<IProjectTagService, ProjectTagService>();
        services.AddScoped<IProjectStatusTemplateService, ProjectStatusTemplateService>();
        services.AddScoped<ITaskStatusTemplateService, TaskStatusTemplateService>();
        services.AddScoped<IProgressLogService, ProgressLogService>();
        services.AddScoped<IProjectSummaryService, ProjectSummaryService>();
        services.AddScoped<ITaskService, TaskService>();
        services.AddScoped<ITaskRecurrenceService, TaskRecurrenceService>();
        services.AddScoped<ITaskSubtaskService, TaskSubtaskService>();
        services.AddScoped<ITaskTimeEntryService, TaskTimeEntryService>();
        services.AddScoped<ITaskActivityService, TaskActivityService>();
        services.AddScoped<ICalendarBlockService, CalendarBlockService>();
        services.AddScoped<IPomodoroSessionService, PomodoroSessionService>();
        services.AddScoped<IBrainGraphService, BrainGraphService>();
        services.AddScoped<IGoalDayService, GoalDayService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<INoteService, NoteService>();
        services.AddScoped<IJournalService, JournalService>();
        services.AddScoped<NoteSuggestionReader>();
        services.AddScoped<INoteSuggestionService, NoteSuggestionService>();
        services.AddScoped<IWebPushSender, WebPushSender>();
        services.AddSingleton<IReminderActionTokens, ReminderActionTokens>();
        services.AddScoped<IReminderChannel, InAppReminderChannel>();
        services.AddScoped<IReminderChannel, PushReminderChannel>();
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddScoped<IEmailDelivery, EmailDelivery>();
        services.AddScoped<IEmailSettingsResolver, EmailSettingsResolver>();
        services.AddScoped<IEmailSettingsService, EmailSettingsService>();
        services.AddScoped<IGmailClient, GmailClient>();
        services.AddScoped<IGmailConnectionService, GmailConnectionService>();
        services.AddScoped<IReminderChannel, EmailReminderChannel>();
        services.AddScoped<IReminderDispatcher, ReminderDispatcher>();
        services.AddScoped<ITaskReminderService, TaskReminderService>();
        services.AddScoped<IReminderActionService, ReminderActionService>();
        services.AddScoped<ICustomReminderService, CustomReminderService>();
        services.AddScoped<ICustomReminderJob, CustomReminderJob>();
        services.AddScoped<IRecurringReminderJob, RecurringReminderJob>();
        services.AddScoped<ITasksNotifier, TasksNotifier>();
        services.AddScoped<TokenService>();
        if (!string.Equals(Environment.GetEnvironmentVariable("EF_DESIGN_TIME"), "true", StringComparison.Ordinal))
            services.AddHostedService<TaskRecurrenceMaterializerHostedService>();
        return services;
    }

    public static IServiceCollection AddMindflowRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(IntegrationRoutes.RateLimitPolicy, context =>
            {
                var permitsPerMinute = context.RequestServices
                    .GetRequiredService<IOptions<IntegrationTokenOptions>>()
                    .Value.RateLimitPermitsPerMinute;

                // Per token, not per IP: behind a proxy every caller shares one address.
                var tokenId = context.User.FindFirstValue(IntegrationTokenAuthenticationDefaults.TokenIdClaim);
                var partitionKey = tokenId is null
                    ? $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}"
                    : $"token:{tokenId}";

                return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = permitsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    SegmentsPerWindow = 6,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
            });

            options.AddPolicy(IntegrationRoutes.OAuthRateLimitPolicy, context =>
            {
                var services = context.RequestServices;
                var permitsPerMinute = services
                    .GetRequiredService<IOptions<IntegrationTokenOptions>>()
                    .Value.OAuthRateLimitPermitsPerMinute;

                var clientId = context.Items[OAuthClientIdCaptureMiddleware.ItemKey] as string;
                var knownClientId = services.GetRequiredService<IIntegrationClientRegistry>().Find(clientId)?.Id ?? "unknown";
                var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

                return RateLimitPartition.GetFixedWindowLimiter($"oauth:{knownClientId}:{ip}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });

            options.AddPolicy(AiRateLimits.Policy, context =>
            {
                var permitsPerMinute = context.RequestServices
                    .GetRequiredService<IOptions<AiOptions>>()
                    .Value.Dictation.PermitsPerMinute;
                var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                var partitionKey = userId is null
                    ? $"ai-ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}"
                    : $"ai-user:{userId}";

                return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });

            options.AddPolicy(EmailRateLimits.TestPolicy, context =>
            {
                var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                var partitionKey = userId is null
                    ? $"email-ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}"
                    : $"email-user:{userId}";

                return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 5,
                    Window = TimeSpan.FromMinutes(10),
                    QueueLimit = 0
                });
            });

                        options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)retryAfter.TotalSeconds).ToString(NumberFormatInfo.InvariantInfo);
                }

                return ValueTask.CompletedTask;
            };
        });

        return services;
    }

    public static IServiceCollection AddMindflowIntegrations(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<IntegrationTokenOptions>()
            .Bind(config.GetSection(IntegrationTokenOptions.SectionName))
            .Validate(
                options => !options.IsConfigured || Encoding.UTF8.GetByteCount(options.HashPepper!) >= 32,
                $"{IntegrationTokenOptions.SectionName}:HashPepper must contain at least 32 bytes.")
            .ValidateOnStart();

        services.AddOptions<IntegrationClientsOptions>()
            .Bind(config.GetSection(IntegrationClientsOptions.SectionName))
            .Validate(
                options => options.Clients.Values.All(client =>
                    string.IsNullOrEmpty(client.SecretHash) || IntegrationClientRegistry.IsSha256Hex(client.SecretHash)),
                $"{IntegrationClientsOptions.SectionName}:Clients:*:SecretHash must be a 64-character SHA-256 hex string.")
            .ValidateOnStart();

        services.AddSingleton<IIntegrationClientRegistry, IntegrationClientRegistry>();
        services.AddScoped<IIntegrationService, IntegrationService>();
        services.AddScoped<IIntegrationAuthorizationService, IntegrationAuthorizationService>();
        services.AddScoped<IIntegrationProjectService, IntegrationProjectService>();
        services.AddScoped<IIntegrationSpaceService, IntegrationSpaceService>();
        services.AddScoped<IIntegrationChangesService, IntegrationChangesService>();
        services.AddScoped<IIntegrationTaskQueryService, IntegrationTaskQueryService>();
        services.AddScoped<IIntegrationDocsService, IntegrationDocsService>();
        services.AddScoped<IIntegrationExternalTaskService, IntegrationExternalTaskService>();

        return services;
    }

    public static IServiceCollection AddMindflowStorage(this IServiceCollection services, IConfiguration config)
    {
        var serviceUrl = config["SupabaseStorage:ServiceUrl"]
            ?? throw new InvalidOperationException("SupabaseStorage:ServiceUrl is not configured.");
        var accessKey = config["SupabaseStorage:AccessKey"]
            ?? throw new InvalidOperationException("SupabaseStorage:AccessKey is not configured.");
        var secretKey = config["SupabaseStorage:SecretKey"]
            ?? throw new InvalidOperationException("SupabaseStorage:SecretKey is not configured.");

        var s3Config = new AmazonS3Config
        {
            ServiceURL = serviceUrl,
            ForcePathStyle = true
        };

        var credentials = new BasicAWSCredentials(accessKey, secretKey);
        services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(credentials, s3Config));
        services.AddHttpClient();

        return services;
    }

    public static IServiceCollection AddMindflowGoogleCalendar(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<GoogleCalendarOptions>(config.GetSection(GoogleCalendarOptions.SectionName));

        services.AddSingleton<IGoogleTokenProtector, GoogleTokenProtector>();
        services.AddSingleton<IOAuthStateProtector, OAuthStateProtector>();
        services.AddScoped<IGoogleCalendarConnectionRepository, GoogleCalendarConnectionRepository>();
        services.AddScoped<IGoogleCalendarClient, GoogleCalendarClient>();
        services.AddScoped<IGoogleCalendarSyncService, GoogleCalendarSyncService>();
        services.AddScoped<IGoogleCalendarConnectionService, GoogleCalendarConnectionService>();

        return services;
    }

    public static IServiceCollection AddMindflowAi(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<AiOptions>(config.GetSection(AiOptions.SectionName));

        services.AddScoped<IDaySnapshotBuilder, DaySnapshotBuilder>();
        services.AddScoped<ISuggestionRepository, SuggestionRepository>();
        services.AddScoped<IAiUsageRepository, AiUsageRepository>();
        services.AddScoped<ISuggestionActionExecutor, SuggestionActionExecutor>();
        services.AddScoped<IAiSuggestionOrchestrator, AiSuggestionOrchestrator>();
        services.AddScoped<ISuggestionService, SuggestionService>();
        services.AddScoped<IDayPlanWriter, DayPlanWriter>();

        services.AddSingleton<IAiKeyProtector, AiKeyProtector>();
        services.AddScoped<IUserAiSettingsRepository, UserAiSettingsRepository>();
        services.AddScoped<IAiCredentialResolver, AiCredentialResolver>();
        services.AddScoped<IAiConnectionChecker, AiConnectionChecker>();
        services.AddScoped<IAiSettingsService, AiSettingsService>();
        services.AddScoped<IDictationEngine, GeminiDictationEngine>();
        services.AddScoped<IDictationEngine, OpenAiDictationEngine>();
        services.AddScoped<IDictationQuota, DictationQuota>();
        services.AddScoped<IDictationContextBuilder, DictationContextBuilder>();
        services.AddScoped<IDictationService, DictationService>();
        services.AddScoped<AgentContextBuilder>();
        services.AddScoped<AgentPlanExecutor>();
        services.AddScoped<IAgentService, AgentService>();
        services.AddSingleton<NoteDictationQueue>();
        services.AddScoped<NoteDictationProcessor>();
        if (config.GetValue("Notes:Dictation:WorkerEnabled", true))
            services.AddHostedService<NoteDictationWorker>();
        services.AddHttpClient<GeminiApi>(client => client.Timeout = TimeSpan.FromSeconds(120));
        services.AddHttpClient<OpenAiApi>(client => client.Timeout = TimeSpan.FromSeconds(120));

        services.AddScoped<IAiSuggestionProvider, GeminiSuggestionProvider>();
        services.AddScoped<IAiSuggestionProvider, OpenAiSuggestionProvider>();
        services.AddScoped<IAiSuggestionProvider, RuleBasedSuggestionProvider>();

        return services;
    }

    public static IServiceCollection AddMindflowTelegram(this IServiceCollection services, IConfiguration config)
    {
        services.AddHttpClient<TelegramApi>(c =>
        {
            c.BaseAddress = new Uri("https://api.telegram.org/");
            c.Timeout = TimeSpan.FromSeconds(40);
        }).RemoveAllLoggers();
        services.AddScoped<ITelegramTaskCapture, TelegramTaskCapture>();
        services.AddScoped<ITelegramService, TelegramService>();
        services.AddScoped<ITelegramNotifier, TelegramNotifier>();
        services.AddScoped<ITelegramAiPlan, TelegramAiPlan>();
        services.AddScoped<IReminderChannel, TelegramReminderChannel>();
        if (TelegramOptions.From(config)?.UsePolling == true)
            services.AddHostedService<TelegramPollingService>();

        return services;
    }
}

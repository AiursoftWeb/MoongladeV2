using Aiursoft.AgentKit;
using Aiursoft.AgentKit.AgentRunner;
using Aiursoft.CSTools.Tools;
using Aiursoft.DbTools.Switchable;
using Aiursoft.Scanner;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Services.Agents;
using Aiursoft.WebTools.Abstractions.Models;
using Aiursoft.WebTools;
using Aiursoft.WebTools.OfficialPlugins;
using Aiursoft.MoongladeV2.InMemory;
using Aiursoft.MoongladeV2.MySql;
using Aiursoft.MoongladeV2.Services.Authentication;
using Aiursoft.MoongladeV2.Sqlite;
using Aiursoft.UiStack.Layout;
using Aiursoft.UiStack.Navigation;
using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Mvc.Razor;
using Aiursoft.ClickhouseLoggerProvider;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Aiursoft.Canon.TaskQueue;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Canon.ScheduledTasks;
using Aiursoft.Dotlang.Shared;
using Aiursoft.GptClient.Services;
using Edi.Captcha;

namespace Aiursoft.MoongladeV2;

public class Startup : IWebStartup
{
    public void ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
    {
        // AppSettings.
        services.Configure<AppSettings>(configuration.GetSection("AppSettings"));
        services.Configure<ViewCountOptions>(configuration.GetSection("ViewCount"));
        services.Configure<HandleRobotsOptions>(options =>
        {
            options.SitemapUrl ??= "/sitemap.xml";
            options.ExtraDisallowPaths.Add("/Admin/");
            options.ExtraDisallowPaths.Add("/Agent");
            options.ExtraDisallowPaths.Add("/Comments/");
            options.ExtraDisallowPaths.Add("/Home");
            options.ExtraDisallowPaths.Add("/Pages/");
            options.ExtraDisallowPaths.Add("/page/preview/");
            options.ExtraDisallowPaths.Add("/search");
            options.ExtraDisallowPaths.Add("/share/");
            options.ExtraDisallowPaths.Add("/contract/");
        });

        // Relational database
        var (connectionString, dbType, allowCache) = configuration.GetDbSettings();
        services.AddSwitchableRelationalDatabase(
            dbType: EntryExtends.IsInUnitTests() ? "InMemory" : dbType,
            connectionString: connectionString,
            supportedDbs:
            [
                new MySqlSupportedDb(allowCache: allowCache, splitQuery: false),
                new SqliteSupportedDb(allowCache: allowCache, splitQuery: true),
                new InMemorySupportedDb()
            ]);

        services.AddLogging(builder =>
        {
            builder.AddClickhouse(options => configuration.GetSection("Logging:Clickhouse").Bind(options));
        });

        // Authentication and Authorization
        services.AddTemplateAuth(configuration);

        // Services
        services.AddMacroRateLimiting(options => configuration.GetSection("MacroRateLimit").Bind(options));
        services.AddMemoryCache();
        services.AddHttpClient();
        services.AddHttpClient("MoongladeV2AgentModel", client => client.Timeout = TimeSpan.FromSeconds(60));
        services.AddHttpContextAccessor();
        services.AddAssemblyDependencies(typeof(Startup).Assembly);
        services.AddStatelessCaptcha();
        services.AddSingleton<NavigationState<Startup>>();
        services.AddSingleton<Services.ViewCountService>();
        services.AddHostedService<Services.ViewCountArchiveService>();

        // AI translation infrastructure (Dotlang)
        services.AddScoped<ChatClient>();
        services.AddScoped<MarkdownShredder>();

        // Background job queue
        services.AddTaskQueueEngine();
        services.AddScheduledTaskEngine();
        services.RegisterBackgroundJob<Services.BackgroundJobs.DummyJob>();
        var orphanAvatarCleanupJob = services.RegisterBackgroundJob<Services.BackgroundJobs.OrphanAvatarCleanupJob>();
        services.RegisterScheduledTask(registration: orphanAvatarCleanupJob, period: TimeSpan.FromHours(6), startDelay: TimeSpan.FromMinutes(5));
        var orphanMarkdownImageCleanupJob = services.RegisterBackgroundJob<Services.BackgroundJobs.OrphanMarkdownImageCleanupJob>();
        services.RegisterScheduledTask(registration: orphanMarkdownImageCleanupJob, period: TimeSpan.FromHours(6), startDelay: TimeSpan.FromMinutes(10));

        // AI: embedding cache (singleton — shared by all requests for cosine-similarity search)
        services.AddSingleton<Services.DocumentEmbeddingCache>();
        services.AddSingleton<Services.SearchRateLimiter>();
        services.AddScoped<Services.DocumentVectorSearchService>();

        // AI: read-only grounded blog assistant
        services.AddScoped<OpenAiCompatibleAgentModelClient>();
        services.AddScoped<IAgentModelClient>(sp => sp.GetRequiredService<OpenAiCompatibleAgentModelClient>());
        services.AddScoped<IAgentRunner>(sp => AgentRunnerFactory.CreateBounded(sp.GetRequiredService<IAgentModelClient>()));
        services.AddScoped<DocumentSearchAgentTool>();
        services.AddScoped<ReadPostAgentTool>();
        services.AddScoped<ListRecentPostsAgentTool>();
        services.AddScoped<IDocumentAgentToolCatalog, DocumentAgentToolCatalog>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<AgentRequestLimiter>();
        services.AddSingleton<IDocumentConversationQueue, DocumentConversationQueue>();
        services.AddSingleton<DocumentConversationService>();
        services.AddScoped<GroundedDocumentAnswerService>();
        services.AddScoped<IDocumentTurnExecutor>(sp => sp.GetRequiredService<GroundedDocumentAnswerService>());

        // AI: source language detection — classifies each document's original language
        var detectSourceJob = services.RegisterBackgroundJob<Services.BackgroundJobs.DetectSourceCultureJob>();
        services.RegisterScheduledTask(registration: detectSourceJob, period: TimeSpan.FromMinutes(10), startDelay: TimeSpan.FromSeconds(30));

        // AI: localization job — translates posts to configured languages
        var localizeDocsJob = services.RegisterBackgroundJob<Services.BackgroundJobs.LocalizeDocumentsJob>();
        services.RegisterScheduledTask(registration: localizeDocsJob, period: TimeSpan.FromMinutes(30), startDelay: TimeSpan.FromMinutes(2));

        // AI: embedding generation job — generates/updates float[] vectors for vector search
        var generateEmbeddingsJob = services.RegisterBackgroundJob<Services.BackgroundJobs.GenerateDocumentEmbeddingsJob>();
        services.RegisterScheduledTask(registration: generateEmbeddingsJob, period: TimeSpan.FromMinutes(30), startDelay: TimeSpan.FromMinutes(3));

        // AI: refresh embedding cache from DB into memory
        var refreshCacheJob = services.RegisterBackgroundJob<Services.BackgroundJobs.RefreshDocumentEmbeddingCacheJob>();
        services.RegisterScheduledTask(registration: refreshCacheJob, period: TimeSpan.FromHours(1), startDelay: TimeSpan.FromMinutes(4));

        // AI: cleanup stale/orphaned localization rows
        var cleanupLocalizedJob = services.RegisterBackgroundJob<Services.BackgroundJobs.CleanupLocalizedDocumentsJob>();
        services.RegisterScheduledTask(registration: cleanupLocalizedJob, period: TimeSpan.FromHours(6), startDelay: TimeSpan.FromMinutes(15));

        // AI: abstract generation — generates per-language summaries for blog posts
        var generateAbstractsJob = services.RegisterBackgroundJob<Services.BackgroundJobs.GenerateAbstractDocumentsJob>();
        services.RegisterScheduledTask(registration: generateAbstractsJob, period: TimeSpan.FromMinutes(30), startDelay: TimeSpan.FromMinutes(5));

        // AI: SEO metadata generation — generates concise search-engine meta descriptions
        var generateSeoMetadataJob = services.RegisterBackgroundJob<Services.BackgroundJobs.GenerateSeoMetadataJob>();
        services.RegisterScheduledTask(registration: generateSeoMetadataJob, period: TimeSpan.FromMinutes(30), startDelay: TimeSpan.FromMinutes(6));

        // AI: cleanup stale/orphaned abstract rows
        var cleanupAbstractsJob = services.RegisterBackgroundJob<Services.BackgroundJobs.CleanupAbstractDocumentsJob>();
        services.RegisterScheduledTask(registration: cleanupAbstractsJob, period: TimeSpan.FromHours(6), startDelay: TimeSpan.FromMinutes(20));

        var generatePostSlugsJob = services.RegisterBackgroundJob<Services.BackgroundJobs.GeneratePostSlugsJob>();
        services.RegisterScheduledTask(registration: generatePostSlugsJob, period: TimeSpan.FromMinutes(10), startDelay: TimeSpan.FromMinutes(1));
        var cleanupPostSlugAliasesJob = services.RegisterBackgroundJob<Services.BackgroundJobs.CleanupPostSlugAliasesJob>();
        services.RegisterScheduledTask(registration: cleanupPostSlugAliasesJob, period: TimeSpan.FromDays(1), startDelay: TimeSpan.FromMinutes(25));

        // Manual-only purge jobs (no schedule — trigger manually from admin UI)
        services.RegisterBackgroundJob<Services.BackgroundJobs.PurgeLocalizedDocumentsJob>();
        services.RegisterBackgroundJob<Services.BackgroundJobs.PurgeLocalizedAbstractsJob>();

        // Controllers and localization
        services.AddControllersWithViews()
            .AddNewtonsoftJson(options =>
            {
                options.SerializerSettings.DateTimeZoneHandling = DateTimeZoneHandling.Utc;
                options.SerializerSettings.ContractResolver = new DefaultContractResolver();
            })
            .AddApplicationPart(typeof(Startup).Assembly)
            .AddApplicationPart(typeof(UiStackLayoutViewModel).Assembly)
            .AddViewLocalization(LanguageViewLocationExpanderFormat.Suffix)
            .AddDataAnnotationsLocalization();

        // Add the markdown pipeline and HTML sanitizer
        var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
        services.AddSingleton(pipeline);
        services.AddSingleton(_ =>
        {
            var sanitizer = new HtmlSanitizer();
            sanitizer.AllowedTags.Add("br");
            sanitizer.AllowedAttributes.Add("class");
            sanitizer.AllowedAttributes.Add("loading");
            sanitizer.AllowedAttributes.Add("decoding");
            return sanitizer;
        });
    }

    public void Configure(WebApplication app)
    {
        app.UseExceptionHandler("/Error/Code500");
        app.UseStatusCodePagesWithReExecute("/Error/Code{0}");
        app.UseStaticFiles();
        app.UseMacroRateLimiting();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapDefaultControllerRoute();
    }
}

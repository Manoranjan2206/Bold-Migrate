using System.Net;
using BoldMigrate.Api.Health;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Engine.DeltaSync;
using BoldMigrate.Engine.ExpressionTester;
using BoldMigrate.Engine.LocalFolder;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Orchestrator;
using BoldMigrate.Engine.Transform;
using BoldMigrate.Engine.Upload;
using BoldMigrate.Engine.Validation;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Infrastructure.Data;
using BoldMigrate.Infrastructure.Staging;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace BoldMigrate.Api.Hosting;

/// <summary>What an entry point passes when it builds the host.</summary>
public sealed class BoldMigrateStartOptions
{
    public string[] Args { get; init; } = [];

    /// <summary>
    /// Non-null selects desktop mode: per-user data, staging and logs roots, because an installed
    /// build cannot write next to its own executable. Null keeps the web host and container
    /// behaviour exactly as it was (configured path, then /app/data, then AppContext.BaseDirectory).
    /// </summary>
    public MigrateAppPaths? DesktopPaths { get; init; }

    /// <summary>
    /// Per-launch session token for the desktop shell. When set, <see cref="SessionTokenMiddleware"/>
    /// is installed and the non-loopback bind guard is skipped. Null for the web host.
    /// </summary>
    public string? SessionToken { get; init; }

    /// <summary>Bind Kestrel to 127.0.0.1 on an OS-assigned port (desktop shell).</summary>
    public bool ListenOnRandomLoopbackPort { get; init; }
}

/// <summary>
/// Builds the Bold Reports Migrate host. Both entry points — the console/container host in
/// <c>Program.cs</c> and the Windows desktop shell — compose the identical service graph,
/// middleware order and SQLite schema guards through this one method (ADR-009).
/// </summary>
public static class BoldMigrateServer
{
    public static async Task<WebApplication> BuildAsync(BoldMigrateStartOptions options)
    {
        var desktop = options.DesktopPaths;

        var contentRoot = AppContext.BaseDirectory;
        var webRoot = Path.Combine(contentRoot, "wwwroot");
        if (desktop == null && !Directory.Exists(webRoot))
        {
            var devPath = Path.Combine(Directory.GetCurrentDirectory(), "src", "BoldMigrate.Api", "wwwroot");
            if (Directory.Exists(devPath))
            {
                contentRoot = Path.Combine(Directory.GetCurrentDirectory(), "src", "BoldMigrate.Api");
                webRoot = devPath;
            }
            else if (Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot")))
            {
                contentRoot = Directory.GetCurrentDirectory();
                webRoot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
            }
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = options.Args,
            ContentRootPath = contentRoot,
            WebRootPath = webRoot
        });

        if (options.ListenOnRandomLoopbackPort)
        {
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        }

        // Configuration
        // The product is "Bold Reports Migrate" and its section is BoldReportsMigrate. The former
        // BoldMigrate section is still read first so that an existing appsettings.json or an existing set
        // of BoldMigrate__* environment variables keeps working; binding the new section second means a
        // key present in both wins under the new name.
        var logsPath = desktop?.LogsRoot
            ?? builder.Configuration[$"{MigrationSettings.SectionName}:LogsPath"]
            ?? builder.Configuration[$"{MigrationSettings.LegacySectionName}:LogsPath"]
            ?? Path.Combine(AppContext.BaseDirectory, "logs");
        builder.Logging.AddProvider(new BoldMigrate.Api.Logging.FileLoggerProvider(logsPath));

        var settings = new MigrationSettings();
        builder.Configuration.GetSection(MigrationSettings.LegacySectionName).Bind(settings);
        builder.Configuration.GetSection(MigrationSettings.SectionName).Bind(settings);

        // Desktop paths are applied before the persisted settings are read, so settings.json is
        // looked up in the per-user data folder. Neither DatabasePath nor StagingRootPath is part of
        // the persisted set, so this is not overwritten below.
        if (desktop != null)
        {
            desktop.EnsureCreated();
            settings.DatabasePath = Path.Combine(desktop.DataRoot, "boldmigrate.db");
            settings.StagingRootPath = desktop.StagingRoot;
        }

        BoldMigrate.Api.Controllers.SettingsController.LoadPersistedSettings(settings);
        settings.ValidateAndNormalize();
        builder.Services.AddSingleton(settings);

        // Share the operator's source-host allowlist with the static adapter factory so every
        // server-side request to a user-supplied URL is guarded before a socket is opened.
        BoldMigrate.Infrastructure.SourceAdapters.SourceAdapterFactory.AllowedHosts = settings.AllowedSourceHosts;

        // Database (SQLite) — prefer configured path or container /app/data volume
        var dataDir = BoldMigrate.Api.Controllers.SettingsController.ResolveDataDirectory(settings);
        Directory.CreateDirectory(dataDir);
        var dbPath = !string.IsNullOrWhiteSpace(settings.DatabasePath)
            ? settings.DatabasePath!
            : Path.Combine(dataDir, "boldmigrate.db");
        builder.Services.AddDbContext<MigrationDbContext>(options =>
        {
            options.UseSqlite($"Data Source={dbPath}");
        });

        // Infrastructure services
        builder.Services.AddScoped<IMigrationStore, MigrationStoreRepository>();
        builder.Services.AddSingleton<IStagingStore>(new FileSystemStagingStore(settings.StagingRootPath));
        builder.Services.AddSingleton<ICredentialStore>(_ => new InMemoryCredentialStore(dataDir));
        builder.Services.AddSingleton<BoldMigrate.Engine.Preview.IRenderLogStore, BoldMigrate.Engine.Preview.InMemoryRenderLogStore>();
        builder.Services.AddMemoryCache();

        // Logging & Rules
        builder.Services.AddSingleton<CompatibilityRulesLoader>(sp =>
        {
            return new CompatibilityRulesLoader(null, settings);
        });
        builder.Services.AddScoped<MigrationLogger>(sp =>
        {
            var store = sp.GetRequiredService<IMigrationStore>();
            var logger = sp.GetRequiredService<ILogger<MigrationLogger>>();
            var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
            return new MigrationLogger(logger, store, scopeFactory);
        });

        // Engine services
        builder.Services.AddScoped<TransformEngine>();
        builder.Services.AddScoped<UploadLayer>();
        builder.Services.AddScoped<BoldMigrate.Core.Interfaces.IStagedReportRenderer, BoldMigrate.Api.Preview.StagedReportRenderer>();
        builder.Services.AddScoped<ValidationEngine>();
        builder.Services.AddScoped<RenderValidationEngine>();

        // Desktop shell only: let the render validator's browser past the session gate. Playwright
        // opens each report in a fresh context with no cookies, so without this every request it
        // makes to this host is refused and every report times out as "the viewer never began
        // rendering". Registered only in desktop mode, so the web host is unchanged.
        if (!string.IsNullOrWhiteSpace(options.SessionToken))
        {
            builder.Services.AddSingleton(new LoopbackSessionCookie(
                SessionTokenMiddleware.CookieName,
                options.SessionToken!));
        }

        // Support requests: a redacted bundle, mailed by SMTP. The account lives in the credential vault.
        builder.Services.AddSingleton(new BoldMigrate.Engine.Support.SupportLogLocation(logsPath));
        builder.Services.AddSingleton<BoldMigrate.Engine.Support.ISupportMailSender, BoldMigrate.Engine.Support.SmtpSupportMailSender>();
        builder.Services.AddSingleton<BoldMigrate.Engine.Support.SupportMailService>();
        builder.Services.AddSingleton<BoldMigrate.Engine.Support.ISupportMailClientLauncher, BoldMigrate.Engine.Support.WindowsMailClientLauncher>();
        builder.Services.AddSingleton<BoldMigrate.Engine.Support.SupportMailClientService>();
        builder.Services.AddScoped<BoldMigrate.Engine.Support.SupportBundleBuilder>();

        builder.Services.AddScoped<DeltaSyncEngine>();
        builder.Services.AddScoped<BoldMigrate.Api.Preview.StagedReportSession>();
        builder.Services.AddScoped<LocalFolderMigrationService>();
        builder.Services.AddSingleton<ExpressionTesterEngine>();

        // Worker discovery.
        //
        // The default locators walk up to seven ancestor directories looking for repository build
        // output, which is what makes `dotnet run` from a checkout find workers nobody deployed.
        // An installed desktop app must not do that: whether the Crystal add-on is present would
        // otherwise depend on whether the install path happens to sit under a source tree, and the
        // console would offer Crystal on one machine and hide it on another for no visible reason.
        // In desktop mode discovery is therefore pinned to the install directory, with the
        // documented environment variables still honoured as an operator escape hatch.
        if (desktop != null)
        {
            var crystalDir = Environment.GetEnvironmentVariable(CrystalWorkerLocator.WorkerDirEnvVar);
            if (string.IsNullOrWhiteSpace(crystalDir))
            {
                crystalDir = Path.Combine(AppContext.BaseDirectory, "crystal-worker");
            }

            var officeDir = Environment.GetEnvironmentVariable(OfficeWorkerLocator.WorkerDirEnvVar);
            if (string.IsNullOrWhiteSpace(officeDir))
            {
                officeDir = Path.Combine(AppContext.BaseDirectory, "office-workers");
            }

            builder.Services.AddSingleton(new CrystalWorkerLocator(crystalDir));
            builder.Services.AddSingleton(new OfficeWorkerLocator(officeDir));
        }
        else
        {
            builder.Services.AddSingleton<CrystalWorkerLocator>();
            builder.Services.AddSingleton<OfficeWorkerLocator>();
        }

        builder.Services.AddSingleton<ICrystalRuntimeDetector, SystemCrystalRuntimeDetector>();
        builder.Services.AddSingleton<ICrystalPreflightService, CrystalPreflightService>();
        builder.Services.AddSingleton<ICrystalWorkerClient, CrystalWorkerClient>();
        builder.Services.AddScoped<ICrystalConversionService, CrystalConversionService>();
        builder.Services.AddSingleton<CrystalExportService>();
        builder.Services.AddSingleton<IOfficeWorkerClient, OfficeWorkerClient>();
        builder.Services.AddScoped<IOfficeConversionService, OfficeConversionService>();

        // AI visual review. A named client so the provider timeout is enforced by the request's own
        // linked token rather than by HttpClient, which would surface as a bare TaskCanceledException.
        builder.Services.AddHttpClient(BoldMigrate.Engine.Ai.AiProviderFactory.HttpClientName, client =>
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BoldMigrate/1.0");
        });
        // Singleton so the five-minute scan cache — and any apiKeyHelper command behind it — is paid for
        // once per process rather than once per request.
        builder.Services.AddSingleton<BoldMigrate.Engine.Ai.LocalClaudeKeyLocator>(sp =>
            new BoldMigrate.Engine.Ai.LocalClaudeKeyLocator(
                sp.GetService<ILogger<BoldMigrate.Engine.Ai.LocalClaudeKeyLocator>>()));
        builder.Services.AddScoped<BoldMigrate.Engine.Ai.IRdlVerificationGate, BoldMigrate.Api.Preview.BoldRdlVerificationGate>();
        builder.Services.AddScoped<BoldMigrate.Engine.Ai.AiProviderFactory>();
        builder.Services.AddScoped<BoldMigrate.Engine.Ai.AiVisualValidator>();
        builder.Services.AddScoped<BoldMigrate.Engine.Ai.AiRdlRestructurer>();

        // Orchestrator (Single instance hosted background service)
        builder.Services.AddSingleton<MigrationOrchestrator>();
        builder.Services.AddSingleton<IMigrationOrchestrator>(sp => sp.GetRequiredService<MigrationOrchestrator>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<MigrationOrchestrator>());

        // Health checks
        builder.Services.AddHealthChecks()
            .AddCheck<MigrationHealthChecks>("boldmigrate");

        // The console ships ~900 KB of uncompressed HTML/CSS/JS. On loopback that is free; over the
        // VPN or RDP session an operator actually uses to reach a migration host it is seconds per
        // load. EnableForHttps is deliberately left at its default of false: the CSRF cookie is
        // reflected in a request header, which is exactly the shape BREACH attacks, and compressing
        // a plaintext local response costs nothing in confidentiality.
        builder.Services.AddResponseCompression(options =>
        {
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
            [
                "application/json",
                "image/svg+xml",
                "text/csv"
            ]);
        });

        // Controllers & CORS
        //
        // AddApplicationPart is load-bearing for the desktop shell. MVC discovers controllers from
        // the entry assembly and its dependency closure; in the shell the entry assembly is
        // BoldReportsMigrate.exe (WPF) and the controllers live here in BoldMigrate.dll, which is
        // merely referenced. Without the explicit part, MVC finds no controllers at all and every
        // /api/* request falls through to MapFallbackToFile — answering 200 with index.html, so the
        // console loads, looks healthy, and nothing works. Naming the part is harmless for the web
        // host, where this assembly is already the entry assembly.
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(BoldMigrateServer).Assembly)
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
            });

        builder.Services.AddCors(options =>
        {
            options.AddPolicy("BoldMigrateCors", p =>
            {
                if (settings.AllowedOrigins is { Length: > 0 })
                {
                    p.WithOrigins(settings.AllowedOrigins)
                     .AllowAnyMethod()
                     .AllowAnyHeader()
                     .AllowCredentials();
                }
            });
        });

        var app = builder.Build();

        await EnsureSchemaAsync(app);
        RegisterDataExtensions();

        app.UseCors("BoldMigrateCors");

        // Desktop shell only: refuse every request that does not carry the per-launch token.
        // Installed before the static-file pipeline so the console itself is gated too.
        if (!string.IsNullOrWhiteSpace(options.SessionToken))
        {
            app.UseMiddleware<SessionTokenMiddleware>(options.SessionToken!);
        }

        app.UseMiddleware<SecurityMiddleware>();

        app.UseResponseCompression();

        // Serve frontend from wwwroot (pure HTML + JavaScript + CSS design tokens).
        //
        // Static assets carried an ETag and nothing else, so every one of the ~23 first-party files
        // was revalidated on every load. Asset URLs are versioned (`/js/app.js?v=8.2`), so a long
        // max-age is safe in a deployed build: bumping the version changes the URL. Documents are
        // always revalidated, or an operator keeps yesterday's console after an upgrade. In
        // Development nothing is cached, so an edited file shows up on reload.
        var isDevelopment = app.Environment.IsDevelopment();
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = ctx =>
            {
                var isDocument = ctx.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
                ctx.Context.Response.GetTypedHeaders().CacheControl = isDevelopment || isDocument
                    ? new CacheControlHeaderValue { NoCache = true, MustRevalidate = true }
                    : new CacheControlHeaderValue { Public = true, MaxAge = TimeSpan.FromDays(7) };
            }
        });

        // URL Compatibility Shim middleware (redirects SSRS /ReportServer requests)
        app.UseMiddleware<UrlShimMiddleware>();

        app.UseRouting();

        // Health check endpoint
        app.MapHealthChecks("/health");

        // API Controllers
        app.MapControllers();

        // A route that does not exist under /api is a 404, not the console. Without this the SPA
        // fallback answered every mistyped, removed or not-yet-deployed API route with 200 and a
        // page of HTML, so an integration client, a monitor or a script could not tell "this
        // endpoint is gone" from "this call succeeded" — and the controller-discovery failure the
        // comment on AddApplicationPart describes would stay silent instead of being obvious.
        app.MapFallback("/api/{**rest}", (HttpContext context) => Results.Json(
            new { message = $"No API endpoint matches {context.Request.Method} {context.Request.Path}." },
            statusCode: StatusCodes.Status404NotFound));

        // Single service fallback: any other unmapped GET request loads index.html
        app.MapFallbackToFile("index.html");

        // The desktop shell authenticates every request with its own per-launch token, so the
        // tokenless-bind guard below does not apply to it.
        if (string.IsNullOrWhiteSpace(options.SessionToken))
        {
            RegisterBindGuard(app, settings);
        }

        return app;
    }

    /// <summary>
    /// Starts the host and returns the loopback address Kestrel bound to. Used by the desktop shell,
    /// which needs the OS-assigned port before it can navigate the embedded browser.
    /// </summary>
    public static async Task<Uri> StartAndResolveAddressAsync(WebApplication app, CancellationToken ct = default)
    {
        await app.StartAsync(ct).ConfigureAwait(false);

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();

        return new Uri(address.EndsWith('/') ? address : address + "/");
    }

    // Bold Reports data extensions for the Step 4 local viewer/designer. SQL Server is built in;
    // these let previews, and designer data-source changes, run against every other provider.
    private static void RegisterDataExtensions()
    {
        BoldReports.Web.ReportConfig.DefaultSettings = new BoldReports.Web.ReportSettings().RegisterExtensions(new List<string>
        {
            "BoldReports.Data.AWSSecretsManager",
            "BoldReports.Data.Csv",
            "BoldReports.Data.ElasticSearch",
            "BoldReports.Data.Excel",
            "BoldReports.Data.GoogleBigQuery",
            "BoldReports.Data.MongoDB",
            "BoldReports.Data.MySQL",
            "BoldReports.Data.Oracle",
            "BoldReports.Data.PostgreSQL",
            "BoldReports.Data.Snowflake",
            "BoldReports.Data.SSAS",
            "BoldReports.Data.WebData"
        });
    }

    // Auto-migrate / ensure database created
    private static async Task EnsureSchemaAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<MigrationDbContext>();
        db.Database.EnsureCreated();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;");

        // EnsureCreated does not alter an existing schema. ValidationResults gained nullable
        // page-count columns and VisualSimilarity became nullable, so a database created before
        // that change is rebuilt here. Validation results are derived data — re-running validation
        // reproduces them — so recreating the table is safe.
        try
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();

            // The table is stale if VisualSimilarity is still NOT NULL, or if the page-count
            // columns are missing. SQLite cannot relax a NOT NULL constraint in place, so the
            // table is recreated.
            var needsRebuild = false;
            using (var probe = conn.CreateCommand())
            {
                probe.CommandText =
                    "SELECT COUNT(*) FROM pragma_table_info('ValidationResults') " +
                    "WHERE (name = 'VisualSimilarity' AND [notnull] = 1) " +
                    "   OR (name = 'VisualSimilarity' AND 0 = (SELECT COUNT(*) FROM pragma_table_info('ValidationResults') WHERE name = 'RenderSummary'));";
                needsRebuild = Convert.ToInt64(await probe.ExecuteScalarAsync() ?? 0L) > 0;
            }

            if (needsRebuild)
            {
                app.Logger.LogWarning(
                    "Rebuilding ValidationResults for the updated schema. Previous validation scores are "
                    + "discarded; re-run validation to regenerate them.");

                await db.Database.ExecuteSqlRawAsync("DROP TABLE ValidationResults;");
                await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE ValidationResults (
                    Id TEXT NOT NULL CONSTRAINT PK_ValidationResults PRIMARY KEY,
                    ReportId TEXT NOT NULL,
                    DataAccuracy TEXT NOT NULL,
                    VisualSimilarity TEXT NULL,
                    RowsSource INTEGER NOT NULL,
                    RowsDestination INTEGER NOT NULL,
                    LayoutShifts INTEGER NOT NULL,
                    SourcePageCount INTEGER NULL,
                    DestinationPageCount INTEGER NULL,
                    RenderSummary TEXT NULL,
                    ParameterSetHash TEXT NOT NULL,
                    RunUtc TEXT NOT NULL
                );");
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE INDEX IX_ValidationResults_ReportId ON ValidationResults (ReportId);");
            }
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Could not bring the ValidationResults schema up to date.");
        }

        // Earlier builds re-inserted every discovered item each time discovery ran. Keep the first
        // row per (run, type, source path) and drop the repeats with their dependent rows.
        try
        {
            const string dupes =
                "SELECT Id FROM CatalogItems WHERE rowid NOT IN " +
                "(SELECT MIN(rowid) FROM CatalogItems GROUP BY RunId, ItemType, SourcePath)";
            await db.Database.ExecuteSqlRawAsync($"DELETE FROM ValidationResults WHERE ReportId IN ({dupes});");
            await db.Database.ExecuteSqlRawAsync($"DELETE FROM ReportRecords WHERE CatalogItemId IN ({dupes});");
            var removed = await db.Database.ExecuteSqlRawAsync($"DELETE FROM CatalogItems WHERE Id IN ({dupes});");
            if (removed > 0)
                app.Logger.LogWarning("Removed {Count} duplicate catalog items left by repeated discovery.", removed);
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Could not remove duplicate catalog items.");
        }

        // Additive schema upgrades for existing SQLite databases (EnsureCreated is a no-op when
        // boldmigrate.db already exists). All columns added below are nullable or defaulted so
        // existing SSRS run data is preserved without loss.
        try
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();

            static async Task EnsureColumnsAsync(
                System.Data.Common.DbConnection connection,
                string tableName,
                IEnumerable<(string Name, string Definition)> columns)
            {
                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var probe = connection.CreateCommand())
                {
                    probe.CommandText = $"SELECT name FROM pragma_table_info('{tableName}');";
                    using var reader = await probe.ExecuteReaderAsync();
                    while (await reader.ReadAsync()) existing.Add(reader.GetString(0));
                }

                foreach (var (name, def) in columns)
                {
                    if (!existing.Contains(name))
                    {
                        using var alter = connection.CreateCommand();
                        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {name} {def};";
                        await alter.ExecuteNonQueryAsync();
                    }
                }
            }

            await EnsureColumnsAsync(conn, "MigrationRuns",
            [
                ("SourceKind", "TEXT NOT NULL DEFAULT 'SsrsRest'"),
                ("SourceFolderPath", "TEXT NULL"),
                ("ConversionPhaseSummary", "TEXT NULL")
            ]);

            await EnsureColumnsAsync(conn, "CatalogItems",
            [
                ("SourceFormat", "TEXT NOT NULL DEFAULT 'Rdl'"),
                ("SourceContentHash", "TEXT NULL"),
                ("ConvertedRelativePath", "TEXT NULL")
            ]);

            await EnsureColumnsAsync(conn, "ReportRecords",
            [
                ("LocalEditUtc", "TEXT NULL"),
                ("LocalEditPendingUpload", "INTEGER NOT NULL DEFAULT 0"),
                ("FeatureTags", "TEXT NULL"),
                ("ConversionOutcome", "TEXT NULL"),
                ("ConversionVerdict", "TEXT NULL"),
                ("ConversionRate", "REAL NULL"),
                ("MappingRate", "REAL NULL"),
                ("ExpressionRate", "REAL NULL"),
                ("DesignRate", "REAL NULL"),
                ("PreviewRate", "REAL NULL"),
                ("ConversionSummary", "TEXT NULL"),
                ("ConversionDurationMs", "INTEGER NULL"),
                ("FidelityMapped", "INTEGER NOT NULL DEFAULT 0"),
                ("FidelityApproximated", "INTEGER NOT NULL DEFAULT 0"),
                ("FidelityNoEquivalent", "INTEGER NOT NULL DEFAULT 0"),
                ("FidelityUnmapped", "INTEGER NOT NULL DEFAULT 0"),
                ("FidelityNotApplicable", "INTEGER NOT NULL DEFAULT 0")
            ]);

            await EnsureColumnsAsync(conn, "ValidationResults",
            [
                ("RenderStatus", "TEXT NULL"),
                ("RenderDurationMs", "INTEGER NULL"),
                ("ScreenshotRelativePath", "TEXT NULL"),
                ("ErrorMessage", "TEXT NULL")
            ]);

            await db.Database.ExecuteSqlRawAsync(@"
            CREATE TABLE IF NOT EXISTS FidelityFindings (
                Id TEXT NOT NULL CONSTRAINT PK_FidelityFindings PRIMARY KEY,
                RunId TEXT NOT NULL,
                CatalogItemId TEXT NOT NULL,
                Path TEXT NOT NULL,
                Construct TEXT NOT NULL,
                Status TEXT NOT NULL,
                Detail TEXT NULL,
                ArticleUrl TEXT NULL,
                SourceExcerpt TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_FidelityFindings_RunId_CatalogItemId ON FidelityFindings (RunId, CatalogItemId);
            CREATE INDEX IF NOT EXISTS IX_FidelityFindings_Construct_Status ON FidelityFindings (Construct, Status);

            CREATE TABLE IF NOT EXISTS ConversionArtifacts (
                Id TEXT NOT NULL CONSTRAINT PK_ConversionArtifacts PRIMARY KEY,
                RunId TEXT NOT NULL,
                CatalogItemId TEXT NOT NULL,
                Kind TEXT NOT NULL,
                RelativePath TEXT NOT NULL,
                SizeBytes INTEGER NOT NULL,
                CreatedUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ConversionArtifacts_RunId_CatalogItemId ON ConversionArtifacts (RunId, CatalogItemId);

            CREATE TABLE IF NOT EXISTS AiVisualVerdicts (
                Id TEXT NOT NULL CONSTRAINT PK_AiVisualVerdicts PRIMARY KEY,
                RunId TEXT NOT NULL,
                CatalogItemId TEXT NOT NULL,
                ProviderId TEXT NOT NULL,
                Model TEXT NOT NULL,
                Verdict TEXT NOT NULL,
                Confidence REAL NOT NULL,
                SimilarityScore REAL NOT NULL,
                LayoutOnly INTEGER NOT NULL,
                Summary TEXT NOT NULL,
                RecommendedAction TEXT NOT NULL,
                DifferencesJson TEXT NOT NULL,
                DeterministicScore TEXT NULL,
                DeterministicDrift INTEGER NULL,
                InputTokens INTEGER NULL,
                OutputTokens INTEGER NULL,
                DurationMs INTEGER NOT NULL,
                Status TEXT NOT NULL,
                ErrorCode TEXT NULL,
                ErrorMessage TEXT NULL,
                CreatedUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_AiVisualVerdicts_RunId_CatalogItemId ON AiVisualVerdicts (RunId, CatalogItemId);

            CREATE TABLE IF NOT EXISTS UrlMappings (
                Id TEXT NOT NULL CONSTRAINT PK_UrlMappings PRIMARY KEY,
                RunId TEXT NOT NULL,
                SourcePath TEXT NOT NULL,
                DestinationItemId TEXT NOT NULL,
                DestinationUrl TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_UrlMappings_RunId_SourcePath ON UrlMappings (RunId, SourcePath);
            CREATE INDEX IF NOT EXISTS IX_UrlMappings_SourcePath ON UrlMappings (SourcePath);");

            // The similarity breakdown and missing-data inventory came after the table did. Nullable,
            // so a verdict recorded before them reads back as "not measured" rather than as zero.
            await EnsureColumnsAsync(conn, "AiVisualVerdicts",
            [
                ("LayoutSimilarity", "REAL NULL"),
                ("ContentSimilarity", "REAL NULL"),
                ("SourceDataPoints", "INTEGER NULL"),
                ("MatchedDataPoints", "INTEGER NULL"),
                ("DataComplete", "INTEGER NULL"),
                ("MissingDataJson", "TEXT NULL")
            ]);
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Could not bring the SQLite schema up to date.");
        }
    }

    // Secure-by-default bind guard. Bold Reports Migrate has no login UI: every /api/* route is open unless
    // BoldReportsMigrate:ApiAccessToken is set. Binding a tokenless instance to a non-loopback address would
    // hand anyone on the network the ability to read staged RDL, drive migrations and bulk-delete
    // reports on the destination server, so refuse to start instead.
    private static void RegisterBindGuard(WebApplication app, MigrationSettings settings)
    {
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            if (!string.IsNullOrWhiteSpace(settings.ApiAccessToken)) return;

            var addresses = app.Services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses;
            if (addresses == null) return;

            var exposed = addresses
                .Select(a => Uri.TryCreate(a, UriKind.Absolute, out var u) ? u.Host : null)
                .Where(h => !string.IsNullOrWhiteSpace(h))
                .Where(h => !(h!.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                              || h == "127.0.0.1"
                              || h == "::1"
                              || h == "[::1]"))
                .ToList();

            if (exposed.Count == 0) return;

            // In a container the bind is 0.0.0.0 by design; docker-compose publishes it on loopback only.
            var inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true"
                              || File.Exists("/.dockerenv");

            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("BoldMigrate.Startup");
            var detail = string.Join(", ", exposed);

            // In a container the bind is 0.0.0.0 by design and the app cannot see how the host published
            // the port, so it cannot tell "compose published this on 127.0.0.1" from "docker run -p 8080:8080
            // handed the whole network unauthenticated control". That judgement has to be declared by whoever
            // runs it: the shipped docker-compose.yml sets this, a careless -p does not.
            if (inContainer)
            {
                var acknowledged = string.Equals(
                    Environment.GetEnvironmentVariable("BOLDMIGRATE_ALLOW_UNAUTHENTICATED_CONTAINER"),
                    "true", StringComparison.OrdinalIgnoreCase);

                if (acknowledged)
                {
                    logger.LogWarning(
                        "Bold Reports Migrate is listening on non-loopback address(es) [{Addresses}] with no BoldReportsMigrate:ApiAccessToken set, " +
                        "and BOLDMIGRATE_ALLOW_UNAUTHENTICATED_CONTAINER=true. The published port MUST be bound to 127.0.0.1 " +
                        "or sit behind an authenticating proxy; anyone who can reach it has full control of this migration host.", detail);
                    return;
                }

                logger.LogCritical(
                    "Refusing to run: Bold Reports Migrate is listening on non-loopback address(es) [{Addresses}] in a container " +
                    "with no BoldReportsMigrate:ApiAccessToken set. Set BoldReportsMigrate__ApiAccessToken, or — if the port is published " +
                    "to 127.0.0.1 only — set BOLDMIGRATE_ALLOW_UNAUTHENTICATED_CONTAINER=true to declare that.", detail);
                app.Lifetime.StopApplication();
                return;
            }

            logger.LogCritical(
                "Refusing to run: Bold Reports Migrate is bound to non-loopback address(es) [{Addresses}] with no BoldReportsMigrate:ApiAccessToken set. " +
                "Set BoldReportsMigrate__ApiAccessToken, or bind to localhost.", detail);
            app.Lifetime.StopApplication();
        });
    }
}

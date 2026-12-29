using Serilog;

namespace AppExpenseTrackerApi
{
    public class Program
    {
        public static void Main(string[] args)
        {
            Serilog.Debugging.SelfLog.Enable(msg => Console.WriteLine(msg));
            var configuration = new ConfigurationBuilder()
                                   .SetBasePath(AppContext.BaseDirectory)
                                   .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                                   .AddEnvironmentVariables()
                                   .Build();
            var connectionString = configuration.GetConnectionString("DefaultConnection");

            #region Serilog Configuration

            var requestLogColumns = new ColumnOptions();
            requestLogColumns.Store.Remove(StandardColumn.TimeStamp);
            requestLogColumns.Store.Remove(StandardColumn.MessageTemplate);
            requestLogColumns.Store.Remove(StandardColumn.Properties);
            requestLogColumns.Store.Remove(StandardColumn.Exception);
            requestLogColumns.AdditionalColumns = new List<SqlColumn>
            {
                new SqlColumn("UserId", SqlDbType.NVarChar) { DataLength = 50, AllowNull = true },
                new SqlColumn("RoomId", SqlDbType.Int) { AllowNull = true },
                new SqlColumn("RequestUrl", SqlDbType.NVarChar) { DataLength = 500, AllowNull = true },
                new SqlColumn("StatusCode", SqlDbType.Int) { AllowNull = true },
                new SqlColumn("RequestData", SqlDbType.NVarChar) { DataLength = -1, AllowNull = true },
                new SqlColumn("ResponseData", SqlDbType.NVarChar) { DataLength = -1, AllowNull = true },
                new SqlColumn("TimeTakenMs", SqlDbType.Float) { AllowNull = true }
            };

            var errorLogColumns = new ColumnOptions();
            errorLogColumns.Store.Remove(StandardColumn.TimeStamp);
            errorLogColumns.Store.Remove(StandardColumn.MessageTemplate);
            errorLogColumns.Store.Remove(StandardColumn.Properties);
            errorLogColumns.AdditionalColumns = new List<SqlColumn>
            {
               new SqlColumn("UserId", SqlDbType.NVarChar) { DataLength = 50, AllowNull = true },
               new SqlColumn("RoomId", SqlDbType.Int) { AllowNull = true },
               new SqlColumn("RequestUrl", SqlDbType.NVarChar) { DataLength = 500, AllowNull = true },
               new SqlColumn("StatusCode", SqlDbType.Int) { AllowNull = true }
            };

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .MinimumLevel.Override("System", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .WriteTo.Console()
                .WriteTo.Logger(lc => lc
                    .Filter.ByIncludingOnly(e => e.Level == LogEventLevel.Information || e.Level == LogEventLevel.Warning)
                    .WriteTo.MSSqlServer(connectionString, sinkOptions: new MSSqlServerSinkOptions { TableName = "RequestLogs", AutoCreateSqlTable = true }, columnOptions: requestLogColumns))
                .WriteTo.Logger(lc => lc
                    .Filter.ByIncludingOnly(e => e.Level == LogEventLevel.Error || e.Level == LogEventLevel.Fatal)
                    .WriteTo.MSSqlServer(connectionString, sinkOptions: new MSSqlServerSinkOptions { TableName = "ErrorLog", AutoCreateSqlTable = true }, columnOptions: errorLogColumns))
                .CreateLogger();

            #endregion

            try
            {
                Log.Information("Starting ExpenseTracker API...");

                var builder = WebApplication.CreateBuilder(args);
                builder.Host.UseSerilog();

                builder.Services.AddControllers();
                builder.Services.AddHttpContextAccessor();
                builder.Services.AddEndpointsApiExplorer();

                builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
                {
                    options.ForwardedHeaders =
                        Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor |
                        Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
                    options.KnownNetworks.Clear();
                    options.KnownProxies.Clear();
                });

                builder.Services.AddResponseCompression(options =>
                {
                    options.EnableForHttps = true;
                    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
                    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
                    options.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes
                        .Concat(new[] { "application/json" });
                });
                builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(options =>
                {
                    options.Level = System.IO.Compression.CompressionLevel.Fastest;
                });
                builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(options =>
                {
                    options.Level = System.IO.Compression.CompressionLevel.Fastest;
                });

                builder.Services.AddRateLimiter(options =>
                {
                    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                    options.OnRejected = async (context, token) =>
                    {
                        context.HttpContext.Response.ContentType = "application/json";
                        await context.HttpContext.Response.WriteAsJsonAsync(
                            Services.ViewModels.ApiViewModels.ApiResponse.Fail("Too many requests. Please slow down."),
                            cancellationToken: token);
                    };
                    options.GlobalLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                    {
                        var userId = httpContext.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                                     ?? httpContext.User?.FindFirst("uid")?.Value;
                        var partitionKey = !string.IsNullOrEmpty(userId)
                            ? $"user:{userId}"
                            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: partitionKey,
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                PermitLimit = 120,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                                AutoReplenishment = true
                            });
                    });
                });

                #region Database, Caching & Identity

                builder.Services.AddSingleton<Infrastructure.Data.AuditingSaveChangesInterceptor>();
                builder.Services.AddDbContextPool<AppDbContext>((sp, options) =>
                {
                    options.UseSqlServer(connectionString, sqlOptions =>
                    {
                        sqlOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                    });
                    options.AddInterceptors(sp.GetRequiredService<Infrastructure.Data.AuditingSaveChangesInterceptor>());
                }, poolSize: 128);

                builder.Services.AddDataProtection()
                    .PersistKeysToDbContext<AppDbContext>()
                    .SetApplicationName("AppExpenseTracker");

                builder.Services.AddMemoryCache();

                builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
                {
                    options.Password.RequireDigit = false;
                    options.Password.RequireLowercase = false;
                    options.Password.RequireNonAlphanumeric = false;
                    options.Password.RequireUppercase = false;
                    options.Password.RequiredLength = 6;
                })
                .AddEntityFrameworkStores<AppDbContext>()
                .AddDefaultTokenProviders();

                #endregion

                #region Dependency Injection (The Fixes)

                // 1. Repositories (Scoped)
                builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
                builder.Services.AddScoped<IRoomRepository, RoomRepository>();
                builder.Services.AddScoped<IRoomInvitationRepository, RoomInvitationRepository>();
                builder.Services.AddScoped<IExpenseRepository, ExpensesRepository>();
                builder.Services.AddScoped<IMemberRepository, MemberRepository>();
                builder.Services.AddScoped<ISettlementRepository, SettlementRepository>();
                builder.Services.AddScoped<IExpenseSummaryReportRepository, ExpenseSummaryReportRepository>();
                builder.Services.AddScoped<IPasswordResetLinkRepository, PasswordResetLinkRepository>();
                builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
                builder.Services.AddScoped<IUserDeviceRepository, UserDeviceRepository>();
                builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();

                // 2. Mappers & Math Services (Singletons - Highly Performant)
                builder.Services.AddSingleton<IRoomMapper, RoomMapper>();
                builder.Services.AddSingleton<IExpenseMapper, ExpenseMapper>();
                builder.Services.AddSingleton<ISettlementCalculatorService, SettlementCalculatorService>();

                // 3. Cache Services (Singletons)
                builder.Services.AddSingleton<IAppCacheStore, AppCacheStore>();
                builder.Services.AddSingleton<IRoomCacheService, RoomCacheService>();
                builder.Services.AddSingleton<IExpenseCacheService, ExpenseCacheService>();
                builder.Services.AddSingleton<ISettlementCacheService, SettlementCacheService>();

                // 4. Rate Limiter (Singleton for memory state)
                builder.Services.AddSingleton<IRateLimitService, RateLimitService>();

                // 5. Email Template & Validation Services (Singletons)
                builder.Services.AddSingleton<IEmailTemplateService, EmailTemplateService>();
                builder.Services.AddSingleton<IEmailValidationService, EmailValidationService>();

                // 5. Core Business Services (Scoped)
                builder.Services.AddScoped<IRoomServices, RoomService>();
                builder.Services.AddScoped<IExpenseServices, ExpenseService>();
                builder.Services.AddScoped<IMemberServices, MemberService>();
                builder.Services.AddScoped<ISettlementServices, SettlementService>();
                builder.Services.AddScoped<ITokenService, TokenService>();
                builder.Services.AddScoped<IAccountService, AccountService>();
                builder.Services.AddSingleton<ICurrentUserService, CurrentUserService>();
                builder.Services.AddScoped<IPasswordResetLinkService, PasswordResetLinkService>();
                builder.Services.AddScoped<INotificationServices, NotificationNewService>();
                builder.Services.AddScoped<NotificationService>();
                builder.Services.AddHttpClient<IAiService, AiService>(client =>
                {
                    client.BaseAddress = new Uri("https://generativelanguage.googleapis.com/");
                    client.Timeout = TimeSpan.FromSeconds(12);
                });

                // 6. Background/Notification Dispatchers (Scoped) + Bounded Background Queue (Singleton)
                builder.Services.AddSingleton<Services.Interfaces.IBackgroundWorkQueue>(_ => new Services.BackgroundJobs.BackgroundWorkQueue(1000));
                builder.Services.AddHostedService<Services.BackgroundJobs.QueuedHostedService>();
                builder.Services.AddScoped<IExpenseNotificationService, ExpenseNotificationService>();
                builder.Services.AddScoped<ISettlementNotificationService, SettlementNotificationService>();
                builder.Services.AddScoped<IExpenseReportJob, ExpenseReportJob>();

                // 7. Email & Validation
                builder.Services.AddSingleton(resolver => new SmtpEmailSender(builder.Configuration.GetSection("SmtpSettings").Get<SmtpSettings>()!));
                builder.Services.AddScoped<IEmailSender>(sp => sp.GetRequiredService<SmtpEmailSender>());
                builder.Services.AddValidatorsFromAssemblyContaining<ExpenseViewModelValidator>();

                #endregion

                #region Authentication, Swagger & CORS

                builder.Services.AddCors(options =>
                {
                    options.AddPolicy("AllowIonic", policy =>
                    {
                        policy.WithOrigins("https://localhost", "http://localhost:8100", "http://localhost:8090", "https://splitx-exp.netlify.app", "https://expense-tracker-extu.onrender.com")
                              .AllowAnyHeader()
                              .AllowAnyMethod()
                              .AllowCredentials();
                    });
                });

                builder.Services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                })
                .AddJwtBearer(options =>
                {
                    var jwtKey = builder.Configuration["Jwt:Key"]
                        ?? Environment.GetEnvironmentVariable("Jwt__Key");

                    if (string.IsNullOrWhiteSpace(jwtKey))
                    {
                        throw new InvalidOperationException("Jwt:Key configuration is missing. Set Jwt:Key or Jwt__Key.");
                    }

                    var jwtIssuer = builder.Configuration["Jwt:Issuer"]
                        ?? Environment.GetEnvironmentVariable("Jwt__Issuer")
                        ?? "AppExpenseTrackerApi";
                    var jwtAudience = builder.Configuration["Jwt:Audience"]
                        ?? Environment.GetEnvironmentVariable("Jwt__Audience")
                        ?? "AppExpenseTrackerUsers";

                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ValidIssuer = jwtIssuer,
                        ValidAudience = jwtAudience,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
                    };
                });

                builder.Services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new OpenApiInfo { Title = "ExpenseTracker API", Version = "v1" });
                    var securityScheme = new OpenApiSecurityScheme
                    {
                        Name = "Authorization",
                        Description = "Enter JWT Bearer token **only**",
                        In = ParameterLocation.Header,
                        Type = SecuritySchemeType.Http,
                        Scheme = "bearer",
                        BearerFormat = "JWT",
                        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
                    };
                    c.AddSecurityDefinition("Bearer", securityScheme);
                    c.AddSecurityRequirement(new OpenApiSecurityRequirement { { securityScheme, new string[] { } } });
                });

                #endregion

                #region External Services (Firebase & Hangfire)

                string? firebaseJson = Environment.GetEnvironmentVariable("Firebase__ServiceAccountJson");

                if (string.IsNullOrWhiteSpace(firebaseJson))
                {
                    var localKeyPath = Path.Combine(AppContext.BaseDirectory, "serviceAccountKey.json");
                    if (!File.Exists(localKeyPath))
                    {
                        localKeyPath = Path.Combine(Directory.GetCurrentDirectory(), "serviceAccountKey.json");
                    }
                    if (File.Exists(localKeyPath))
                    {
                        firebaseJson = File.ReadAllText(localKeyPath);
                    }
                }

                if (!string.IsNullOrWhiteSpace(firebaseJson))
                {
                    try
                    {
                        FirebaseApp.Create(new AppOptions
                        {
                            Credential = GoogleCredential.FromJson(firebaseJson),
                            ProjectId = "splitx-c010d"
                        });
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Failed to initialize Firebase App.");
                    }
                }
                else
                {
                    Log.Warning("Firebase credentials not found in environment or local serviceAccountKey.json.");
                }

                builder.Services.AddHangfire(configuration => configuration
                    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                    .UseSimpleAssemblyNameTypeSerializer()
                    .UseRecommendedSerializerSettings()
                    .UseSqlServerStorage(connectionString, new SqlServerStorageOptions
                    {
                        CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
                        SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
                        QueuePollInterval = TimeSpan.Zero,
                        UseRecommendedIsolationLevel = true,
                        DisableGlobalLocks = true
                    }));

                builder.Services.AddHangfireServer();

                #endregion

                try
                {
                    using var sqlConn = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
                    sqlConn.Open();
                    using var sqlCmd = sqlConn.CreateCommand();
                    sqlCmd.CommandText = @"
                        IF NOT EXISTS (
                            SELECT 1 FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS 
                            WHERE TABLE_NAME = 'Expenses' AND CONSTRAINT_TYPE = 'PRIMARY KEY'
                        )
                        BEGIN
                            ALTER TABLE [Expenses] ADD CONSTRAINT [PK_Expenses] PRIMARY KEY CLUSTERED ([ExpenseId]);
                        END

                        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Expenses_RoomId_IsDeleted_Date' AND object_id = OBJECT_ID('[Expenses]'))
                        BEGIN
                            CREATE INDEX [IX_Expenses_RoomId_IsDeleted_Date] ON [Expenses] ([RoomId], [IsDeleted], [Date]);
                        END

                        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Expenses_MemberId_Date' AND object_id = OBJECT_ID('[Expenses]'))
                        BEGIN
                            CREATE INDEX [IX_Expenses_MemberId_Date] ON [Expenses] ([MemberId], [Date]);
                        END

                        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Members_ApplicationUserId_IsDeleted' AND object_id = OBJECT_ID('[Members]'))
                        BEGIN
                            CREATE INDEX [IX_Members_ApplicationUserId_IsDeleted] ON [Members] ([ApplicationUserId], [IsDeleted]);
                        END

                        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Members_RoomId_IsDeleted' AND object_id = OBJECT_ID('[Members]'))
                        BEGIN
                            CREATE INDEX [IX_Members_RoomId_IsDeleted] ON [Members] ([RoomId], [IsDeleted]);
                        END

                        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Settlements_RoomId_SettlementForDate' AND object_id = OBJECT_ID('[Settlements]'))
                        BEGIN
                            CREATE INDEX [IX_Settlements_RoomId_SettlementForDate] ON [Settlements] ([RoomId], [SettlementForDate]);
                        END

                        IF OBJECT_ID('[RefreshTokens]', 'U') IS NULL
                        BEGIN
                            CREATE TABLE [RefreshTokens] (
                                [Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_RefreshTokens] PRIMARY KEY CLUSTERED,
                                [UserId] NVARCHAR(450) NOT NULL,
                                [TokenHash] NVARCHAR(128) NOT NULL,
                                [DeviceFingerprintHash] NVARCHAR(128) NULL,
                                [CreatedAt] DATETIME2 NOT NULL,
                                [ExpiresAt] DATETIME2 NOT NULL,
                                [RevokedAt] DATETIME2 NULL,
                                CONSTRAINT [FK_RefreshTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers]([Id]) ON DELETE CASCADE
                            );
                            CREATE UNIQUE INDEX [IX_RefreshTokens_TokenHash] ON [RefreshTokens] ([TokenHash]);
                            CREATE INDEX [IX_RefreshTokens_UserId_RevokedAt] ON [RefreshTokens] ([UserId], [RevokedAt]);
                        END

                        IF OBJECT_ID('[UserDevices]', 'U') IS NULL
                        BEGIN
                            CREATE TABLE [UserDevices] (
                                [Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_UserDevices] PRIMARY KEY CLUSTERED,
                                [UserId] NVARCHAR(450) NOT NULL,
                                [DeviceToken] NVARCHAR(512) NOT NULL,
                                [Platform] NVARCHAR(32) NOT NULL,
                                [CreatedAt] DATETIME2 NOT NULL,
                                [LastSeenAt] DATETIME2 NOT NULL,
                                CONSTRAINT [FK_UserDevices_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers]([Id]) ON DELETE CASCADE
                            );
                            CREATE UNIQUE INDEX [IX_UserDevices_DeviceToken] ON [UserDevices] ([DeviceToken]);
                            CREATE INDEX [IX_UserDevices_UserId] ON [UserDevices] ([UserId]);
                        END

                        IF COL_LENGTH('[AspNetUsers]', 'FirstName') IS NULL
                        BEGIN
                            ALTER TABLE [AspNetUsers] ADD [FirstName] NVARCHAR(50) NULL;
                        END

                        IF COL_LENGTH('[AspNetUsers]', 'LastName') IS NULL
                        BEGIN
                            ALTER TABLE [AspNetUsers] ADD [LastName] NVARCHAR(50) NULL;
                        END";
                    sqlCmd.ExecuteNonQuery();

                    using var backfillCmd = sqlConn.CreateCommand();
                    backfillCmd.CommandText = @"
                        IF OBJECT_ID('[UserDevices]', 'U') IS NOT NULL
                           AND NOT EXISTS (SELECT 1 FROM [UserDevices])
                        BEGIN
                            ;WITH DeduplicatedTokens AS (
                                SELECT
                                    LTRIM(RTRIM([DeviceToken])) AS [Token],
                                    MAX([Id]) AS [UserId],
                                    COALESCE(MAX([UpdatedDate]), DATEADD(MINUTE, 330, GETUTCDATE())) AS [SeenAt]
                                FROM [AspNetUsers]
                                WHERE [DeviceToken] IS NOT NULL
                                  AND LTRIM(RTRIM([DeviceToken])) <> ''
                                  AND ([LockoutEnd] IS NULL OR [LockoutEnd] < GETUTCDATE())
                                GROUP BY LTRIM(RTRIM([DeviceToken]))
                            )
                            INSERT INTO [UserDevices] ([UserId], [DeviceToken], [Platform], [CreatedAt], [LastSeenAt])
                            SELECT dt.[UserId], dt.[Token], 'unknown', dt.[SeenAt], dt.[SeenAt]
                            FROM DeduplicatedTokens dt
                            WHERE NOT EXISTS (
                                SELECT 1 FROM [UserDevices] ud WHERE ud.[DeviceToken] = dt.[Token]
                            );
                        END

                        IF COL_LENGTH('[AspNetUsers]', 'FirstName') IS NOT NULL
                        BEGIN
                            UPDATE [AspNetUsers]
                            SET [FirstName] = LEFT([UserName], 50)
                            WHERE [FirstName] IS NULL
                              AND [UserName] IS NOT NULL
                              AND [UserName] NOT LIKE 'deleted_%';
                        END

                        IF OBJECT_ID('[__EFMigrationsHistory]', 'U') IS NOT NULL
                           AND NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = '20261229201646_AddUserFirstLastName')
                        BEGIN
                            INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
                            VALUES ('20261229201646_AddUserFirstLastName', '8.0.19');
                        END";
                    backfillCmd.ExecuteNonQuery();
                }
                catch (Exception pkEx)
                {
                    Log.Warning(pkEx, "Startup schema/index check skipped or completed with notice.");
                }

                var app = builder.Build();

                #region Middleware Pipeline

                app.UseForwardedHeaders();

                app.UseSerilogRequestLogging(options =>
                {
                    options.GetLevel = (httpContext, elapsed, ex) =>
                    {
                        if (ex != null || httpContext.Response.StatusCode >= 500)
                            return LogEventLevel.Error;
                        if (httpContext.Response.StatusCode >= 400)
                            return LogEventLevel.Warning;
                        if (httpContext.Request.Method == "OPTIONS" ||
                            (HttpMethods.IsGet(httpContext.Request.Method) && elapsed < 500))
                            return LogEventLevel.Verbose;
                        return LogEventLevel.Information;
                    };

                    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
                    {
                        var user = httpContext.User;
                        if (user?.Identity?.IsAuthenticated == true)
                        {
                            var userId = user.Claims.FirstOrDefault(c => c.Type == "uid")?.Value ?? user.Identity.Name;
                            diagnosticContext.Set("UserId", userId);
                        }
                    };
                });

                app.UseMiddleware<ExceptionHandlingMiddleware>();

                app.UseSwagger();
                app.UseSwaggerUI(c =>
                {
                    c.SwaggerEndpoint("/swagger/v1/swagger.json", "ExpenseTracker API V1");
                    c.RoutePrefix = "swagger";
                });

                var hangfireUser = builder.Configuration["HangfireSettings:User"]
                    ?? Environment.GetEnvironmentVariable("HangfireSettings__User");
                var hangfirePass = builder.Configuration["HangfireSettings:Password"]
                    ?? Environment.GetEnvironmentVariable("HangfireSettings__Password");

                if (!string.IsNullOrWhiteSpace(hangfireUser) && !string.IsNullOrWhiteSpace(hangfirePass))
                {
                    app.UseHangfireDashboard("/hangfire", new DashboardOptions
                    {
                        Authorization = new[]
                        {
                            new BasicAuthAuthorizationFilter(new BasicAuthAuthorizationFilterOptions
                            {
                                SslRedirect = false, RequireSsl = false, LoginCaseSensitive = true,
                                Users = new [] { new BasicAuthAuthorizationUser { Login = hangfireUser, PasswordClear = hangfirePass } }
                            })
                        }
                    });
                }
                else
                {
                    Log.Warning("Hangfire dashboard disabled: HangfireSettings:User or HangfireSettings:Password is not configured.");
                }

                TimeZoneInfo indiaTimeZone = TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
                string cronExpression = "30 21 */10 * *";

                RecurringJob.AddOrUpdate<IExpenseReportJob>(
                    "monthly-expense-report",
                    job => job.ExecuteAsync(CancellationToken.None),
                    cronExpression,
                    new RecurringJobOptions { TimeZone = indiaTimeZone }
                );

                app.UseHttpsRedirection();
                app.UseResponseCompression();
                app.UseDefaultFiles();
                app.UseStaticFiles();
                app.UseRouting();
                app.UseCors("AllowIonic");

                app.UseAuthentication();
                app.UseMiddleware<DeviceBindingMiddleware>();
                app.UseRateLimiter();
                app.UseAuthorization();
                app.UseMiddleware<LogEnrichmentMiddleware>();
                app.MapControllers();

                app.Run();

                #endregion
            }
            catch (Exception ex) when (ex is not HostAbortedException)
            {
                Log.Fatal(ex, "Host terminated unexpectedly");
            }
            finally
            {
                Log.CloseAndFlush();
            }
        }
    }
}
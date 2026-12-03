
using System.Threading.RateLimiting;
using ExamPro.Api.Data;
using ExamPro.Api.Services;
using Microsoft.EntityFrameworkCore;

// "reset-admin" runs the offline administrator password reset instead of the web server.
// Its arguments are not passed to the host configuration.
var resetAdmin = AdminAccountTool.IsRequested(args);
var builder = WebApplication.CreateBuilder(resetAdmin ? Array.Empty<string>() : args);

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();

// Swagger (no authentication: every endpoint can be called directly)
builder.Services.AddSwaggerGen();

builder.Services.AddHttpContextAccessor();

var connectionString = builder.Configuration.GetConnectionString("ExamPro")
    ?? throw new InvalidOperationException(
        "Connection string 'ExamPro' is missing from appsettings.json.");

builder.Services.AddDbContext<ExamDbContext>(options =>
    options.UseSqlServer(connectionString));

builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<ImportService>();
builder.Services.Configure<RollNumberQuestionRuleOptions>(builder.Configuration.GetSection(RollNumberQuestionRuleOptions.Section));
builder.Services.AddSingleton<RollNumberQuestionRule>();
builder.Services.AddHostedService<ExpiredSessionFinalizer>();

// Rate limiting
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1)
            }));

    options.AddPolicy("public", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1)
            }));
});

// CORS
builder.Services.AddCors(options =>
    options.AddPolicy("LabClients", policy =>
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod()));

var app = builder.Build();

// Database initialization
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider
        .GetRequiredService<ILoggerFactory>()
        .CreateLogger("Database");

    try
    {
        var db = scope.ServiceProvider.GetRequiredService<ExamDbContext>();

        logger.LogInformation("Checking database connection...");

        await DatabaseInitializer.InitializeAsync(db, logger);

        // Report the roll-number question rule at startup so a misconfiguration is visible immediately.
        var rule = scope.ServiceProvider.GetRequiredService<RollNumberQuestionRule>();
        if (rule.IsActive)
        {
            int poolSize = await rule.RestrictedPool(db).CountAsync();
            logger.Log(poolSize == 0 ? LogLevel.Warning : LogLevel.Information,
                "Roll-number rule: students whose roll number starts with {Prefix} get {Pool} questions only " +
                "(subject {Subject}, {Categories} categories, {Count} active questions).",
                rule.RollPrefix, rule.PoolName, rule.Subject, rule.Categories.Count, poolSize);
        }

        logger.LogInformation("Database connection successful.");

        if (resetAdmin)
        {
            Environment.ExitCode = await AdminAccountTool.RunAsync(args, db, logger);
            return;
        }
    }
    catch (Exception ex)
    {
        logger.LogCritical(
            ex,
            "DATABASE ERROR: the API cannot start until the database is reachable and up to date.");

        throw;
    }
}

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment() ||
    app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("LabClients");
app.UseRateLimiter();

app.MapControllers();

app.MapGet("/", () => Results.Ok(new
{
    success = true,
    message = "ExamCore Central Server is online and responding.",
    serverTimeUtc = DateTime.UtcNow
}));

try
{
    app.Run();
}
catch (IOException ex) when (ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase) ||
                             ex.InnerException is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse })
{
    // Usually a second copy of the API (e.g. one started from a terminal and one from Visual Studio).
    // The host has already stopped its loggers at this point, so write to the console directly.
    Console.Error.WriteLine();
    Console.Error.WriteLine($"ExamCore API cannot start: {ex.Message}");
    Console.Error.WriteLine("Another ExamCore API (or another program) is already using this port.");
    Console.Error.WriteLine("Stop the other instance (close its window or press Ctrl+C there), or change \"applicationUrl\"");
    Console.Error.WriteLine("in ExamPro.Api/Properties/launchSettings.json, then start the API again.");
    Environment.ExitCode = 1;
}

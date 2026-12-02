
using System.Threading.RateLimiting;
using ExamPro.Api.Data;
using ExamPro.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

// "reset-admin" runs the offline administrator password reset instead of the web server.
// Its arguments are not passed to the host configuration.
var resetAdmin = AdminAccountTool.IsRequested(args);
var builder = WebApplication.CreateBuilder(resetAdmin ? Array.Empty<string>() : args);

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();

// Swagger with Bearer Token Authentication
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "Token",
        In = ParameterLocation.Header,
        Description = "Enter your admin token here."
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

builder.Services.AddHttpContextAccessor();

var connectionString = builder.Configuration.GetConnectionString("ExamPro")
    ?? throw new InvalidOperationException(
        "Connection string 'ExamPro' is missing from appsettings.json.");

builder.Services.AddDbContext<ExamDbContext>(options =>
    options.UseSqlServer(connectionString));

builder.Services.AddScoped<AuditService>();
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

app.Run();

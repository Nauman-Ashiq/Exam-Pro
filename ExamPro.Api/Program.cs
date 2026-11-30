
using ExamPro.Api.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddDbContext<ExamDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("ExamPro")
    ));

builder.Services.AddCors(options =>
    options.AddPolicy("LabClients", policy =>
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod()));

var app = builder.Build();

try
{
    using var scope = app.Services.CreateScope();

    var db = scope.ServiceProvider.GetRequiredService<ExamDbContext>();

    Console.WriteLine("Checking database connection...");

    var created = await db.Database.EnsureCreatedAsync();

    Console.WriteLine(created
        ? "ExamPro database created successfully."
        : "Database already exists.");

    Console.WriteLine("Database connection successful.");
}
catch (Exception ex)
{
    Console.WriteLine("DATABASE ERROR:");
    Console.WriteLine(ex.ToString());

    throw;
}

app.UseSwagger();
app.UseSwaggerUI();

app.UseCors("LabClients");

app.MapControllers();

app.MapGet("/", () => Results.Ok(new
{
    success = true,
    message = "ExamPro Central Server is online and responding.",
    serverTimeUtc = DateTime.UtcNow
}));

app.Run();

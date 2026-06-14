using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using ORM.Data;
using ORM.Repositories;

var builder = WebApplication.CreateBuilder(args);

// Controllers + OpenAPI
builder.Services.AddControllers();
builder.Services.AddOpenApi();

// Connection string
var configuration = builder.Configuration;
var conn =
    Environment.GetEnvironmentVariable("DB_CONNECTION")
    ?? configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Missing connection string");

// DbContext
builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseNpgsql(conn);
    options.ConfigureWarnings(w =>
        w.Ignore(RelationalEventId.PendingModelChangesWarning));
});

// Repositories
builder.Services.AddScoped<IPatientRepository, PatientRepository>();
builder.Services.AddScoped<ICheckupRepository, CheckupRepository>();
builder.Services.AddScoped<IMedicationRepository, MedicationRepository>();
builder.Services.AddScoped<IPrescriptionRepository, PrescriptionRepository>();
builder.Services.AddScoped<IInsuranceInfoRepository, InsuranceInfoRepository>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// -------------------------
// DATABASE INITIALIZATION
// -------------------------

// Wait for PostgreSQL (useful in Docker)
var csb = new NpgsqlConnectionStringBuilder(conn);
var dbName = csb.Database;
if (string.IsNullOrWhiteSpace(dbName))
    throw new InvalidOperationException("Database name missing in connection string");

// Connect to postgres maintenance DB to ensure DB exists
var master = new NpgsqlConnectionStringBuilder(conn)
{
    Database = "postgres"
};

using (var connection = new NpgsqlConnection(master.ConnectionString))
{
    connection.Open();

    using var cmd = new NpgsqlCommand(
        "SELECT 1 FROM pg_database WHERE datname = @db", connection);

    cmd.Parameters.AddWithValue("db", dbName);

    var exists = cmd.ExecuteScalar() != null;

    if (!exists)
    {
        using var create = new NpgsqlCommand(
            $"CREATE DATABASE \"{dbName}\"", connection);

        create.ExecuteNonQuery();
        Console.WriteLine($"Database '{dbName}' created.");
    }
}

// Apply EF Core migrations
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    db.Database.Migrate();

    Console.WriteLine("Database migrated successfully.");
}

app.UseAuthorization();
app.MapControllers();

app.Run();
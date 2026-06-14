using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Storage.Internal;
using ORM.Data;
using ORM.Models;

// ── Helpers ──────────────────────────────────────────────────────

void WriteColor(string text, ConsoleColor fg)
{
    var prev = Console.ForegroundColor;
    Console.ForegroundColor = fg;
    Console.Write(text);
    Console.ForegroundColor = prev;
}

void WriteLineColor(string text, ConsoleColor fg)
{
    WriteColor(text + Environment.NewLine, fg);
}

void WriteSeparator(char c = '─', ConsoleColor fg = ConsoleColor.DarkGray)
{
    int width;
    try { width = Math.Max(Console.WindowWidth - 1, 60); }
    catch (IOException) { width = 79; }
    WriteLineColor(new string(c, width), fg);
}

string? ReadLinePrompt(string prompt)
{
    Console.Write(prompt + " ");
    var input = Console.ReadLine();
    return string.IsNullOrWhiteSpace(input) ? null : input.Trim();
}

string ReadRequired(string prompt)
{
    while (true)
    {
        var val = ReadLinePrompt(prompt);
        if (!string.IsNullOrEmpty(val)) return val;
        WriteLineColor("  → This field is required.", ConsoleColor.Yellow);
    }
}

// ── Startup ──────────────────────────────────────────────────────

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Build config from appsettings.json (copied to output dir)
var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .Build();

var connectionString =
    Environment.GetEnvironmentVariable("DB_CONNECTION")
    ?? config.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=ormdb;Username=ntose;Password=1895;Trust Server Certificate=true";

WriteLineColor("\n=== ORM CRUD Demo ===", ConsoleColor.Cyan);

// ── Ensure the target database exists ─────────────────────────────
// PostgreSQL requires connecting to an existing database, so we first
// connect to 'postgres' (which always exists) and create 'ormdb' if needed.
try
{
    var csb = new NpgsqlConnectionStringBuilder(connectionString);
    var targetDb = csb.Database!;
    csb.Database = "postgres"; // always-present default database

    using var setupConn = new NpgsqlConnection(csb.ConnectionString);
    await setupConn.OpenAsync();

    using var checkCmd = new NpgsqlCommand(
        "SELECT 1 FROM pg_database WHERE datname = @db", setupConn);
    checkCmd.Parameters.AddWithValue("db", targetDb);

    var dbExists = await checkCmd.ExecuteScalarAsync() != null;
    if (!dbExists)
    {
        using var createCmd = new NpgsqlCommand(
            $"CREATE DATABASE \"{targetDb}\"", setupConn);
        await createCmd.ExecuteNonQueryAsync();
        WriteLineColor($"  Created database '{targetDb}'.", ConsoleColor.DarkGray);
    }
}
catch (PostgresException ex)
{
    WriteLineColor($"  Could not connect or create database: {ex.MessageText} (SqlState: {ex.SqlState})", ConsoleColor.Red);
    WriteLineColor("  Please verify PostgreSQL is running and credentials are correct.", ConsoleColor.Yellow);
    return;
}

var options = new DbContextOptionsBuilder<AppDbContext>()
    .UseNpgsql(connectionString, npgsqlOptions => npgsqlOptions
        .EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null))
    .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
    .Options;

var context = new AppDbContext(options);
try
{

WriteLineColor($"Connected to: {connectionString.Split(';')[0]};Database={connectionString.Split(';')[2]}", ConsoleColor.DarkGray);

// ── Database initialization (migration-aware) ────────────────────

async Task<bool> EnsureSchemaExistsAsync(AppDbContext ctx)
{
    while (true)
        try
        {
            // Check whether migrations have already been applied.
            bool migrationsApplied;
            try
            {
                migrationsApplied = ctx.Database.GetAppliedMigrations().Any();
            }
            catch
            {
                migrationsApplied = false;
            }

            if (migrationsApplied)
            {
                await ctx.Database.MigrateAsync();
                WriteLineColor("  Pending migrations applied (if any).", ConsoleColor.DarkGray);
            }
            else
            {
                try
                {
                    await ctx.Database.EnsureCreatedAsync();
                    WriteLineColor("  Database schema created from model.", ConsoleColor.DarkGray);
                }
                catch (PostgresException ex) when (ex.SqlState == "42P07")
                {
                    // Tables exist but __EFMigrationsHistory is missing (created by EnsureCreated).
                    // Fake the history first so the migrations pipeline can take ownership.
                    await ctx.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS ""__EFMigrationsHistory"" (
                            ""MigrationId"" varchar(150) NOT NULL,
                            ""ProductVersion"" varchar(32) NOT NULL,
                            CONSTRAINT ""PK___EFMigrationsHistory"" PRIMARY KEY (""MigrationId"")
                        )");
                    await ctx.Database.ExecuteSqlRawAsync(@"
                        INSERT INTO ""__EFMigrationsHistory"" (""MigrationId"", ""ProductVersion"")
                        VALUES
                            ('20260609183100_InitialCreate', '10.0.8'),
                            ('20260609205743_AddDecimalFloatDefaultAndInsuranceInfo', '10.0.8')
                        ON CONFLICT DO NOTHING");
                    await ctx.Database.MigrateAsync();
                    WriteLineColor("  Tables already exist; migration history created.", ConsoleColor.DarkGray);
                }
            }

            // Reset sequences so auto-generated IDs don't conflict with seed data.
            // HasData specifies explicit IDs, which leaves PostgreSQL sequences at 1.
            await ctx.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Patients_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Patients""), 1))");
            await ctx.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Medications_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Medications""), 1))");
            await ctx.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Checkups_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Checkups""), 1))");
            await ctx.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Prescriptions_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Prescriptions""), 1))");
            await ctx.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""InsuranceInfos_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""InsuranceInfos""), 1))");

            return true;
        }
        catch (PostgresException ex)
        {
            WriteLineColor($"  Schema error: {ex.Message} (SqlState: {ex.SqlState})", ConsoleColor.Red);
            var answer = ReadLinePrompt("  Retry schema creation? (y/N) >");
            if (string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase))
                continue;
            return false;
        }
}

if (!await EnsureSchemaExistsAsync(context))
{
    WriteLineColor("  Schema creation cancelled. Exiting.", ConsoleColor.Yellow);
    return;
}
// ── Main loop ────────────────────────────────────────────────────

while (true)
{
    Console.WriteLine();
    WriteLineColor("=== MAIN MENU ===", ConsoleColor.Cyan);
    Console.WriteLine("  1. Patients");
    Console.WriteLine("  2. Checkups");
    Console.WriteLine("  3. Medications");
    Console.WriteLine("  4. Prescriptions");
    Console.WriteLine("  5. Insurance Infos");
    Console.WriteLine("  6. Migrations");
    Console.WriteLine("  0. Exit");

    var choice = ReadLinePrompt("\nChoice >");
    bool retry;
    do
    {
        retry = false;
        try
        {
    switch (choice)
    {
        case "1": await PatientMenu(context); break;
        case "2": await CheckupMenu(context); break;
        case "3": await MedicationMenu(context); break;
        case "4": await PrescriptionMenu(context); break;
        case "5": await InsuranceInfoMenu(context); break;
        case "6": await MigrationMenu(context); break;
        case "0": WriteLineColor("Goodbye!", ConsoleColor.Cyan); return;
        default: WriteLineColor("Invalid choice.", ConsoleColor.Yellow); break;
    }
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01")
        {
            WriteLineColor("  Table not found. The database schema appears to be missing.", ConsoleColor.Yellow);
            WriteLineColor($"  {ex.MessageText}", ConsoleColor.DarkGray);
            if (await EnsureSchemaExistsAsync(context))
            {
                WriteLineColor("  Retrying operation...", ConsoleColor.Cyan);
                retry = true;
            }
            else
            {
                WriteLineColor("  Could not recreate schema. Returning to menu.", ConsoleColor.Red);
            }
        }
    } while (retry);
}

// ═══════════════════════════════════════════════════════════════════
//  PATIENT  CRUD
// ═══════════════════════════════════════════════════════════════════

async Task PatientMenu(AppDbContext ctx)
{
    while (true)
    {
        Console.WriteLine();
        WriteLineColor("── PATIENTS ──────────────────────────────────────", ConsoleColor.Green);
        Console.WriteLine("  1. List All");
        Console.WriteLine("  2. View by ID");
        Console.WriteLine("  3. View by ID (with Details)");
        Console.WriteLine("  4. Add");
        Console.WriteLine("  5. Update");
        Console.WriteLine("  6. Delete");
        Console.WriteLine("  0. Back");

        var ch = ReadLinePrompt("\nPatient >");
        switch (ch)
        {
            case "1": await PatientList(ctx); break;
            case "2": await PatientView(ctx, details: false); break;
            case "3": await PatientView(ctx, details: true); break;
            case "4": await PatientAdd(ctx); break;
            case "5": await PatientUpdate(ctx); break;
            case "6": await PatientDelete(ctx); break;
            case "0": return;
            default: WriteLineColor("Invalid choice.", ConsoleColor.Yellow); break;
        }
    }
}

async Task PatientList(AppDbContext ctx)
{
    var patients = await ctx.Patients.AsNoTracking()
        .OrderBy(p => p.LastName).ThenBy(p => p.FirstName)
        .ToListAsync();

    if (patients.Count == 0) { WriteLineColor("  No patients found.", ConsoleColor.Yellow); return; }
    WriteLineColor($"\n  {"ID",-4} {"Last Name",-20} {"First Name",-20} {"DOB",-12} {"Email",-25} {"Phone",-15}", ConsoleColor.White);
    WriteSeparator('─', ConsoleColor.DarkGray);
    foreach (var p in patients)
        Console.WriteLine($"  {p.Id,-4} {p.LastName,-20} {p.FirstName,-20} {p.DateOfBirth,-12:yyyy-MM-dd} {p.Email ?? "-",-25} {p.Phone ?? "-",-15}");
    Console.WriteLine($"\n  Total: {patients.Count}");
}

async Task PatientView(AppDbContext ctx, bool details)
{
    var idStr = ReadLinePrompt("Patient ID >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    Patient? patient;
    if (details)
    {
        patient = await ctx.Patients
            .Include(p => p.Checkups)
            .Include(p => p.Prescriptions).ThenInclude(pr => pr.Medication)
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id);
    }
    else
    {
        patient = await ctx.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
    }

    if (patient == null) { WriteLineColor($"  Patient {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  ID: {patient.Id}", ConsoleColor.White);
    WriteLineColor($"  Name: {patient.FirstName} {patient.LastName}", ConsoleColor.White);
    WriteLineColor($"  DOB: {patient.DateOfBirth:yyyy-MM-dd}", ConsoleColor.White);
    WriteLineColor($"  Email: {patient.Email ?? "-"}", ConsoleColor.White);
    WriteLineColor($"  Phone: {patient.Phone ?? "-"}", ConsoleColor.White);

    if (details)
    {
        if (patient.Checkups.Any())
        {
            WriteLineColor($"\n  Checkups ({patient.Checkups.Count}):", ConsoleColor.White);
            foreach (var c in patient.Checkups.OrderByDescending(c => c.CheckupDate))
                Console.WriteLine($"    [{c.Id}] {c.CheckupType,-6} {c.CheckupDate:yyyy-MM-dd}  {c.Notes ?? ""}");
        }
        if (patient.Prescriptions.Any())
        {
            WriteLineColor($"\n  Prescriptions ({patient.Prescriptions.Count}):", ConsoleColor.White);
            foreach (var pr in patient.Prescriptions)
                Console.WriteLine($"    [{pr.Id}] {pr.Medication?.Name ?? "?"}  {pr.Dosage}  {pr.StartDate:yyyy-MM-dd}" + (pr.EndDate.HasValue ? $" → {pr.EndDate:yyyy-MM-dd}" : ""));
        }
    }
}

async Task PatientAdd(AppDbContext ctx)
{
    WriteLineColor("\n  ── Add Patient ──", ConsoleColor.White);
    var first = ReadRequired("  First Name >");
    var last  = ReadRequired("  Last Name >");
    var dobStr = ReadRequired("  Date of Birth (yyyy-MM-dd) >");
    if (!DateOnly.TryParse(dobStr, out var dob)) { WriteLineColor("  Invalid date.", ConsoleColor.Red); return; }
    var email = ReadLinePrompt("  Email (optional) >");
    var phone = ReadLinePrompt("  Phone (optional) >");

    var patient = new Patient { FirstName = first, LastName = last, DateOfBirth = dob, Email = email, Phone = phone };
    ctx.Patients.Add(patient);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Patient created with ID {patient.Id}.", ConsoleColor.Green);
}

async Task PatientUpdate(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Patient ID to update >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var patient = await ctx.Patients.FindAsync(id);
    if (patient == null) { WriteLineColor($"  Patient {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Updating {patient.FirstName} {patient.LastName} (press Enter to keep current value):", ConsoleColor.White);

    var first = ReadLinePrompt($"  First Name [{patient.FirstName}] >");
    if (!string.IsNullOrEmpty(first)) patient.FirstName = first;

    var last = ReadLinePrompt($"  Last Name [{patient.LastName}] >");
    if (!string.IsNullOrEmpty(last)) patient.LastName = last;

    var dobStr = ReadLinePrompt($"  DOB [{patient.DateOfBirth:yyyy-MM-dd}] >");
    if (!string.IsNullOrEmpty(dobStr) && DateOnly.TryParse(dobStr, out var dob)) patient.DateOfBirth = dob;

    var email = ReadLinePrompt($"  Email [{patient.Email ?? "-"}] >");
    if (email != null) patient.Email = email == "" ? null : email;  // allow clearing

    var phone = ReadLinePrompt($"  Phone [{patient.Phone ?? "-"}] >");
    if (phone != null) patient.Phone = phone == "" ? null : phone;

    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Patient {id} updated.", ConsoleColor.Green);
}

async Task PatientDelete(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Patient ID to delete >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var patient = await ctx.Patients.FindAsync(id);
    if (patient == null) { WriteLineColor($"  Patient {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Deleting: {patient.FirstName} {patient.LastName}", ConsoleColor.White);
    var confirm = ReadLinePrompt("  Confirm? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    ctx.Patients.Remove(patient);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Patient {id} deleted.", ConsoleColor.Green);
}

// ═══════════════════════════════════════════════════════════════════
//  CHECKUP  CRUD
// ═══════════════════════════════════════════════════════════════════

async Task CheckupMenu(AppDbContext ctx)
{
    while (true)
    {
        Console.WriteLine();
        WriteLineColor("── CHECKUPS ──────────────────────────────────────", ConsoleColor.Green);
        Console.WriteLine("  1. List by Patient");
        Console.WriteLine("  2. View by ID");
        Console.WriteLine("  3. Add");
        Console.WriteLine("  4. Update");
        Console.WriteLine("  5. Delete");
        Console.WriteLine("  0. Back");

        var ch = ReadLinePrompt("\nCheckup >");
        switch (ch)
        {
            case "1": await CheckupListByPatient(ctx); break;
            case "2": await CheckupView(ctx); break;
            case "3": await CheckupAdd(ctx); break;
            case "4": await CheckupUpdate(ctx); break;
            case "5": await CheckupDelete(ctx); break;
            case "0": return;
            default: WriteLineColor("Invalid choice.", ConsoleColor.Yellow); break;
        }
    }
}

async Task CheckupListByPatient(AppDbContext ctx)
{
    var pidStr = ReadLinePrompt("Patient ID >");
    if (!int.TryParse(pidStr, out var pid)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var patient = await ctx.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid);
    if (patient == null) { WriteLineColor($"  Patient {pid} not found.", ConsoleColor.Yellow); return; }

    var checkups = await ctx.Checkups.AsNoTracking()
        .Where(c => c.PatientId == pid)
        .OrderByDescending(c => c.CheckupDate)
        .ToListAsync();

    WriteLineColor($"\n  Checkups for {patient.FirstName} {patient.LastName}:", ConsoleColor.White);
    if (checkups.Count == 0) { WriteLineColor("  None.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  {"ID",-4} {"Type",-8} {"Date",-14} {"Temp",-8} {"Notes",-30}", ConsoleColor.White);
    WriteSeparator('─', ConsoleColor.DarkGray);
    foreach (var c in checkups)
        Console.WriteLine($"  {c.Id,-4} {c.CheckupType,-8} {c.CheckupDate:yyyy-MM-dd HH:mm} {c.BodyTemperature?.ToString("F1") ?? "-",-8} {c.Notes ?? "-",-30}");
}

async Task CheckupView(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Checkup ID >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var c = await ctx.Checkups.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
    if (c == null) { WriteLineColor($"  Checkup {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  ID: {c.Id}", ConsoleColor.White);
    WriteLineColor($"  Patient ID: {c.PatientId}", ConsoleColor.White);
    WriteLineColor($"  Type: {c.CheckupType}", ConsoleColor.White);
    WriteLineColor($"  Date: {c.CheckupDate:yyyy-MM-dd HH:mm}", ConsoleColor.White);
    WriteLineColor($"  Body Temperature: {c.BodyTemperature?.ToString("F1") ?? "-"}", ConsoleColor.White);
    WriteLineColor($"  Notes: {c.Notes ?? "-"}", ConsoleColor.White);
}

async Task CheckupAdd(AppDbContext ctx)
{
    WriteLineColor("\n  ── Add Checkup ──", ConsoleColor.White);

    var pidStr = ReadRequired("  Patient ID >");
    if (!int.TryParse(pidStr, out var pid)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var patient = await ctx.Patients.FindAsync(pid);
    if (patient == null) { WriteLineColor($"  Patient {pid} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor("  Types: GP, BLOOD, XRAY, CT, MRI, ULTRA, EKG, ECHO, EYE, DERM, DENTA, MAMMO, EEG", ConsoleColor.DarkGray);
    var typeStr = ReadRequired("  Checkup Type >");
    if (!Enum.TryParse<CheckupType>(typeStr, true, out var type))
    { WriteLineColor("  Invalid type.", ConsoleColor.Red); return; }

    var dateStr = ReadLinePrompt($"  Checkup Date [{DateTime.Now:yyyy-MM-dd}] >");
    var date = string.IsNullOrEmpty(dateStr) ? DateTime.UtcNow : (DateTime.TryParse(dateStr, out var d) ? d.ToUniversalTime() : DateTime.UtcNow);

    var notes = ReadLinePrompt("  Notes (optional) >");
    var tempStr = ReadLinePrompt("  Body Temperature (optional, e.g. 36.6) >");
    float? temp = null;
    if (!string.IsNullOrEmpty(tempStr) && float.TryParse(tempStr, out var t)) temp = t;

    var checkup = new Checkup { PatientId = pid, CheckupType = type, CheckupDate = date, Notes = notes, BodyTemperature = temp };
    ctx.Checkups.Add(checkup);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Checkup created with ID {checkup.Id}.", ConsoleColor.Green);
}

async Task CheckupUpdate(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Checkup ID to update >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var c = await ctx.Checkups.FindAsync(id);
    if (c == null) { WriteLineColor($"  Checkup {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Updating checkup {id} (press Enter to keep current value):", ConsoleColor.White);

    var typeStr = ReadLinePrompt($"  Type [{c.CheckupType}] >");
    if (!string.IsNullOrEmpty(typeStr) && Enum.TryParse<CheckupType>(typeStr, true, out var type)) c.CheckupType = type;

    var dateStr = ReadLinePrompt($"  Date [{c.CheckupDate:yyyy-MM-dd HH:mm}] >");
    if (!string.IsNullOrEmpty(dateStr) && DateTime.TryParse(dateStr, out var d)) c.CheckupDate = d.ToUniversalTime();

    var notes = ReadLinePrompt($"  Notes [{c.Notes ?? "-"}] >");
    if (notes != null) c.Notes = notes == "" ? null : notes;

    var tempStr = ReadLinePrompt($"  Body Temperature [{c.BodyTemperature?.ToString("F1") ?? "-"}] >");
    if (tempStr != null)
    {
        if (tempStr == "") c.BodyTemperature = null;
        else if (float.TryParse(tempStr, out var t)) c.BodyTemperature = t;
    }

    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Checkup {id} updated.", ConsoleColor.Green);
}

async Task CheckupDelete(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Checkup ID to delete >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var c = await ctx.Checkups.FindAsync(id);
    if (c == null) { WriteLineColor($"  Checkup {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Deleting checkup: [{c.Id}] {c.CheckupType} on {c.CheckupDate:yyyy-MM-dd}", ConsoleColor.White);
    var confirm = ReadLinePrompt("  Confirm? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    ctx.Checkups.Remove(c);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Checkup {id} deleted.", ConsoleColor.Green);
}

// ═══════════════════════════════════════════════════════════════════
//  MEDICATION  CRUD
// ═══════════════════════════════════════════════════════════════════

async Task MedicationMenu(AppDbContext ctx)
{
    while (true)
    {
        Console.WriteLine();
        WriteLineColor("── MEDICATIONS ───────────────────────────────────", ConsoleColor.Green);
        Console.WriteLine("  1. List All");
        Console.WriteLine("  2. View by ID");
        Console.WriteLine("  3. Add");
        Console.WriteLine("  4. Update");
        Console.WriteLine("  5. Delete");
        Console.WriteLine("  0. Back");

        var ch = ReadLinePrompt("\nMedication >");
        switch (ch)
        {
            case "1": await MedicationList(ctx); break;
            case "2": await MedicationView(ctx); break;
            case "3": await MedicationAdd(ctx); break;
            case "4": await MedicationUpdate(ctx); break;
            case "5": await MedicationDelete(ctx); break;
            case "0": return;
            default: WriteLineColor("Invalid choice.", ConsoleColor.Yellow); break;
        }
    }
}

async Task MedicationList(AppDbContext ctx)
{
    var meds = await ctx.Medications.AsNoTracking().OrderBy(m => m.Name).ToListAsync();
    if (meds.Count == 0) { WriteLineColor("  No medications found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  {"ID",-4} {"Name",-22} {"Price",-10} {"Description",-30}", ConsoleColor.White);
    WriteSeparator('─', ConsoleColor.DarkGray);
    foreach (var m in meds)
        Console.WriteLine($"  {m.Id,-4} {m.Name,-22} {m.Price,8:C}  {m.Description ?? "-",-30}");
    Console.WriteLine($"\n  Total: {meds.Count}");
}

async Task MedicationView(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Medication ID >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var m = await ctx.Medications.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
    if (m == null) { WriteLineColor($"  Medication {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  ID: {m.Id}", ConsoleColor.White);
    WriteLineColor($"  Name: {m.Name}", ConsoleColor.White);
    WriteLineColor($"  Price: {m.Price:C}", ConsoleColor.White);
    WriteLineColor($"  Description: {m.Description ?? "-"}", ConsoleColor.White);
}

async Task MedicationAdd(AppDbContext ctx)
{
    WriteLineColor("\n  ── Add Medication ──", ConsoleColor.White);
    var name = ReadRequired("  Name >");

    // Duplicate check (same pattern as MedicationRepository)
    if (await ctx.Medications.AnyAsync(m => m.Name == name))
    { WriteLineColor($"  ✗ A medication named '{name}' already exists.", ConsoleColor.Red); return; }

    var desc  = ReadLinePrompt("  Description (optional) >");
    var priceStr = ReadRequired("  Price >");
    if (!decimal.TryParse(priceStr, out var price) || price < 0)
    { WriteLineColor("  Invalid price.", ConsoleColor.Red); return; }

    var med = new Medication { Name = name, Description = desc, Price = price };
    ctx.Medications.Add(med);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Medication created with ID {med.Id}.", ConsoleColor.Green);
}

async Task MedicationUpdate(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Medication ID to update >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var m = await ctx.Medications.FindAsync(id);
    if (m == null) { WriteLineColor($"  Medication {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Updating {m.Name} (press Enter to keep current value):", ConsoleColor.White);

    var name = ReadLinePrompt($"  Name [{m.Name}] >");
    if (!string.IsNullOrEmpty(name))
    {
        if (!string.Equals(name, m.Name, StringComparison.OrdinalIgnoreCase)
            && await ctx.Medications.AnyAsync(x => x.Name == name && x.Id != id))
        { WriteLineColor($"  ✗ A medication named '{name}' already exists.", ConsoleColor.Red); return; }
        m.Name = name;
    }

    var desc = ReadLinePrompt($"  Description [{m.Description ?? "-"}] >");
    if (desc != null) m.Description = desc == "" ? null : desc;

    var priceStr = ReadLinePrompt($"  Price [{m.Price}] >");
    if (!string.IsNullOrEmpty(priceStr) && decimal.TryParse(priceStr, out var price) && price >= 0) m.Price = price;

    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Medication {id} updated.", ConsoleColor.Green);
}

async Task MedicationDelete(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Medication ID to delete >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var m = await ctx.Medications.FindAsync(id);
    if (m == null) { WriteLineColor($"  Medication {id} not found.", ConsoleColor.Yellow); return; }

    // FK guard: Medication → Prescription is Restrict
    if (await ctx.Prescriptions.AnyAsync(p => p.MedicationId == id))
    { WriteLineColor($"  ✗ Cannot delete '{m.Name}' — it is referenced by existing prescriptions.", ConsoleColor.Red); return; }

    WriteLineColor($"  Deleting: {m.Name}  ({m.Price:C})", ConsoleColor.White);
    var confirm = ReadLinePrompt("  Confirm? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    ctx.Medications.Remove(m);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Medication {id} deleted.", ConsoleColor.Green);
}

// ═══════════════════════════════════════════════════════════════════
//  PRESCRIPTION  CRUD
// ═══════════════════════════════════════════════════════════════════

async Task PrescriptionMenu(AppDbContext ctx)
{
    while (true)
    {
        Console.WriteLine();
        WriteLineColor("── PRESCRIPTIONS ─────────────────────────────────", ConsoleColor.Green);
        Console.WriteLine("  1. List by Patient");
        Console.WriteLine("  2. View by ID");
        Console.WriteLine("  3. Add");
        Console.WriteLine("  4. Update");
        Console.WriteLine("  5. Delete");
        Console.WriteLine("  0. Back");

        var ch = ReadLinePrompt("\nPrescription >");
        switch (ch)
        {
            case "1": await PrescriptionListByPatient(ctx); break;
            case "2": await PrescriptionView(ctx); break;
            case "3": await PrescriptionAdd(ctx); break;
            case "4": await PrescriptionUpdate(ctx); break;
            case "5": await PrescriptionDelete(ctx); break;
            case "0": return;
            default: WriteLineColor("Invalid choice.", ConsoleColor.Yellow); break;
        }
    }
}

async Task PrescriptionListByPatient(AppDbContext ctx)
{
    var pidStr = ReadLinePrompt("Patient ID >");
    if (!int.TryParse(pidStr, out var pid)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var patient = await ctx.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid);
    if (patient == null) { WriteLineColor($"  Patient {pid} not found.", ConsoleColor.Yellow); return; }

    var prescriptions = await ctx.Prescriptions.AsNoTracking()
        .Include(p => p.Medication)
        .Where(p => p.PatientId == pid)
        .OrderByDescending(p => p.StartDate)
        .ToListAsync();

    WriteLineColor($"\n  Prescriptions for {patient.FirstName} {patient.LastName}:", ConsoleColor.White);
    if (prescriptions.Count == 0) { WriteLineColor("  None.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  {"ID",-4} {"Medication",-22} {"Dosage",-20} {"Start",-14} {"End",-14}", ConsoleColor.White);
    WriteSeparator('─', ConsoleColor.DarkGray);
    foreach (var p in prescriptions)
        Console.WriteLine($"  {p.Id,-4} {p.Medication?.Name ?? "?",-22} {p.Dosage,-20} {p.StartDate:yyyy-MM-dd}   {p.EndDate?.ToString("yyyy-MM-dd") ?? "ongoing",-12}");
}

async Task PrescriptionView(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Prescription ID >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var p = await ctx.Prescriptions.AsNoTracking()
        .Include(x => x.Medication)
        .FirstOrDefaultAsync(x => x.Id == id);

    if (p == null) { WriteLineColor($"  Prescription {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  ID: {p.Id}", ConsoleColor.White);
    WriteLineColor($"  Patient ID: {p.PatientId}", ConsoleColor.White);
    WriteLineColor($"  Medication: {p.Medication?.Name ?? "?"}", ConsoleColor.White);
    WriteLineColor($"  Dosage: {p.Dosage}", ConsoleColor.White);
    WriteLineColor($"  Start: {p.StartDate:yyyy-MM-dd}", ConsoleColor.White);
    WriteLineColor($"  End: {p.EndDate?.ToString("yyyy-MM-dd") ?? "ongoing"}", ConsoleColor.White);
}

async Task PrescriptionAdd(AppDbContext ctx)
{
    WriteLineColor("\n  ── Add Prescription ──", ConsoleColor.White);

    var pidStr = ReadRequired("  Patient ID >");
    if (!int.TryParse(pidStr, out var pid)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var patient = await ctx.Patients.FindAsync(pid);
    if (patient == null) { WriteLineColor($"  Patient {pid} not found.", ConsoleColor.Yellow); return; }

    var midStr = ReadRequired("  Medication ID >");
    if (!int.TryParse(midStr, out var mid)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var medication = await ctx.Medications.FindAsync(mid);
    if (medication == null) { WriteLineColor($"  Medication {mid} not found.", ConsoleColor.Yellow); return; }

    var dosage = ReadRequired("  Dosage (e.g. '100mg daily') >");

    var startStr = ReadLinePrompt($"  Start Date [{DateTime.Now:yyyy-MM-dd}] >");
    var start = string.IsNullOrEmpty(startStr) ? DateTime.UtcNow : (DateTime.TryParse(startStr, out var sd) ? sd.ToUniversalTime() : DateTime.UtcNow);

    var endStr = ReadLinePrompt("  End Date (optional, yyyy-MM-dd) >");
    DateTime? end = null;
    if (!string.IsNullOrEmpty(endStr) && DateTime.TryParse(endStr, out var ed)) end = ed.ToUniversalTime();

    var prescription = new Prescription
    {
        PatientId = pid, MedicationId = mid, Dosage = dosage,
        StartDate = start, EndDate = end
    };
    ctx.Prescriptions.Add(prescription);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Prescription created with ID {prescription.Id}.", ConsoleColor.Green);
}

async Task PrescriptionUpdate(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Prescription ID to update >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var p = await ctx.Prescriptions.FindAsync(id);
    if (p == null) { WriteLineColor($"  Prescription {id} not found.", ConsoleColor.Yellow); return; }

    var med = await ctx.Medications.FindAsync(p.MedicationId);
    WriteLineColor($"  Updating prescription {id} ({med?.Name ?? "?"}) — press Enter to keep current:", ConsoleColor.White);

    var midStr = ReadLinePrompt($"  Medication ID [{p.MedicationId}] >");
    if (!string.IsNullOrEmpty(midStr) && int.TryParse(midStr, out var mid))
    {
        if (await ctx.Medications.AnyAsync(m => m.Id == mid))
            p.MedicationId = mid;
        else
            WriteLineColor("  Medication not found — keeping original.", ConsoleColor.Yellow);
    }

    var dosage = ReadLinePrompt($"  Dosage [{p.Dosage}] >");
    if (!string.IsNullOrEmpty(dosage)) p.Dosage = dosage;

    var startStr = ReadLinePrompt($"  Start Date [{p.StartDate:yyyy-MM-dd}] >");
    if (!string.IsNullOrEmpty(startStr) && DateTime.TryParse(startStr, out var sd)) p.StartDate = sd.ToUniversalTime();

    var endStr = ReadLinePrompt($"  End Date [{p.EndDate?.ToString("yyyy-MM-dd") ?? "ongoing"}] >");
    if (endStr != null)
    {
        if (endStr == "") p.EndDate = null;
        else if (DateTime.TryParse(endStr, out var ed)) p.EndDate = ed.ToUniversalTime();
    }

    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Prescription {id} updated.", ConsoleColor.Green);
}

async Task PrescriptionDelete(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Prescription ID to delete >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var p = await ctx.Prescriptions.FindAsync(id);
    if (p == null) { WriteLineColor($"  Prescription {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Deleting prescription: [{p.Id}] Med {p.MedicationId} for Patient {p.PatientId}", ConsoleColor.White);
    var confirm = ReadLinePrompt("  Confirm? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    ctx.Prescriptions.Remove(p);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Prescription {id} deleted.", ConsoleColor.Green);
}

// ═══════════════════════════════════════════════════════════════════
//  INSURANCE INFO  CRUD
// ═══════════════════════════════════════════════════════════════════

async Task InsuranceInfoMenu(AppDbContext ctx)
{
    while (true)
    {
        Console.WriteLine();
        WriteLineColor("── INSURANCE INFOS ───────────────────────────────", ConsoleColor.Green);
        Console.WriteLine("  1. List All");
        Console.WriteLine("  2. View by ID");
        Console.WriteLine("  3. View by Patient ID");
        Console.WriteLine("  4. Add");
        Console.WriteLine("  5. Update");
        Console.WriteLine("  6. Delete");
        Console.WriteLine("  0. Back");

        var ch = ReadLinePrompt("\nInsurance >");
        switch (ch)
        {
            case "1": await InsuranceList(ctx); break;
            case "2": await InsuranceView(ctx); break;
            case "3": await InsuranceViewByPatient(ctx); break;
            case "4": await InsuranceAdd(ctx); break;
            case "5": await InsuranceUpdate(ctx); break;
            case "6": await InsuranceDelete(ctx); break;
            case "0": return;
            default: WriteLineColor("Invalid choice.", ConsoleColor.Yellow); break;
        }
    }
}

async Task InsuranceList(AppDbContext ctx)
{
    var infos = await ctx.InsuranceInfos.AsNoTracking()
        .Include(i => i.Patient)
        .OrderBy(i => i.Provider)
        .ToListAsync();

    if (infos.Count == 0) { WriteLineColor("  No insurance records found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  {"ID",-4} {"Provider",-22} {"Policy #",-18} {"Valid Until",-14} {"Patient",-20}", ConsoleColor.White);
    WriteSeparator('─', ConsoleColor.DarkGray);
    foreach (var i in infos)
        Console.WriteLine($"  {i.Id,-4} {i.Provider,-22} {i.PolicyNumber,-18} {i.ValidUntil,-14:yyyy-MM-dd} {i.Patient?.LastName + ", " + i.Patient?.FirstName,-20}");
    Console.WriteLine($"\n  Total: {infos.Count}");
}

async Task InsuranceView(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Insurance ID >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var i = await ctx.InsuranceInfos.AsNoTracking()
        .Include(x => x.Patient)
        .FirstOrDefaultAsync(x => x.Id == id);

    if (i == null) { WriteLineColor($"  Insurance info {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  ID: {i.Id}", ConsoleColor.White);
    WriteLineColor($"  Provider: {i.Provider}", ConsoleColor.White);
    WriteLineColor($"  Policy #: {i.PolicyNumber}", ConsoleColor.White);
    WriteLineColor($"  Valid Until: {i.ValidUntil:yyyy-MM-dd}", ConsoleColor.White);
    WriteLineColor($"  Patient: {i.Patient?.FirstName} {i.Patient?.LastName} (ID {i.PatientId})", ConsoleColor.White);
}

async Task InsuranceViewByPatient(AppDbContext ctx)
{
    var pidStr = ReadLinePrompt("Patient ID >");
    if (!int.TryParse(pidStr, out var pid)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var i = await ctx.InsuranceInfos.AsNoTracking()
        .Include(x => x.Patient)
        .FirstOrDefaultAsync(x => x.PatientId == pid);

    if (i == null) { WriteLineColor($"  No insurance info for patient {pid}.", ConsoleColor.Yellow); return; }

    WriteLineColor($"\n  ID: {i.Id}", ConsoleColor.White);
    WriteLineColor($"  Provider: {i.Provider}", ConsoleColor.White);
    WriteLineColor($"  Policy #: {i.PolicyNumber}", ConsoleColor.White);
    WriteLineColor($"  Valid Until: {i.ValidUntil:yyyy-MM-dd}", ConsoleColor.White);
}

async Task InsuranceAdd(AppDbContext ctx)
{
    WriteLineColor("\n  ── Add Insurance Info ──", ConsoleColor.White);

    var pidStr = ReadRequired("  Patient ID >");
    if (!int.TryParse(pidStr, out var pid)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }

    var patient = await ctx.Patients.FindAsync(pid);
    if (patient == null) { WriteLineColor($"  Patient {pid} not found.", ConsoleColor.Yellow); return; }

    // 1:1 guard — same pattern as InsuranceInfoRepository
    if (await ctx.InsuranceInfos.AnyAsync(i => i.PatientId == pid))
    { WriteLineColor($"  ✗ Insurance info already exists for patient {pid}. Each patient can have only one insurance record.", ConsoleColor.Red); return; }

    var provider = ReadRequired("  Provider >");
    var policy  = ReadRequired("  Policy Number >");

    // Duplicate policy check
    if (await ctx.InsuranceInfos.AnyAsync(i => i.PolicyNumber == policy))
    { WriteLineColor($"  ✗ A policy with number '{policy}' already exists.", ConsoleColor.Red); return; }

    var validStr = ReadRequired("  Valid Until (yyyy-MM-dd) >");
    if (!DateTime.TryParse(validStr, out var valid)) { WriteLineColor("  Invalid date.", ConsoleColor.Red); return; }

    var info = new InsuranceInfo { PatientId = pid, Provider = provider, PolicyNumber = policy, ValidUntil = valid.ToUniversalTime() };
    ctx.InsuranceInfos.Add(info);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Insurance info created with ID {info.Id}.", ConsoleColor.Green);
}

async Task InsuranceUpdate(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Insurance ID to update >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var i = await ctx.InsuranceInfos.FindAsync(id);
    if (i == null) { WriteLineColor($"  Insurance info {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Updating insurance {id} for Patient {i.PatientId} (press Enter to keep current):", ConsoleColor.White);

    var provider = ReadLinePrompt($"  Provider [{i.Provider}] >");
    if (!string.IsNullOrEmpty(provider)) i.Provider = provider;

    var policy = ReadLinePrompt($"  Policy Number [{i.PolicyNumber}] >");
    if (!string.IsNullOrEmpty(policy))
    {
        if (!string.Equals(policy, i.PolicyNumber, StringComparison.OrdinalIgnoreCase)
            && await ctx.InsuranceInfos.AnyAsync(x => x.PolicyNumber == policy && x.Id != id))
        { WriteLineColor($"  ✗ Policy number '{policy}' already exists.", ConsoleColor.Red); return; }
        i.PolicyNumber = policy;
    }

    var validStr = ReadLinePrompt($"  Valid Until [{i.ValidUntil:yyyy-MM-dd}] >");
    if (!string.IsNullOrEmpty(validStr) && DateTime.TryParse(validStr, out var vd)) i.ValidUntil = vd.ToUniversalTime();

    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Insurance info {id} updated.", ConsoleColor.Green);
}

async Task InsuranceDelete(AppDbContext ctx)
{
    var idStr = ReadLinePrompt("Insurance ID to delete >");
    if (!int.TryParse(idStr, out var id)) { WriteLineColor("  Invalid ID.", ConsoleColor.Red); return; }
    var i = await ctx.InsuranceInfos.FindAsync(id);
    if (i == null) { WriteLineColor($"  Insurance info {id} not found.", ConsoleColor.Yellow); return; }

    WriteLineColor($"  Deleting: [{i.Id}] {i.Provider} — {i.PolicyNumber}", ConsoleColor.White);
    var confirm = ReadLinePrompt("  Confirm? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    ctx.InsuranceInfos.Remove(i);
    await ctx.SaveChangesAsync();
    WriteLineColor($"  ✓ Insurance info {id} deleted.", ConsoleColor.Green);
}

// ═══════════════════════════════════════════════════════════════════
//  MIGRATIONS  MENU
// ═══════════════════════════════════════════════════════════════════

async Task MigrationMenu(AppDbContext ctx)
{
    while (true)
    {
        Console.WriteLine();
        WriteLineColor("── MIGRATIONS ────────────────────────────────────", ConsoleColor.Magenta);
        Console.WriteLine("  1. List Available Migrations");
        Console.WriteLine("  2. List Applied Migrations");
        Console.WriteLine("  3. List Pending Migrations");
        Console.WriteLine("  4. Apply Pending Migrations");
        Console.WriteLine("  5. Revert to a Specific Migration");
        Console.WriteLine("  6. Revert All Migrations");
        Console.WriteLine("  0. Back");

        var ch = ReadLinePrompt("\nMigration >");
        switch (ch)
        {
            case "1": await MigrationListAvailable(ctx); break;
            case "2": await MigrationListApplied(ctx); break;
            case "3": await MigrationListPending(ctx); break;
            case "4": await MigrationApply(ctx); break;
            case "5": await MigrationRevertOne(ctx); break;
            case "6": await MigrationRevertAll(ctx); break;
            case "0": return;
            default: WriteLineColor("Invalid choice.", ConsoleColor.Yellow); break;
        }
    }
}

// ── Migration helpers ──────────────────────────────────────────────

async Task MigrationListAvailable(AppDbContext ctx)
{
    WriteLineColor("\n  Available migrations (in assembly):", ConsoleColor.White);
    var migrations = ctx.Database.GetMigrations();
    int i = 0;
    foreach (var m in migrations)
        Console.WriteLine($"    {++i,3}. {m}");
    if (i == 0)
        WriteLineColor("  (none)", ConsoleColor.DarkGray);
    Console.WriteLine();
}

async Task MigrationListApplied(AppDbContext ctx)
{
    WriteLineColor("\n  Applied migrations:", ConsoleColor.White);
    var applied = ctx.Database.GetAppliedMigrations();
    int i = 0;
    foreach (var m in applied)
        Console.WriteLine($"    {++i,3}. {m}");
    if (i == 0)
        WriteLineColor("  (none — database has no migration history)", ConsoleColor.DarkGray);
    Console.WriteLine();
}

async Task MigrationListPending(AppDbContext ctx)
{
    WriteLineColor("\n  Pending migrations:", ConsoleColor.White);
    var pending = ctx.Database.GetPendingMigrations();
    int i = 0;
    foreach (var m in pending)
        Console.WriteLine($"    {++i,3}. {m}");
    if (i == 0)
        WriteLineColor("  (none — database is up to date)", ConsoleColor.DarkGray);
    Console.WriteLine();
}

async Task MigrationApply(AppDbContext ctx)
{
    WriteLineColor("\n  Checking for pending migrations...", ConsoleColor.White);
    var pending = ctx.Database.GetPendingMigrations().ToList();

    if (pending.Count == 0)
    {
        WriteLineColor("  ✓ Database is already up to date — no pending migrations.", ConsoleColor.Green);
        return;
    }

    WriteLineColor($"  {pending.Count} pending migration(s):", ConsoleColor.Yellow);
    foreach (var m in pending)
        Console.WriteLine($"    • {m}");

    var confirm = ReadLinePrompt("\n  Apply these migrations? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    await ctx.Database.MigrateAsync();
    WriteLineColor("  ✓ All pending migrations applied successfully.", ConsoleColor.Green);

    var applied = ctx.Database.GetAppliedMigrations().ToList();
    WriteLineColor($"  Database is now at: {applied.Last()}", ConsoleColor.DarkGray);
}

async Task MigrationRevertOne(AppDbContext ctx)
{
    WriteLineColor("\n  Applied migrations (newest → oldest):", ConsoleColor.White);
    var applied = ctx.Database.GetAppliedMigrations().ToList();

    if (applied.Count == 0)
        WriteLineColor("  No migrations have been applied — nothing to revert.", ConsoleColor.Yellow);
    // Show all applied migrations, newest first
    for (int i = 0; i < applied.Count; i++)
    {
        var marker = (i == 0) ? "  ← current" : "";
        Console.WriteLine($"    {applied.Count - i,2}. {applied[i]}{marker}");
    }
    Console.WriteLine($"    {"0",2}. Cancel");
    WriteLineColor("\n  Select which migration to revert to.", ConsoleColor.White);
    WriteLineColor("  All migrations AFTER the selected one will be reverted.", ConsoleColor.DarkGray);
    WriteLineColor("  (e.g. selecting #3 from 5 applied will revert migrations #5 and #4)", ConsoleColor.DarkGray);
    var choice = ReadLinePrompt("\n  Revert to migration # (0 to cancel) >");
    if (!int.TryParse(choice, out int selected) || selected < 0 || selected > applied.Count)
    {
        WriteLineColor("  Invalid selection.", ConsoleColor.Yellow);
        return;
    }
    if (selected == 0 || selected == applied.Count)
    {
        WriteLineColor("  Nothing to revert — already at that migration or cancelled.", ConsoleColor.DarkGray);
        return;
    }

    // selected is 1-based from the display (oldest=1, newest=applied.Count)
    // applied list is oldest→newest, so selected-1 is the 0-based index
    var targetMigration = applied[selected - 1];

    WriteLineColor($"\n  Will revert to:  {targetMigration}", ConsoleColor.White);
    WriteLineColor($"  Migrations to revert ({applied.Count - selected}):", ConsoleColor.Yellow);
    for (int i = selected; i < applied.Count; i++)
        Console.WriteLine($"    • {applied[i]} (will run Down)");

    WriteLineColor("\n  ⚠ Reverting runs the Down() method of reverted migrations.", ConsoleColor.Yellow);
    WriteLineColor("    This may drop tables/columns and cause data loss.", ConsoleColor.Yellow);

    var confirm = ReadLinePrompt($"\n  Revert {applied.Count - selected} migration(s)? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    var migrator = ctx.GetService<IMigrator>();
    await migrator.MigrateAsync(targetMigration);
    WriteLineColor($"  ✓ Reverted to: {targetMigration}", ConsoleColor.Green);

    var nowApplied = ctx.Database.GetAppliedMigrations().ToList();
    WriteLineColor($"  Database is now at: {nowApplied.Last()}", ConsoleColor.DarkGray);
}

async Task MigrationRevertAll(AppDbContext ctx)
{
    WriteLineColor("\n  Checking applied migrations...", ConsoleColor.White);
    var applied = ctx.Database.GetAppliedMigrations().ToList();

    if (applied.Count == 0)
    {
        WriteLineColor("  No migrations have been applied — the database is already empty.", ConsoleColor.Yellow);
        return;
    }

    WriteLineColor("  The following migrations exist in the database:", ConsoleColor.Yellow);
    foreach (var m in applied)
        Console.WriteLine($"    • {m}");

    WriteLineColor("\n  ⚠⚠⚠  WARNING: This will revert ALL migrations!", ConsoleColor.Red);
    WriteLineColor("    All tables and data will be dropped.", ConsoleColor.Red);
    WriteLineColor("    This action cannot be undone.", ConsoleColor.Red);

    var confirm = ReadLinePrompt("\n  Are you absolutely sure you want to revert ALL migrations? (y/N) >");
    if (!string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    // Double-confirm for destructive operation
    var confirm2 = ReadLinePrompt("\n  Confirm again — type 'yes' to proceed >");
    if (!string.Equals(confirm2, "yes", StringComparison.OrdinalIgnoreCase))
    { WriteLineColor("  Cancelled.", ConsoleColor.DarkGray); return; }

    var migrator = ctx.GetService<IMigrator>();
    await migrator.MigrateAsync("0");
    WriteLineColor("  ✓ All migrations reverted. Database is now at empty state.", ConsoleColor.Green);
}

}
finally
{
    context?.Dispose();
}

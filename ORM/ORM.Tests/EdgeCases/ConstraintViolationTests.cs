using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ORM.Data;
using ORM.Models;
using ORM.Repositories;
using Xunit;

namespace ORM.Tests.EdgeCases;

/// <summary>
/// Tests that verify database constraint enforcement:
/// unique constraints, cascade deletes, FK violations, decimal precision,
/// float storage, and DEFAULT value population.
/// </summary>
[Trait("Category", "EdgeCase")]
public class ConstraintViolationTests : IAsyncLifetime
{
    private readonly AppDbContext _context;
    private readonly MedicationRepository _medRepo;
    private readonly PatientRepository _patientRepo;
    private IDbContextTransaction _transaction = null!;

    public ConstraintViolationTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(TestConfiguration.GetConnectionString())
            .Options;
        _context = new AppDbContext(options);
        _medRepo = new MedicationRepository(_context);
        _patientRepo = new PatientRepository(_context);
    }

    public async Task InitializeAsync()
    {
        await _context.Database.EnsureCreatedAsync();
        _transaction = await _context.Database.BeginTransactionAsync();
    }

    public async Task DisposeAsync()
    {
        if (_transaction != null)
        {
            await _transaction.RollbackAsync();
            await _transaction.DisposeAsync();
        }
        await _context.DisposeAsync();
    }

    // ─── Unique constraint: Medication.Name ────────────────────

    [Fact]
    public async Task DuplicateMedicationName_ThrowsDbUpdateException()
    {
        var med1 = new Medication { Name = "UniqueMed", Price = 9.99m };
        _context.Medications.Add(med1);
        await _context.SaveChangesAsync();

        // Bypass the repository's duplicate-name guard to exercise the
        // database-level unique constraint directly (IX_Medications_Name).
        var med2 = new Medication { Name = "UniqueMed", Price = 19.99m };
        _context.Medications.Add(med2);

        await Assert.ThrowsAsync<DbUpdateException>(() => _context.SaveChangesAsync());
    }

    // ─── Unique constraint: InsuranceInfo.PolicyNumber ─────────

    [Fact]
    public async Task DuplicateInsurancePolicyNumber_ThrowsDbUpdateException()
    {
        var p = new Patient { FirstName = "Ins", LastName = "Test", DateOfBirth = new DateOnly(1995, 5, 5) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info1 = new InsuranceInfo
        {
            Provider = "A",
            PolicyNumber = "SAME-POL",
            ValidUntil = DateTime.UtcNow.AddYears(1),
            PatientId = p.Id
        };
        _context.InsuranceInfos.Add(info1);
        await _context.SaveChangesAsync();

        var p2 = new Patient { FirstName = "Ins2", LastName = "Test2", DateOfBirth = new DateOnly(1996, 6, 6) };
        _context.Patients.Add(p2);
        await _context.SaveChangesAsync();

        var info2 = new InsuranceInfo
        {
            Provider = "B",
            PolicyNumber = "SAME-POL",
            ValidUntil = DateTime.UtcNow.AddYears(1),
            PatientId = p2.Id
        };
        _context.InsuranceInfos.Add(info2);

        await Assert.ThrowsAsync<DbUpdateException>(() => _context.SaveChangesAsync());
    }

    // ─── Cascade delete: Patient → Checkups ────────────────────

    [Fact]
    public async Task CascadeDelete_PatientDeletesCheckups()
    {
        var p = new Patient { FirstName = "Cascade", LastName = "Test", DateOfBirth = new DateOnly(1980, 1, 1) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var checkup = new Checkup
        {
            PatientId = p.Id,
            CheckupType = CheckupType.GP,
            CheckupDate = DateTime.UtcNow
        };
        _context.Checkups.Add(checkup);
        await _context.SaveChangesAsync();

        _context.Patients.Remove(p);
        await _context.SaveChangesAsync();

        var deletedCheckup = await _context.Checkups.FindAsync(checkup.Id);
        Assert.Null(deletedCheckup);
    }

    // ─── Restrict delete: Medication referenced by Prescription ─

    [Fact]
    public async Task RestrictDelete_MedicationReferencedByPrescription_Fails()
    {
        // Seed data has Aspirin (Id=1) prescribed to Patient 1
        var result = await _medRepo.DeleteAsync(1);
        Assert.False(result);
    }

    // ─── Float storage (BodyTemperature) ───────────────────────

    [Fact]
    public async Task FloatBodyTemperature_PersistsCorrectly()
    {
        var p = new Patient { FirstName = "Temp", LastName = "Test", DateOfBirth = new DateOnly(1990, 1, 1) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var checkup = new Checkup
        {
            PatientId = p.Id,
            CheckupType = CheckupType.GP,
            CheckupDate = DateTime.UtcNow,
            BodyTemperature = 98.6f
        };
        _context.Checkups.Add(checkup);
        await _context.SaveChangesAsync();

        var fromDb = await _context.Checkups.FindAsync(checkup.Id);
        Assert.NotNull(fromDb);
        Assert.NotNull(fromDb!.BodyTemperature);
        Assert.Equal(98.6f, fromDb.BodyTemperature!.Value, precision: 1);
    }

    // ─── DEFAULT constraint: CheckupDate ───────────────────────

    [Fact]
    public async Task CheckupDate_DefaultValue_IsPopulatedByDatabase()
    {
        var p = new Patient { FirstName = "DefDate", LastName = "Test", DateOfBirth = new DateOnly(2000, 1, 1) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var beforeInsert = DateTime.UtcNow;

        var checkup = new Checkup
        {
            PatientId = p.Id,
            CheckupType = CheckupType.GP
            // CheckupDate NOT set — should default to NOW() at the database level
        };
        _context.Checkups.Add(checkup);
        await _context.SaveChangesAsync();

        var fromDb = await _context.Checkups.FindAsync(checkup.Id);
        Assert.NotNull(fromDb);
        Assert.NotEqual(default(DateTime), fromDb!.CheckupDate);
        // Should be within 10 seconds of beforeInsert
        Assert.True((beforeInsert - fromDb.CheckupDate).Duration() < TimeSpan.FromSeconds(10));
    }

    // ─── DEFAULT constraint: StartDate ─────────────────────────

    [Fact]
    public async Task PrescriptionStartDate_DefaultValue_IsPopulatedByDatabase()
    {
        var p = new Patient { FirstName = "RxDate", LastName = "Test", DateOfBirth = new DateOnly(1995, 3, 3) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var med = new Medication { Name = "DefDateMed", Price = 5.00m };
        _context.Medications.Add(med);
        await _context.SaveChangesAsync();

        var beforeInsert = DateTime.UtcNow;

        var rx = new Prescription
        {
            PatientId = p.Id,
            MedicationId = med.Id,
            Dosage = "10mg daily"
            // StartDate NOT set — should default to NOW()
        };
        _context.Prescriptions.Add(rx);
        await _context.SaveChangesAsync();

        var fromDb = await _context.Prescriptions.FindAsync(rx.Id);
        Assert.NotNull(fromDb);
        Assert.NotEqual(default(DateTime), fromDb!.StartDate);
        Assert.True((beforeInsert - fromDb.StartDate).Duration() < TimeSpan.FromSeconds(10));
    }
}

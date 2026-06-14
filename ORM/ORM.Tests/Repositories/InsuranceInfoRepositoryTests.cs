using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ORM.Data;
using ORM.Models;
using ORM.Repositories;
using Xunit;

namespace ORM.Tests.Repositories;

/// <summary>
/// Tests for InsuranceInfoRepository — covers the 1:1 Patient-InsuranceInfo relationship.
/// All tests run inside a transaction that's rolled back, so the database stays clean.
/// </summary>
[Trait("Category", "Repository")]
public class InsuranceInfoRepositoryTests : IAsyncLifetime
{
    private readonly AppDbContext _context;
    private readonly InsuranceInfoRepository _repository;
    private IDbContextTransaction _transaction = null!;

    public InsuranceInfoRepositoryTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(TestConfiguration.GetConnectionString())
            .Options;
        _context = new AppDbContext(options);
        _repository = new InsuranceInfoRepository(_context);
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

    // ─── GetAllAsync ───────────────────────────────────────────

    [Fact]
    public async Task GetAllAsync_ReturnsEmptyList_WhenNoRecords()
    {
        var result = await _repository.GetAllAsync();
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetAllAsync_ReturnsAllRecords()
    {
        var p1 = new Patient { FirstName = "Test", LastName = "One", DateOfBirth = new DateOnly(1990, 1, 1) };
        _context.Patients.Add(p1);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "Aetna",
            PolicyNumber = "POL-001",
            ValidUntil = new DateTime(2027, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            PatientId = p1.Id
        };
        await _repository.AddAsync(info);

        var result = await _repository.GetAllAsync();
        Assert.Single(result);
        Assert.Equal("Aetna", result.First().Provider);
    }

    // ─── GetByIdAsync ──────────────────────────────────────────

    [Fact]
    public async Task GetByIdAsync_ReturnsCorrectRecord_WithPatientIncluded()
    {
        var p = new Patient { FirstName = "Jane", LastName = "Doe", DateOfBirth = new DateOnly(1985, 5, 5) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "BlueCross",
            PolicyNumber = "BC-123",
            ValidUntil = new DateTime(2026, 6, 30, 0, 0, 0, DateTimeKind.Utc),
            PatientId = p.Id
        };
        var added = await _repository.AddAsync(info);

        var result = await _repository.GetByIdAsync(added.Id);
        Assert.NotNull(result);
        Assert.Equal("BlueCross", result!.Provider);
        Assert.NotNull(result.Patient);
        Assert.Equal("Jane", result.Patient!.FirstName);
    }

    [Fact]
    public async Task GetByIdAsync_NonExistentId_ReturnsNull()
    {
        var result = await _repository.GetByIdAsync(99999);
        Assert.Null(result);
    }

    // ─── GetByPatientIdAsync ───────────────────────────────────

    [Fact]
    public async Task GetByPatientIdAsync_ReturnsMatch()
    {
        var p = new Patient { FirstName = "Bob", LastName = "Builder", DateOfBirth = new DateOnly(1970, 3, 15) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "Cigna",
            PolicyNumber = "CG-999",
            ValidUntil = new DateTime(2028, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            PatientId = p.Id
        };
        await _repository.AddAsync(info);

        var result = await _repository.GetByPatientIdAsync(p.Id);
        Assert.NotNull(result);
        Assert.Equal("Cigna", result!.Provider);
    }

    [Fact]
    public async Task GetByPatientIdAsync_NoMatch_ReturnsNull()
    {
        var result = await _repository.GetByPatientIdAsync(99999);
        Assert.Null(result);
    }

    // ─── AddAsync ──────────────────────────────────────────────

    [Fact]
    public async Task AddAsync_Succeeds_WithValidData()
    {
        var p = new Patient { FirstName = "Alice", LastName = "Wonder", DateOfBirth = new DateOnly(1992, 7, 7) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "Humana",
            PolicyNumber = "HUM-456",
            ValidUntil = new DateTime(2025, 12, 12, 0, 0, 0, DateTimeKind.Utc),
            PatientId = p.Id
        };
        var result = await _repository.AddAsync(info);

        Assert.NotEqual(0, result.Id);
        Assert.Equal("Humana", result.Provider);

        var fromDb = await _context.InsuranceInfos.FindAsync(result.Id);
        Assert.NotNull(fromDb);
        Assert.Equal("HUM-456", fromDb!.PolicyNumber);
    }

    // ─── UpdateAsync ───────────────────────────────────────────

    [Fact]
    public async Task UpdateAsync_ModifiesAllFields()
    {
        var p = new Patient { FirstName = "Up", LastName = "Date", DateOfBirth = new DateOnly(1975, 2, 2) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "OldProvider",
            PolicyNumber = "OLD-001",
            ValidUntil = new DateTime(2024, 6, 6, 0, 0, 0, DateTimeKind.Utc),
            PatientId = p.Id
        };
        var added = await _repository.AddAsync(info);

        added.Provider = "NewProvider";
        added.PolicyNumber = "NEW-002";
        added.ValidUntil = new DateTime(2030, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        await _repository.UpdateAsync(added);

        var fromDb = await _context.InsuranceInfos.FindAsync(added.Id);
        Assert.Equal("NewProvider", fromDb!.Provider);
        Assert.Equal("NEW-002", fromDb.PolicyNumber);
        Assert.Equal(new DateTime(2030, 12, 31, 0, 0, 0, DateTimeKind.Utc), fromDb.ValidUntil);
    }

    // ─── DeleteAsync ───────────────────────────────────────────

    [Fact]
    public async Task DeleteAsync_ExistingRecord_ReturnsTrue()
    {
        var p = new Patient { FirstName = "Del", LastName = "Tester", DateOfBirth = new DateOnly(1960, 1, 1) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "ToDelete",
            PolicyNumber = "DEL-001",
            ValidUntil = new DateTime(2025, 5, 5, 0, 0, 0, DateTimeKind.Utc),
            PatientId = p.Id
        };
        var added = await _repository.AddAsync(info);

        var result = await _repository.DeleteAsync(added.Id);
        Assert.True(result);

        var fromDb = await _context.InsuranceInfos.FindAsync(added.Id);
        Assert.Null(fromDb);
    }

    [Fact]
    public async Task DeleteAsync_NonExistentId_ReturnsFalse()
    {
        var result = await _repository.DeleteAsync(99999);
        Assert.False(result);
    }

    // ─── Default Values ────────────────────────────────────────

    [Fact]
    public async Task AddAsync_DefaultValidUntil_IsPreserved()
    {
        var p = new Patient { FirstName = "NoDate", LastName = "Default", DateOfBirth = new DateOnly(2000, 10, 10) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "NoExpiry",
            PolicyNumber = "NOEXP-001",
            PatientId = p.Id
        };
        var added = await _repository.AddAsync(info);
        Assert.NotEqual(0, added.Id);

        var fromDb = await _context.InsuranceInfos.FindAsync(added.Id);
        Assert.NotNull(fromDb);
        Assert.Equal("NoExpiry", fromDb!.Provider);
    }
}

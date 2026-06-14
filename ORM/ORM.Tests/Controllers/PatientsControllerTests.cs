using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ORM.Controllers;
using ORM.Data;
using ORM.Models;
using ORM.Repositories;
using Xunit;

namespace ORM.Tests.Controllers;

/// <summary>
/// Tests for PatientsController — verifies HTTP-level behavior using the
/// real database so we test the full pipeline: controller → repository → EF Core.
/// All tests run inside a transaction that's rolled back.
/// </summary>
[Trait("Category", "Controller")]
public class PatientsControllerTests : IAsyncLifetime
{
    private readonly AppDbContext _context;
    private readonly PatientsController _controller;
    private IDbContextTransaction _transaction = null!;

    public PatientsControllerTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(TestConfiguration.GetConnectionString())
            .Options;
        _context = new AppDbContext(options);
        var repo = new PatientRepository(_context);
        _controller = new PatientsController(repo);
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

    // ─── GetAll ────────────────────────────────────────────────

    [Fact]
    public async Task GetAll_ReturnsOk_WithOrderedPatients()
    {
        var result = await _controller.GetAll();
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var patients = Assert.IsAssignableFrom<IEnumerable<Patient>>(okResult.Value);
        var list = patients.ToList();
        for (int i = 1; i < list.Count; i++)
        {
            var prev = list[i - 1];
            var curr = list[i];
            Assert.True(
                string.Compare(prev.LastName, curr.LastName, StringComparison.Ordinal) <= 0);
        }
    }

    // ─── GetById ───────────────────────────────────────────────

    [Fact]
    public async Task GetById_Existing_ReturnsOk()
    {
        var result = await _controller.GetById(1);
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var patient = Assert.IsType<Patient>(okResult.Value);
        Assert.Equal("Jonathan", patient.FirstName);
    }

    [Fact]
    public async Task GetById_NonExistent_ReturnsNotFound()
    {
        var result = await _controller.GetById(99999);
        Assert.IsType<NotFoundResult>(result.Result);
    }

    // ─── GetDetails ────────────────────────────────────────────

    [Fact]
    public async Task GetDetails_IncludesCheckupsAndPrescriptions()
    {
        var result = await _controller.GetByIdWithDetails(1);
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var patient = Assert.IsType<Patient>(okResult.Value);
        Assert.NotNull(patient.Checkups);
        Assert.NotNull(patient.Prescriptions);
        Assert.NotEmpty(patient.Checkups);
        Assert.NotEmpty(patient.Prescriptions);
    }

    // ─── Create ────────────────────────────────────────────────

    [Fact]
    public async Task Create_ValidPatient_ReturnsCreated()
    {
        var newPatient = new Patient
        {
            FirstName = "New",
            LastName = "ControllerTest",
            DateOfBirth = new DateOnly(2000, 1, 1)
        };
        var result = await _controller.Create(newPatient);
        var createdResult = Assert.IsType<CreatedAtActionResult>(result.Result);
        var patient = Assert.IsType<Patient>(createdResult.Value);
        Assert.NotEqual(0, patient.Id);
        Assert.Equal("New", patient.FirstName);
    }

    // ─── Delete ────────────────────────────────────────────────

    [Fact]
    public async Task Delete_Existing_ReturnsNoContent()
    {
        var p = new Patient { FirstName = "ToDelete", LastName = "Ctrl", DateOfBirth = new DateOnly(1970, 1, 1) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var result = await _controller.Delete(p.Id);
        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task Delete_NonExistent_ReturnsNotFound()
    {
        var result = await _controller.Delete(99999);
        Assert.IsType<NotFoundResult>(result);
    }
}

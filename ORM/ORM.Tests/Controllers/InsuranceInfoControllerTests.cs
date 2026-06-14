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
/// Tests for InsuranceInfoController — covers all CRUD endpoints
/// and the 1:1 Patient-InsuranceInfo relationship through the HTTP layer.
/// All tests run inside a transaction that's rolled back.
/// </summary>
[Trait("Category", "Controller")]
public class InsuranceInfoControllerTests : IAsyncLifetime
{
    private readonly AppDbContext _context;
    private readonly InsuranceInfoController _controller;
    private IDbContextTransaction _transaction = null!;

    public InsuranceInfoControllerTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(TestConfiguration.GetConnectionString())
            .Options;
        _context = new AppDbContext(options);
        var repo = new InsuranceInfoRepository(_context);
        _controller = new InsuranceInfoController(repo);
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
    public async Task GetAll_ReturnsOk_WhenEmpty()
    {
        var result = await _controller.GetAll();
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsAssignableFrom<IEnumerable<InsuranceInfo>>(okResult.Value);
        Assert.Empty(items);
    }

    [Fact]
    public async Task GetAll_ReturnsRecords_WhenPopulated()
    {
        var p = new Patient { FirstName = "Multi", LastName = "GetAllTest", DateOfBirth = new DateOnly(1985, 3, 3) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "AllTest", PolicyNumber = "ALL-001",
            ValidUntil = DateTime.UtcNow.AddYears(1), PatientId = p.Id
        };
        _context.InsuranceInfos.Add(info);
        await _context.SaveChangesAsync();

        var result = await _controller.GetAll();
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsAssignableFrom<IEnumerable<InsuranceInfo>>(okResult.Value);
        Assert.Single(items);
    }

    // ─── GetById ───────────────────────────────────────────────

    [Fact]
    public async Task GetById_Existing_ReturnsOk_WithPatient()
    {
        var p = new Patient { FirstName = "Ctrl", LastName = "Ins", DateOfBirth = new DateOnly(1990, 5, 5) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "TestIns", PolicyNumber = "CTRL-001",
            ValidUntil = DateTime.UtcNow.AddYears(1), PatientId = p.Id
        };
        _context.InsuranceInfos.Add(info);
        await _context.SaveChangesAsync();

        var result = await _controller.GetById(info.Id);
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var item = Assert.IsType<InsuranceInfo>(okResult.Value);
        Assert.Equal("TestIns", item.Provider);
    }

    [Fact]
    public async Task GetById_NonExistent_ReturnsNotFound()
    {
        var result = await _controller.GetById(99999);
        Assert.IsType<NotFoundResult>(result.Result);
    }

    // ─── GetByPatientId ────────────────────────────────────────

    [Fact]
    public async Task GetByPatientId_ReturnsOk_WhenMatch()
    {
        var p = new Patient { FirstName = "ByPat", LastName = "Test", DateOfBirth = new DateOnly(1988, 8, 8) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "PatientIns", PolicyNumber = "BYPAT-001",
            ValidUntil = DateTime.UtcNow.AddYears(1), PatientId = p.Id
        };
        _context.InsuranceInfos.Add(info);
        await _context.SaveChangesAsync();

        var result = await _controller.GetByPatientId(p.Id);
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var item = Assert.IsType<InsuranceInfo>(okResult.Value);
        Assert.Equal(p.Id, item.PatientId);
    }

    [Fact]
    public async Task GetByPatientId_NoMatch_ReturnsNotFound()
    {
        var result = await _controller.GetByPatientId(99999);
        Assert.IsType<NotFoundResult>(result.Result);
    }

    // ─── Create ────────────────────────────────────────────────

    [Fact]
    public async Task Create_Valid_ReturnsCreated()
    {
        var p = new Patient { FirstName = "Create", LastName = "InsCtrl", DateOfBirth = new DateOnly(1977, 7, 7) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var newInfo = new InsuranceInfo
        {
            Provider = "NewIns", PolicyNumber = "NEW-001",
            ValidUntil = DateTime.UtcNow.AddYears(2), PatientId = p.Id
        };
        var result = await _controller.Create(newInfo);
        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        var item = Assert.IsType<InsuranceInfo>(created.Value);
        Assert.NotEqual(0, item.Id);
        Assert.Equal("NewIns", item.Provider);
    }

    // ─── Update ────────────────────────────────────────────────

    [Fact]
    public async Task Update_Existing_ReturnsNoContent()
    {
        var p = new Patient { FirstName = "Upd", LastName = "InsCtrl", DateOfBirth = new DateOnly(1966, 6, 6) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "OldProv", PolicyNumber = "UPD-001",
            ValidUntil = DateTime.UtcNow.AddYears(1), PatientId = p.Id
        };
        _context.InsuranceInfos.Add(info);
        await _context.SaveChangesAsync();

        info.Provider = "UpdatedProv";
        var result = await _controller.Update(info.Id, info);
        Assert.IsType<NoContentResult>(result);
    }

    // ─── Delete ────────────────────────────────────────────────

    [Fact]
    public async Task Delete_Existing_ReturnsNoContent()
    {
        var p = new Patient { FirstName = "Del", LastName = "InsCtrl", DateOfBirth = new DateOnly(1955, 5, 5) };
        _context.Patients.Add(p);
        await _context.SaveChangesAsync();

        var info = new InsuranceInfo
        {
            Provider = "ToDelete", PolicyNumber = "DEL-C-001",
            ValidUntil = DateTime.UtcNow.AddYears(1), PatientId = p.Id
        };
        _context.InsuranceInfos.Add(info);
        await _context.SaveChangesAsync();

        var result = await _controller.Delete(info.Id);
        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task Delete_NonExistent_ReturnsNotFound()
    {
        var result = await _controller.Delete(99999);
        Assert.IsType<NotFoundResult>(result);
    }
}

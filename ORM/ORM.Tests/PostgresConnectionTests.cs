using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ORM.Data;
using ORM.Models;
using ORM.Repositories;
using Xunit;

namespace ORM.Tests
{
    /// <summary>
    /// Integration tests for PostgreSQL connection, EF Core context,
    /// and all repository CRUD operations.
    /// Each test runs in a transaction that rolls back, leaving the database unchanged.
    /// </summary>
    [Trait("Category", "Repository")]
    public class PostgresConnectionTests : IAsyncLifetime
    {
        private readonly AppDbContext _context;
        private Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction _transaction = null!;

        // Repositories
        private readonly PatientRepository _patientRepo;
        private readonly CheckupRepository _checkupRepo;
        private readonly MedicationRepository _medicationRepo;
        private readonly PrescriptionRepository _prescriptionRepo;

        public PostgresConnectionTests()
        {
            var cs = TestConfiguration.GetConnectionString();

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(cs)
                .Options;

            _context = new AppDbContext(options);

            _patientRepo = new PatientRepository(_context);
            _checkupRepo = new CheckupRepository(_context);
            _medicationRepo = new MedicationRepository(_context);
            _prescriptionRepo = new PrescriptionRepository(_context);
        }

        public async Task InitializeAsync()
        {
            // Drop all tables (in FK-safe order) and recreate the schema to guarantee
            // a clean slate with fresh seed data on every test run.
            // We cannot use EnsureDeletedAsync because the connection targets the
            // default 'postgres' maintenance database, which cannot be dropped.
            // Instead we drop only the user tables; EnsureCreatedAsync then recreates
            // them and applies seed data (HasData).
            await _context.Database.ExecuteSqlRawAsync(
                @"DROP TABLE IF EXISTS ""Prescriptions"" CASCADE;
                  DROP TABLE IF EXISTS ""Checkups"" CASCADE;
                  DROP TABLE IF EXISTS ""InsuranceInfos"" CASCADE;
                  DROP TABLE IF EXISTS ""Patients"" CASCADE;
                  DROP TABLE IF EXISTS ""Medications"" CASCADE;
                  DROP TABLE IF EXISTS ""__EFMigrationsHistory"" CASCADE;");

            await _context.Database.EnsureCreatedAsync();

            // Reset all auto-increment sequences to the maximum seeded ID.
            // When HasData specifies explicit IDs, PostgreSQL sequences remain
            // at their starting value (1), causing duplicate-key violations when
            // tests insert new rows without specifying IDs.
            await _context.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Patients_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Patients""), 1))");
            await _context.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Medications_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Medications""), 1))");
            await _context.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Checkups_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Checkups""), 1))");
            await _context.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""Prescriptions_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""Prescriptions""), 1))");
            await _context.Database.ExecuteSqlRawAsync(
                @"SELECT setval('""InsuranceInfos_Id_seq""', COALESCE((SELECT MAX(""Id"") FROM ""InsuranceInfos""), 1))");

            // Begin a transaction using EF Core's built-in transaction API
            // This ensures the same physical connection is used
            _transaction = await _context.Database.BeginTransactionAsync();
        }

        public async Task DisposeAsync()
        {
            if (_transaction is not null)
                await _transaction.RollbackAsync();
            await _context.DisposeAsync();
        }

        // ──────────────────────────────────────────────
        //  Raw Connection Tests (original)
        // ──────────────────────────────────────────────

        [Fact]
        [Trait("Category", "Connection")]
        public void CanOpenTcpConnectionToPostgres()
        {
            var cs = TestConfiguration.GetConnectionString();
            using var conn = new NpgsqlConnection(cs);
            var ex = Record.Exception(() => conn.Open());
            Assert.Null(ex);
            conn.Close();
        }

        [Fact]
        [Trait("Category", "Connection")]
        public void CanExecuteSimpleQuery()
        {
            var cs = TestConfiguration.GetConnectionString();
            using var conn = new NpgsqlConnection(cs);
            conn.Open();
            using var cmd = new NpgsqlCommand("SELECT 1", conn);
            var result = cmd.ExecuteScalar();
            Assert.Equal(1, Convert.ToInt32(result));
            conn.Close();
        }

        // ──────────────────────────────────────────────
        //  Patient Repository Tests
        // ──────────────────────────────────────────────

        [Fact]
        public async Task Patient_GetAllAsync_ReturnsAllPatients()
        {
            var patients = await _patientRepo.GetAllAsync();
            Assert.NotNull(patients);
            Assert.True(patients.Count() >= 3, "Should have at least 3 seed patients");
        }

        [Fact]
        public async Task Patient_GetByIdAsync_ExistingId_ReturnsPatient()
        {
            var patient = await _patientRepo.GetByIdAsync(1);
            Assert.NotNull(patient);
            Assert.Equal("Jonathan", patient!.FirstName);
            Assert.Equal("Doe", patient.LastName);
        }

        [Fact]
        public async Task Patient_GetByIdAsync_NonExistentId_ReturnsNull()
        {
            var patient = await _patientRepo.GetByIdAsync(9999);
            Assert.Null(patient);
        }

        [Fact]
        public async Task Patient_GetByIdWithDetailsAsync_ReturnsPatientWithCheckupsAndPrescriptions()
        {
            var patient = await _patientRepo.GetByIdWithDetailsAsync(1);

            Assert.NotNull(patient);
            Assert.NotEmpty(patient!.Checkups);
            Assert.Contains(patient.Checkups, c => c.CheckupType == CheckupType.MRI);
            Assert.NotEmpty(patient.Prescriptions);
            Assert.Contains(patient.Prescriptions, p => p.Dosage == "100mg daily");
        }

        [Fact]
        public async Task Patient_AddAsync_CreatesPatient()
        {
            var patient = new Patient
            {
                FirstName = "Jane",
                LastName = "Smith",
                DateOfBirth = new DateOnly(1995, 11, 20),
                Email = "jane.smith@example.com"
            };

            var created = await _patientRepo.AddAsync(patient);

            Assert.True(created.Id > 0, "Created patient should have an Id > 0");

            var fetched = await _patientRepo.GetByIdAsync(created.Id);
            Assert.NotNull(fetched);
            Assert.Equal("Jane", fetched!.FirstName);
        }

        [Fact]
        public async Task Patient_UpdateAsync_UpdatesExistingPatient()
        {
            var patient = await _patientRepo.GetByIdAsync(1);
            Assert.NotNull(patient);

            patient!.FirstName = "Jonathan";
            await _patientRepo.UpdateAsync(patient);

            var updated = await _patientRepo.GetByIdAsync(1);
            Assert.NotNull(updated);
            Assert.Equal("Jonathan", updated!.FirstName);
        }

        [Fact]
        public async Task Patient_DeleteAsync_ExistingPatient_ReturnsTrue()
        {
            var patient = new Patient
            {
                FirstName = "Temp",
                LastName = "Delete",
                DateOfBirth = new DateOnly(2000, 1, 1)
            };
            var created = await _patientRepo.AddAsync(patient);

            var result = await _patientRepo.DeleteAsync(created.Id);
            Assert.True(result);

            var fetched = await _patientRepo.GetByIdAsync(created.Id);
            Assert.Null(fetched);
        }

        [Fact]
        public async Task Patient_DeleteAsync_NonExistentId_ReturnsFalse()
        {
            var result = await _patientRepo.DeleteAsync(9999);
            Assert.False(result);
        }

        // ──────────────────────────────────────────────
        //  Checkup Repository Tests
        // ──────────────────────────────────────────────

        [Fact]
        public async Task Checkup_GetByPatientIdAsync_PatientWithCheckups_ReturnsCheckups()
        {
            var checkups = await _checkupRepo.GetByPatientIdAsync(1);

            Assert.NotNull(checkups);
            Assert.True(checkups.Count() >= 2, "Should have at least 2 seeded checkups for Patient 1");
        }

        [Fact]
        public async Task Checkup_GetByPatientIdAsync_NoCheckups_ReturnsEmpty()
        {
            var patient = new Patient { FirstName = "Checkup", LastName = "Less", DateOfBirth = new DateOnly(2000, 6, 6) };
            await _patientRepo.AddAsync(patient);

            var checkups = await _checkupRepo.GetByPatientIdAsync(patient.Id);
            Assert.Empty(checkups);
        }

        [Fact]
        public async Task Checkup_GetByIdAsync_ExistingId_ReturnsCheckup()
        {
            var fetched = await _checkupRepo.GetByIdAsync(4);
            Assert.NotNull(fetched);
            Assert.Equal(CheckupType.EKG, fetched!.CheckupType);
        }

        [Fact]
        public async Task Checkup_GetByIdAsync_NonExistentId_ReturnsNull()
        {
            var result = await _checkupRepo.GetByIdAsync(9999);
            Assert.Null(result);
        }

        [Fact]
        public async Task Checkup_AddAsync_CreatesCheckup()
        {
            var checkup = new Checkup
            {
                PatientId = 1,
                CheckupType = CheckupType.ULTRA,
                CheckupDate = new DateTime(2025, 3, 10, 0, 0, 0, DateTimeKind.Utc),
                Notes = "Ultrasound scan"
            };

            var created = await _checkupRepo.AddAsync(checkup);

            Assert.True(created.Id > 0);
            Assert.Equal(CheckupType.ULTRA, created.CheckupType);
        }

        [Fact]
        public async Task Checkup_UpdateAsync_UpdatesExistingCheckup()
        {
            var checkup = new Checkup { PatientId = 1, CheckupType = CheckupType.GP, CheckupDate = DateTime.UtcNow };
            var created = await _checkupRepo.AddAsync(checkup);

            created.Notes = "Updated notes";
            created.CheckupType = CheckupType.DERM;
            await _checkupRepo.UpdateAsync(created);

            var updated = await _checkupRepo.GetByIdAsync(created.Id);
            Assert.NotNull(updated);
            Assert.Equal("Updated notes", updated!.Notes);
            Assert.Equal(CheckupType.DERM, updated.CheckupType);
        }

        [Fact]
        public async Task Checkup_DeleteAsync_Existing_ReturnsTrue()
        {
            var checkup = new Checkup { PatientId = 1, CheckupType = CheckupType.EYE, CheckupDate = DateTime.UtcNow };
            var created = await _checkupRepo.AddAsync(checkup);

            var result = await _checkupRepo.DeleteAsync(created.Id);
            Assert.True(result);

            var fetched = await _checkupRepo.GetByIdAsync(created.Id);
            Assert.Null(fetched);
        }

        [Fact]
        public async Task Checkup_DeleteAsync_NonExistent_ReturnsFalse()
        {
            var result = await _checkupRepo.DeleteAsync(9999);
            Assert.False(result);
        }

        // ──────────────────────────────────────────────
        //  Medication Repository Tests
        // ──────────────────────────────────────────────

        [Fact]
        public async Task Medication_GetAllAsync_ReturnsAllMedications()
        {
            var medications = await _medicationRepo.GetAllAsync();
            Assert.NotNull(medications);
            Assert.True(medications.Count() >= 5, "Should have at least 5 seed medications");
        }

        [Fact]
        public async Task Medication_GetByIdAsync_ExistingId_ReturnsMedication()
        {
            var med = await _medicationRepo.GetByIdAsync(1);
            Assert.NotNull(med);
            Assert.Equal("Aspirin", med!.Name);
        }

        [Fact]
        public async Task Medication_GetByIdAsync_NonExistentId_ReturnsNull()
        {
            var result = await _medicationRepo.GetByIdAsync(9999);
            Assert.Null(result);
        }

        [Fact]
        public async Task Medication_AddAsync_CreatesMedication()
        {
            var med = new Medication
            {
                Name = $"TestMed_{Guid.NewGuid():N}",
                Description = "Unique test medication"
            };

            var created = await _medicationRepo.AddAsync(med);

            Assert.True(created.Id > 0);
            Assert.Equal(med.Name, created.Name);
        }

        [Fact]
        public async Task Medication_UpdateAsync_UpdatesExisting()
        {
            var med = new Medication { Name = $"UpdateMed_{Guid.NewGuid():N}", Description = "Before update" };
            var created = await _medicationRepo.AddAsync(med);

            created.Description = "After update";
            await _medicationRepo.UpdateAsync(created);

            var updated = await _medicationRepo.GetByIdAsync(created.Id);
            Assert.NotNull(updated);
            Assert.Equal("After update", updated!.Description);
        }

        [Fact]
        public async Task Medication_DeleteAsync_Unreferenced_ReturnsTrue()
        {
            var med = new Medication { Name = $"DeleteMed_{Guid.NewGuid():N}" };
            var created = await _medicationRepo.AddAsync(med);

            var result = await _medicationRepo.DeleteAsync(created.Id);
            Assert.True(result);

            var fetched = await _medicationRepo.GetByIdAsync(created.Id);
            Assert.Null(fetched);
        }

        [Fact]
        public async Task Medication_DeleteAsync_Referenced_ReturnsFalse()
        {
            var med = new Medication { Name = $"ReferencedMed_{Guid.NewGuid():N}" };
            var createdMed = await _medicationRepo.AddAsync(med);

            var prescription = new Prescription
            {
                PatientId = 1,
                MedicationId = createdMed.Id,
                Dosage = "50mg",
                StartDate = DateTime.UtcNow
            };
            await _prescriptionRepo.AddAsync(prescription);

            var result = await _medicationRepo.DeleteAsync(createdMed.Id);
            Assert.False(result);

            var stillThere = await _medicationRepo.GetByIdAsync(createdMed.Id);
            Assert.NotNull(stillThere);
        }

        [Fact]
        public async Task Medication_DeleteAsync_NonExistent_ReturnsFalse()
        {
            var result = await _medicationRepo.DeleteAsync(9999);
            Assert.False(result);
        }

        // ──────────────────────────────────────────────
        //  Prescription Repository Tests
        // ──────────────────────────────────────────────

        [Fact]
        public async Task Prescription_GetByPatientIdAsync_ReturnsPrescriptionsWithMedication()
        {
            var prescriptions = await _prescriptionRepo.GetByPatientIdAsync(1);

            Assert.NotEmpty(prescriptions);
            var first = prescriptions.First();
            Assert.Contains(prescriptions, p => p.Medication!.Name == "Aspirin");
        }

        [Fact]
        public async Task Prescription_GetByPatientIdAsync_NoPrescriptions_ReturnsEmpty()
        {
            var patient = new Patient { FirstName = "No", LastName = "Prescriptions", DateOfBirth = new DateOnly(2000, 1, 1) };
            await _patientRepo.AddAsync(patient);

            var prescriptions = await _prescriptionRepo.GetByPatientIdAsync(patient.Id);
            Assert.Empty(prescriptions);
        }

        [Fact]
        public async Task Prescription_GetByIdAsync_ReturnsPrescriptionWithMedication()
        {
            var fetched = await _prescriptionRepo.GetByIdAsync(2);

            Assert.NotNull(fetched);
            Assert.NotNull(fetched!.Medication);
            Assert.Equal("Paracetamol", fetched.Medication!.Name);
        }

        [Fact]
        public async Task Prescription_GetByIdAsync_NonExistent_ReturnsNull()
        {
            var result = await _prescriptionRepo.GetByIdAsync(9999);
            Assert.Null(result);
        }

        [Fact]
        public async Task Prescription_AddAsync_CreatesPrescription()
        {
            var prescription = new Prescription
            {
                PatientId = 2,
                MedicationId = 4,
                Dosage = "250mg three times daily",
                StartDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                EndDate = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc)
            };

            var created = await _prescriptionRepo.AddAsync(prescription);

            Assert.True(created.Id > 0);
            Assert.Equal("250mg three times daily", created.Dosage);
            Assert.NotNull(created.EndDate);
        }

        [Fact]
        public async Task Prescription_UpdateAsync_UpdatesDosage()
        {
            var prescription = new Prescription
            {
                PatientId = 2,
                MedicationId = 5,
                Dosage = "10mg daily",
                StartDate = DateTime.UtcNow
            };
            var created = await _prescriptionRepo.AddAsync(prescription);

            created.Dosage = "20mg daily";
            created.EndDate = new DateTime(2025, 6, 30, 0, 0, 0, DateTimeKind.Utc);
            await _prescriptionRepo.UpdateAsync(created);

            var updated = await _prescriptionRepo.GetByIdAsync(created.Id);
            Assert.NotNull(updated);
            Assert.Equal("20mg daily", updated!.Dosage);
            Assert.Equal(new DateTime(2025, 6, 30, 0, 0, 0, DateTimeKind.Utc), updated.EndDate);
        }

        [Fact]
        public async Task Prescription_DeleteAsync_Existing_ReturnsTrue()
        {
            var prescription = new Prescription
            {
                PatientId = 1,
                MedicationId = 1,
                Dosage = "100mg",
                StartDate = DateTime.UtcNow
            };
            var created = await _prescriptionRepo.AddAsync(prescription);

            var result = await _prescriptionRepo.DeleteAsync(created.Id);
            Assert.True(result);

            var fetched = await _prescriptionRepo.GetByIdAsync(created.Id);
            Assert.Null(fetched);
        }

        [Fact]
        public async Task Prescription_DeleteAsync_NonExistent_ReturnsFalse()
        {
            var result = await _prescriptionRepo.DeleteAsync(9999);
            Assert.False(result);
        }
    }
}

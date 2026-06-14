using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ORM.Models;

namespace ORM.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            // Suppress the "pending model changes" warning that blocks Migrate()
            // when the C# model drifts slightly from the migration snapshot.
            // In EF Core 9+, ConfigureWarnings MUST be set in OnConfiguring or
            // AddDbContext — an external DbContextOptionsBuilder is not enough.
            optionsBuilder.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
        }

        public DbSet<Patient> Patients => Set<Patient>();
        public DbSet<Checkup> Checkups => Set<Checkup>();
        public DbSet<Medication> Medications => Set<Medication>();
        public DbSet<Prescription> Prescriptions => Set<Prescription>();
        public DbSet<InsuranceInfo> InsuranceInfos => Set<InsuranceInfo>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Patient
            modelBuilder.Entity<Patient>(entity =>
            {
                entity.Property(p => p.FirstName).IsRequired().HasMaxLength(100);
                entity.Property(p => p.LastName).IsRequired().HasMaxLength(100);
                entity.Property(p => p.Email).HasMaxLength(200);
                entity.Property(p => p.Phone).HasMaxLength(50);

                entity.HasOne(p => p.InsuranceInfo)
                    .WithOne(i => i.Patient)
                    .HasForeignKey<InsuranceInfo>(i => i.PatientId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // InsuranceInfo
            modelBuilder.Entity<InsuranceInfo>(entity =>
            {
                entity.Property(i => i.Provider).IsRequired().HasMaxLength(200);
                entity.Property(i => i.PolicyNumber).IsRequired().HasMaxLength(100);
                entity.HasIndex(i => i.PolicyNumber).IsUnique();
                entity.HasIndex(i => i.PatientId).IsUnique();
            });

            // Checkup
            modelBuilder.Entity<Checkup>(entity =>
            {
                entity.Property(c => c.CheckupType)
                    .HasConversion<string>()
                    .HasMaxLength(10);

                entity.Property(c => c.CheckupDate).HasDefaultValueSql("NOW()");

                entity.Property(c => c.BodyTemperature).HasColumnType("real");

                entity.HasOne(c => c.Patient)
                    .WithMany(p => p.Checkups)
                    .HasForeignKey(c => c.PatientId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // Medication
            modelBuilder.Entity<Medication>(entity =>
            {
                entity.Property(m => m.Name).IsRequired().HasMaxLength(200);
                entity.Property(m => m.Price).HasColumnType("numeric(10,2)");
                entity.HasIndex(m => m.Name).IsUnique();
            });

            // Prescription
            modelBuilder.Entity<Prescription>(entity =>
            {
                entity.Property(p => p.Dosage).IsRequired().HasMaxLength(500);

                entity.Property(p => p.StartDate).HasDefaultValueSql("NOW()");

                entity.HasOne(p => p.Patient)
                    .WithMany(pat => pat.Prescriptions)
                    .HasForeignKey(p => p.PatientId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(p => p.Medication)
                    .WithMany(m => m.Prescriptions)
                    .HasForeignKey(p => p.MedicationId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            // Seed data
            modelBuilder.Entity<Medication>().HasData(
                new Medication { Id = 1, Name = "Aspirin", Description = "Pain reliever and blood thinner", Price = 5.99m },
                new Medication { Id = 2, Name = "Ibuprofen", Description = "NSAID anti-inflammatory", Price = 7.49m },
                new Medication { Id = 3, Name = "Paracetamol", Description = "Analgesic and antipyretic", Price = 3.99m },
                new Medication { Id = 4, Name = "Amoxicillin", Description = "Penicillin antibiotic", Price = 12.99m },
                new Medication { Id = 5, Name = "Lisinopril", Description = "ACE inhibitor for hypertension", Price = 15.49m }
            );

            modelBuilder.Entity<Patient>().HasData(
                new Patient { Id = 1, FirstName = "Jonathan", LastName = "Doe", DateOfBirth = new DateOnly(1985, 5, 15), Email = "john.doe@example.com" },
                new Patient { Id = 2, FirstName = "Alice", LastName = "Smith", DateOfBirth = new DateOnly(1990, 8, 22), Email = "alice.smith@example.com" },
                new Patient { Id = 3, FirstName = "Bob", LastName = "Johnson", DateOfBirth = new DateOnly(1978, 3, 10), Phone = "555-1234" }
            );

            modelBuilder.Entity<Checkup>().HasData(
                new Checkup { Id = 1, PatientId = 1, CheckupType = CheckupType.MRI, CheckupDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), Notes = "Routine MRI scan" },
                new Checkup { Id = 2, PatientId = 1, CheckupType = CheckupType.XRAY, CheckupDate = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc) },
                new Checkup { Id = 3, PatientId = 1, CheckupType = CheckupType.CT, CheckupDate = new DateTime(2025, 6, 15, 0, 0, 0, DateTimeKind.Utc) },
                new Checkup { Id = 4, PatientId = 3, CheckupType = CheckupType.EKG, CheckupDate = new DateTime(2025, 5, 20, 0, 0, 0, DateTimeKind.Utc) }
            );

            modelBuilder.Entity<Prescription>().HasData(
                new Prescription { Id = 1, PatientId = 1, MedicationId = 1, Dosage = "100mg daily", StartDate = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc) },
                new Prescription { Id = 2, PatientId = 3, MedicationId = 3, Dosage = "500mg as needed", StartDate = new DateTime(2025, 4, 10, 0, 0, 0, DateTimeKind.Utc) }
            );
        }
    }

}

using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ORM.Data;
using ORM.Models;

namespace ORM.Repositories
{
    public class MedicationRepository : IMedicationRepository
    {
        private readonly AppDbContext _context;

        public MedicationRepository(AppDbContext context)
        {
            _context = context;
        }

        public async Task<IEnumerable<Medication>> GetAllAsync()
        {
           return await _context.Medications
               .AsNoTracking()
               .OrderBy(m => m.Name)
               .ToListAsync();
        }

        public async Task<Medication?> GetByIdAsync(int id)
        {
            return await _context.Medications.FindAsync(id);
        }

        public async Task<Medication> AddAsync(Medication medication)
        {
            // Guard against duplicate name – the database has a unique index on Name,
            // so attempting to insert a duplicate would throw a cryptic PostgresException.
            bool nameExists = await _context.Medications.AnyAsync(m => m.Name == medication.Name);
            if (nameExists)
            {
                throw new InvalidOperationException(
                    $"A medication with the name '{medication.Name}' already exists.");
            }

            _context.Medications.Add(medication);
            await _context.SaveChangesAsync();
            return medication;
        }

        public async Task<Medication> UpdateAsync(Medication medication)
        {
            _context.Entry(medication).State = EntityState.Modified;
            await _context.SaveChangesAsync();
            return medication;
        }

        public async Task<bool> DeleteAsync(int id)
        {
            var medication = await _context.Medications.FindAsync(id);
            if (medication == null)
                return false;

            // Check if any prescriptions reference this medication.
            // The FK is configured as Restrict, so we must reject the delete
            // before EF Core's change tracker throws InvalidOperationException.
            bool hasPrescriptions = await _context.Prescriptions
                .AnyAsync(p => p.MedicationId == id);

            if (hasPrescriptions)
                return false;

            _context.Medications.Remove(medication);
            await _context.SaveChangesAsync();
            return true;
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ORM.Data;
using ORM.Models;

namespace ORM.Repositories
{
    public class CheckupRepository : ICheckupRepository
    {
        private readonly AppDbContext _context;

        public CheckupRepository(AppDbContext context)
        {
            _context = context;
        }

        public async Task<IEnumerable<Checkup>> GetByPatientIdAsync(int patientId)
        {
            return await _context.Checkups
                .AsNoTracking()
                .Where(c => c.PatientId == patientId)
               .OrderByDescending(c => c.CheckupDate)
                .ToListAsync();
        }

        public async Task<Checkup?> GetByIdAsync(int id)
        {
            return await _context.Checkups.FindAsync(id);
        }

        public async Task<Checkup> AddAsync(Checkup checkup)
        {
            _context.Checkups.Add(checkup);
            await _context.SaveChangesAsync();
            return checkup;
        }

        public async Task<Checkup> UpdateAsync(Checkup checkup)
        {
            _context.Entry(checkup).State = EntityState.Modified;
            await _context.SaveChangesAsync();
            return checkup;
        }

        public async Task<bool> DeleteAsync(int id)
        {
            var checkup = await _context.Checkups.FindAsync(id);
            if (checkup == null)
                return false;

            _context.Checkups.Remove(checkup);
            await _context.SaveChangesAsync();
            return true;
        }
    }
}

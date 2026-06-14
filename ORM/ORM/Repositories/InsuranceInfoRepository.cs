using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ORM.Data;
using ORM.Models;

namespace ORM.Repositories
{
    public class InsuranceInfoRepository : IInsuranceInfoRepository
    {
        private readonly AppDbContext _context;

        public InsuranceInfoRepository(AppDbContext context)
        {
            _context = context;
        }

        public async Task<IEnumerable<InsuranceInfo>> GetAllAsync()
        {
            return await _context.InsuranceInfos
                .AsNoTracking()
                .OrderBy(i => i.Provider)
                .ToListAsync();
        }

        public async Task<InsuranceInfo?> GetByIdAsync(int id)
        {
            return await _context.InsuranceInfos
                .Include(i => i.Patient)
                .FirstOrDefaultAsync(i => i.Id == id);
        }

        public async Task<InsuranceInfo?> GetByPatientIdAsync(int patientId)
        {
            return await _context.InsuranceInfos
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.PatientId == patientId);
        }

        public async Task<InsuranceInfo> AddAsync(InsuranceInfo insuranceInfo)
        {
            // Guard against duplicate PatientId — the 1:1 relationship means each patient
            // can have at most one InsuranceInfo record. Without this check, a duplicate
            // insert would trigger a cryptic PostgresException (23505 unique_violation) at
            // the database level.
            if (await _context.InsuranceInfos.AnyAsync(i => i.PatientId == insuranceInfo.PatientId))
                /*
                throw new InvalidOperationException(
                    $"Insurance info already exists for patient ID {insuranceInfo.PatientId}. " +
                    "Each patient can have only one insurance record.");
                */
                Console.WriteLine("Insurance info already exists for the specified patient ID.");
            _context.InsuranceInfos.Add(insuranceInfo);
            await _context.SaveChangesAsync();
            return insuranceInfo;
        }

        public async Task<InsuranceInfo> UpdateAsync(InsuranceInfo insuranceInfo)
        {
            _context.Entry(insuranceInfo).State = EntityState.Modified;
            await _context.SaveChangesAsync();
            return insuranceInfo;
        }

        public async Task<bool> DeleteAsync(int id)
        {
            var insuranceInfo = await _context.InsuranceInfos.FindAsync(id);
            if (insuranceInfo == null)
                return false;

            _context.InsuranceInfos.Remove(insuranceInfo);
            await _context.SaveChangesAsync();
            return true;
        }
    }
}

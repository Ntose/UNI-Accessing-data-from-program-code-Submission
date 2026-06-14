using System.Collections.Generic;
using System.Threading.Tasks;
using ORM.Models;

namespace ORM.Repositories
{
    public interface IPrescriptionRepository
    {
        Task<IEnumerable<Prescription>> GetByPatientIdAsync(int patientId);
        Task<Prescription?> GetByIdAsync(int id);
        Task<Prescription> AddAsync(Prescription prescription);
        Task<Prescription> UpdateAsync(Prescription prescription);
        Task<bool> DeleteAsync(int id);
    }
}

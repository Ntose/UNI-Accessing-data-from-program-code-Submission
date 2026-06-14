using System.Collections.Generic;
using System.Threading.Tasks;
using ORM.Models;

namespace ORM.Repositories
{
    public interface IMedicationRepository
    {
        Task<IEnumerable<Medication>> GetAllAsync();
        Task<Medication?> GetByIdAsync(int id);
        Task<Medication> AddAsync(Medication medication);
        Task<Medication> UpdateAsync(Medication medication);
        Task<bool> DeleteAsync(int id);
    }
}

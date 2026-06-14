using System.Collections.Generic;
using System.Threading.Tasks;
using ORM.Models;

namespace ORM.Repositories
{
    public interface ICheckupRepository
    {
        Task<IEnumerable<Checkup>> GetByPatientIdAsync(int patientId);
        Task<Checkup?> GetByIdAsync(int id);
        Task<Checkup> AddAsync(Checkup checkup);
        Task<Checkup> UpdateAsync(Checkup checkup);
        Task<bool> DeleteAsync(int id);
    }
}

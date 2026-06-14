using System.Collections.Generic;
using System.Threading.Tasks;
using ORM.Models;

namespace ORM.Repositories
{
    public interface IInsuranceInfoRepository
    {
        Task<IEnumerable<InsuranceInfo>> GetAllAsync();
        Task<InsuranceInfo?> GetByIdAsync(int id);
        Task<InsuranceInfo?> GetByPatientIdAsync(int patientId);
        Task<InsuranceInfo> AddAsync(InsuranceInfo insuranceInfo);
        Task<InsuranceInfo> UpdateAsync(InsuranceInfo insuranceInfo);
        Task<bool> DeleteAsync(int id);
    }
}

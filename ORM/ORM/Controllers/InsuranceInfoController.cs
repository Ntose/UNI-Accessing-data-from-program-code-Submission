using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using ORM.Models;
using ORM.Repositories;

namespace ORM.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class InsuranceInfoController : ControllerBase
    {
        private readonly IInsuranceInfoRepository _repository;

        public InsuranceInfoController(IInsuranceInfoRepository repository)
        {
            _repository = repository;
        }

        /// <summary>
        /// Get all insurance info records.
        /// </summary>
        [HttpGet]
        public async Task<ActionResult<IEnumerable<InsuranceInfo>>> GetAll()
        {
            var insuranceInfos = await _repository.GetAllAsync();
            return Ok(insuranceInfos);
        }

        /// <summary>
        /// Get insurance info by ID.
        /// </summary>
        [HttpGet("{id}")]
        public async Task<ActionResult<InsuranceInfo>> GetById(int id)
        {
            var insuranceInfo = await _repository.GetByIdAsync(id);
            if (insuranceInfo == null)
                return NotFound();

            return Ok(insuranceInfo);
        }

        /// <summary>
        /// Get insurance info for a specific patient.
        /// </summary>
        [HttpGet("byPatient/{patientId}")]
        public async Task<ActionResult<InsuranceInfo>> GetByPatientId(int patientId)
        {
            var insuranceInfo = await _repository.GetByPatientIdAsync(patientId);
            if (insuranceInfo == null)
                return NotFound();

            return Ok(insuranceInfo);
        }

        /// <summary>
        /// Create new insurance info.
        /// </summary>
        [HttpPost]
        public async Task<ActionResult<InsuranceInfo>> Create([FromBody] InsuranceInfo insuranceInfo)
        {
            try
            {
                var created = await _repository.AddAsync(insuranceInfo);
                return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ex.Message);
            }
        }

        /// <summary>
        /// Update existing insurance info.
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int id, [FromBody] InsuranceInfo insuranceInfo)
        {
            if (id != insuranceInfo.Id)
                return BadRequest("ID mismatch between route and body.");

            var existing = await _repository.GetByIdAsync(id);
            if (existing == null)
                return NotFound();

            await _repository.UpdateAsync(insuranceInfo);
            return NoContent();
        }

        /// <summary>
        /// Delete insurance info.
        /// </summary>
        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            var deleted = await _repository.DeleteAsync(id);
            if (!deleted)
                return NotFound();

            return NoContent();
        }
    }
}

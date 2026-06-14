using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using ORM.Models;
using ORM.Repositories;

namespace ORM.Controllers
{
    [ApiController]
    [Route("patients/{patientId}/checkups")]
    public class CheckupsController : ControllerBase
    {
        private readonly ICheckupRepository _repository;

        public CheckupsController(ICheckupRepository repository)
        {
            _repository = repository;
        }

        /// <summary>
        /// Get all checkups for a patient.
        /// </summary>
        [HttpGet]
        public async Task<ActionResult<IEnumerable<Checkup>>> GetByPatient(int patientId)
        {
            var checkups = await _repository.GetByPatientIdAsync(patientId);
            return Ok(checkups);
        }

        /// <summary>
        /// Get a checkup by ID.
        /// </summary>
        [HttpGet("{id}")]
        public async Task<ActionResult<Checkup>> GetById(int id)
        {
            var checkup = await _repository.GetByIdAsync(id);
            if (checkup == null)
                return NotFound();

            return Ok(checkup);
        }

        /// <summary>
        /// Create a new checkup for a patient.
        /// </summary>
        [HttpPost]
        public async Task<ActionResult<Checkup>> Create(int patientId, [FromBody] Checkup checkup)
        {
            checkup.PatientId = patientId;
            var created = await _repository.AddAsync(checkup);
            return CreatedAtAction(nameof(GetById), new { patientId, id = created.Id }, created);
        }

        /// <summary>
        /// Update an existing checkup.
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int patientId, int id, [FromBody] Checkup checkup)
        {
            if (id != checkup.Id)
                return BadRequest("ID mismatch between route and body.");

            var existing = await _repository.GetByIdAsync(id);
            if (existing == null)
                return NotFound();

            checkup.PatientId = patientId;
            await _repository.UpdateAsync(checkup);
            return NoContent();
        }

        /// <summary>
        /// Delete a checkup.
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

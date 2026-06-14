using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using ORM.Models;
using ORM.Repositories;

namespace ORM.Controllers
{
    [ApiController]
    [Route("medications")]
    public class MedicationsController : ControllerBase
    {
        private readonly IMedicationRepository _repository;

        public MedicationsController(IMedicationRepository repository)
        {
            _repository = repository;
        }

        /// <summary>
        /// Get all medications.
        /// </summary>
        [HttpGet]
        public async Task<ActionResult<IEnumerable<Medication>>> GetAll()
        {
            var medications = await _repository.GetAllAsync();
            return Ok(medications);
        }

        /// <summary>
        /// Get a medication by ID.
        /// </summary>
        [HttpGet("{id}")]
        public async Task<ActionResult<Medication>> GetById(int id)
        {
            var medication = await _repository.GetByIdAsync(id);
            if (medication == null)
                return NotFound();

            return Ok(medication);
        }

        /// <summary>
        /// Create a new medication.
        /// </summary>
        [HttpPost]
        public async Task<ActionResult<Medication>> Create([FromBody] Medication medication)
        {
            try
            {
                var created = await _repository.AddAsync(medication);
                return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ex.Message);
            }
        }

        /// <summary>
        /// Update an existing medication.
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int id, [FromBody] Medication medication)
        {
            if (id != medication.Id)
                return BadRequest("ID mismatch between route and body.");

            var existing = await _repository.GetByIdAsync(id);
            if (existing == null)
                return NotFound();

            await _repository.UpdateAsync(medication);
            return NoContent();
        }

        /// <summary>
        /// Delete a medication. Fails with 409 Conflict if referenced by prescriptions.
        /// </summary>
        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            var existing = await _repository.GetByIdAsync(id);
            if (existing == null)
                return NotFound();

            var deleted = await _repository.DeleteAsync(id);
            if (!deleted)
                return Conflict("Cannot delete medication because it is referenced by existing prescriptions.");

            return NoContent();
        }
    }
}

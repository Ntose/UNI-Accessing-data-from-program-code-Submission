using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using ORM.Models;
using ORM.Repositories;

namespace ORM.Controllers
{
    [ApiController]
    [Route("patients/{patientId}/prescriptions")]
    public class PrescriptionsController : ControllerBase
    {
        private readonly IPrescriptionRepository _repository;

        public PrescriptionsController(IPrescriptionRepository repository)
        {
            _repository = repository;
        }

        /// <summary>
        /// Get all prescriptions for a patient (includes medication details).
        /// </summary>
        [HttpGet]
        public async Task<ActionResult<IEnumerable<Prescription>>> GetByPatient(int patientId)
        {
            var prescriptions = await _repository.GetByPatientIdAsync(patientId);
            return Ok(prescriptions);
        }

        /// <summary>
        /// Get a prescription by ID (includes medication details).
        /// </summary>
        [HttpGet("{id}")]
        public async Task<ActionResult<Prescription>> GetById(int id)
        {
            var prescription = await _repository.GetByIdAsync(id);
            if (prescription == null)
                return NotFound();

            return Ok(prescription);
        }

        /// <summary>
        /// Create a new prescription for a patient.
        /// </summary>
        [HttpPost]
        public async Task<ActionResult<Prescription>> Create(int patientId, [FromBody] Prescription prescription)
        {
            prescription.PatientId = patientId;
            var created = await _repository.AddAsync(prescription);
            return CreatedAtAction(nameof(GetById), new { patientId, id = created.Id }, created);
        }

        /// <summary>
        /// Update an existing prescription.
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int patientId, int id, [FromBody] Prescription prescription)
        {
            if (id != prescription.Id)
                return BadRequest("ID mismatch between route and body.");

            var existing = await _repository.GetByIdAsync(id);
            if (existing == null)
                return NotFound();

            prescription.PatientId = patientId;
            await _repository.UpdateAsync(prescription);
            return NoContent();
        }

        /// <summary>
        /// Delete a prescription.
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

using Microsoft.AspNetCore.Mvc;
using ORM.Models;
using ORM.Repositories;

namespace ORM.Controllers
{
    [ApiController]
    [Route("patients")]
    public class PatientsController : ControllerBase
    {
        private readonly IPatientRepository _patientRepository;

        public PatientsController(IPatientRepository patientRepository)
        {
            _patientRepository = patientRepository;
        }

        /// <summary>
        /// Get all patients.
        /// </summary>
        [HttpGet]
        public async Task<ActionResult<IEnumerable<Patient>>> GetAll()
        {
            var patients = await _patientRepository.GetAllAsync();
            return Ok(patients);
        }

        /// <summary>
        /// Get a patient by ID.
        /// </summary>
        [HttpGet("{id}")]
        public async Task<ActionResult<Patient>> GetById(int id)
        {
            var patient = await _patientRepository.GetByIdAsync(id);
            if (patient == null)
                return NotFound();

            return Ok(patient);
        }

        /// <summary>
        /// Get a patient with checkups and prescriptions details.
        /// </summary>
        [HttpGet("{id}/details")]
        public async Task<ActionResult<Patient>> GetByIdWithDetails(int id)
        {
            var patient = await _patientRepository.GetByIdWithDetailsAsync(id);
            if (patient == null)
                return NotFound();

            return Ok(patient);
        }

        /// <summary>
        /// Create a new patient.
        /// </summary>
        [HttpPost]
        public async Task<ActionResult<Patient>> Create([FromBody] Patient patient)
        {
            var created = await _patientRepository.AddAsync(patient);
            return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
        }

        /// <summary>
        /// Update an existing patient.
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int id, [FromBody] Patient patient)
        {
            if (id != patient.Id)
                return BadRequest("ID mismatch between route and body.");

            var existing = await _patientRepository.GetByIdAsync(id);
            if (existing == null)
                return NotFound();

            await _patientRepository.UpdateAsync(patient);
            return NoContent();
        }

        /// <summary>
        /// Delete a patient.
        /// </summary>
        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            var deleted = await _patientRepository.DeleteAsync(id);
            if (!deleted)
                return NotFound();

            return NoContent();
        }
    }
}

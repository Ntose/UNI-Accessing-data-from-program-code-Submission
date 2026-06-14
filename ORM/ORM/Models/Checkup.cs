using System;

namespace ORM.Models
{
    public class Checkup
    {
        public int Id { get; set; }
        public int PatientId { get; set; }
        public CheckupType CheckupType { get; set; }
        public DateTime CheckupDate { get; set; }
        public string? Notes { get; set; }
        public float? BodyTemperature { get; set; }

        // Navigation property
        public Patient Patient { get; set; } = null!;
    }
}

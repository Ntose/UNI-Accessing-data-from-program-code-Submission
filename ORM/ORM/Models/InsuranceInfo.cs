using System;

namespace ORM.Models
{
    public class InsuranceInfo
    {
        public int Id { get; set; }
        public string Provider { get; set; } = string.Empty;
        public string PolicyNumber { get; set; } = string.Empty;
        public DateTime ValidUntil { get; set; }

        // Foreign key — unique to enforce 1-1
        public int PatientId { get; set; }

        // Navigation property (1-1: each InsuranceInfo belongs to exactly one Patient)
        public Patient Patient { get; set; } = null!;
    }
}

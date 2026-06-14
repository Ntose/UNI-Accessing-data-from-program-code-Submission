using System.Collections.Generic;

namespace ORM.Models
{
    public class Medication
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public decimal Price { get; set; }

        // Navigation property
        public ICollection<Prescription> Prescriptions { get; set; } = new List<Prescription>();
    }
}

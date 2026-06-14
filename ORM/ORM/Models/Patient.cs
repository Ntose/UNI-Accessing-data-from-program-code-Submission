namespace ORM.Models
{
    public class Patient
    {
        public int Id { get; set; }
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public DateOnly DateOfBirth { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }

        // Navigation properties
        public ICollection<Checkup> Checkups { get; set; } = new List<Checkup>();
        public ICollection<Prescription> Prescriptions { get; set; } = new List<Prescription>();
        public InsuranceInfo? InsuranceInfo { get; set; }
    }
}

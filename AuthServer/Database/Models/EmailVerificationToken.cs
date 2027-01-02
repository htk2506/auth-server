using Destructurama.Attributed;
using System.ComponentModel.DataAnnotations;

namespace AuthServer.Database.Models
{
    public class EmailVerificationToken
    {
        [Key]
        public Guid Id { get; set; }

        [Required]
        [LogMasked]
        public string TokenHash { get; set; } = null!;

        [Required]
        public AppUser AppUser { get; set; } = null!;

        [EmailAddress]
        [LogMasked]
        [Required]
        public string Email { get; set; } = null!;

        [Required]
        public DateTimeOffset ExpiresAt { get; set; }
    }
}

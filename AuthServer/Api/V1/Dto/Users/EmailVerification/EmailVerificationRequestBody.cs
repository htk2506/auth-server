using Destructurama.Attributed;
using System.ComponentModel.DataAnnotations;

namespace AuthServer.Api.V1.Dto.Users.EmailVerification
{
    public class EmailVerificationRequestBody
    {
        [EmailAddress]
        [Required]
        [LogMasked]
        public string Email { get; set; } = null!;

        [Required]
        [LogMasked]
        public string EmailVerificationToken { get; set; } = null!;

        [Required]
        public Guid Id { get; set; }
    }
}

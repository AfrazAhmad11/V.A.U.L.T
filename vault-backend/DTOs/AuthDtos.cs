using System.ComponentModel.DataAnnotations;

namespace VaultBackend.DTOs
{
    public class RegisterDto
    {
        [Required, StringLength(40, MinimumLength = 3)]
        public string Username { get; set; } = string.Empty;

        [Required, EmailAddress, StringLength(254)]
        public string Email { get; set; } = string.Empty;

        [Required, MinLength(6), MaxLength(128)]
        public string Password { get; set; } = string.Empty;

        [Required, StringLength(60)]
        public string GameTag { get; set; } = string.Empty;

        [Required, StringLength(80)]
        public string City { get; set; } = string.Empty;

        [Required]
        public string Rank { get; set; } = "Gold";

        [StringLength(150)]
        public string? Institution { get; set; }
    }

    public class LoginDto
    {
        [Required, EmailAddress]
        public string Email { get; set; } = string.Empty;

        [Required]
        public string Password { get; set; } = string.Empty;
    }

    public class AuthResponseDto
    {
        public string Token { get; set; } = string.Empty;
        public int UserId { get; set; }
        public string Username { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string Rank { get; set; } = string.Empty;
        public string City { get; set; } = string.Empty;
        public string GameTag { get; set; } = string.Empty;
        public string? Institution { get; set; }
        public bool IsInstitutionVerified { get; set; }
        public int CampusChampionCount { get; set; }
    }

    public class UpdateProfileDto
    {
        [Required, StringLength(40, MinimumLength = 3)]
        public string Username { get; set; } = string.Empty;

        [Required, StringLength(60)]
        public string GameTag { get; set; } = string.Empty;

        [Required, StringLength(80)]
        public string City { get; set; } = string.Empty;

        [Required]
        public string Rank { get; set; } = string.Empty;

        [StringLength(500)]
        public string Bio { get; set; } = string.Empty;

        [StringLength(150)]
        public string? Institution { get; set; }
    }
}

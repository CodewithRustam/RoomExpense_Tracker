namespace Services.Interfaces
{
    public record EmailValidationResult(bool IsValid, string NormalizedEmail, string? ErrorMessage = null);

    public interface IEmailValidationService
    {
        Task<EmailValidationResult> ValidateEmailAsync(string? email, CancellationToken ct = default);
    }
}

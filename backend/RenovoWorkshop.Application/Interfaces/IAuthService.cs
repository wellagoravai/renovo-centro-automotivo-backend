namespace RenovoWorkshop.Application.Interfaces;

public interface IAuthService
{
    // passwordHash entra no token só como uma impressão digital (ver PasswordStamp):
    // trocar a senha derruba as sessões abertas com a senha antiga.
    string GenerateJwtToken(Guid userId, string username, string role, string? passwordHash = null);
    string PasswordStamp(string passwordHash);
    string HashPassword(string password);
    bool VerifyPassword(string password, string passwordHash);
}

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BCrypt.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using RenovoWorkshop.Application.Interfaces;
using RenovoWorkshop.Domain.Constants;

namespace RenovoWorkshop.Infrastructure.Services;

public class AuthService : IAuthService
{
    public const string PasswordStampClaim = "pwd_stamp";

    // A sessão é renovada pelo site/app enquanto está em uso (POST /api/auth/refresh),
    // então este prazo só vence para quem ficou todo esse tempo sem abrir o sistema.
    private const int DefaultExpirationDays = 7;

    private readonly IConfiguration _configuration;

    public AuthService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public string GenerateJwtToken(Guid userId, string username, string role, string? passwordHash = null)
    {
        var jwtKey = _configuration["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(jwtKey))
            throw new InvalidOperationException("Configuração 'Jwt:Key' não definida. Configure Jwt__Key nas variáveis de ambiente.");
        var key = Encoding.UTF8.GetBytes(jwtKey);
        var tokenHandler = new JwtSecurityTokenHandler();
        var permissions = UserPermissions.ForRole(role);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Name, username),
            new(ClaimTypes.Role, role),
            new("permissions", string.Join(",", permissions))
        };
        if (passwordHash is not null)
            claims.Add(new Claim(PasswordStampClaim, PasswordStamp(passwordHash)));

        var expirationDays = int.TryParse(_configuration["Jwt:ExpirationDays"], out var days) && days > 0 ? days : DefaultExpirationDays;
        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = _configuration["Jwt:Issuer"] ?? "RenovoWorkshop.Api",
            Audience = _configuration["Jwt:Audience"] ?? "RenovoWorkshop.Client",
            Expires = DateTime.UtcNow.AddDays(expirationDays),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
        };

        var token = tokenHandler.CreateToken(tokenDescriptor);
        return tokenHandler.WriteToken(token);
    }

    public string PasswordStamp(string passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)))[..16];

    public string HashPassword(string password)
    {
        return BCrypt.Net.BCrypt.HashPassword(password);
    }

    public bool VerifyPassword(string password, string passwordHash)
    {
        return BCrypt.Net.BCrypt.Verify(password, passwordHash);
    }
}

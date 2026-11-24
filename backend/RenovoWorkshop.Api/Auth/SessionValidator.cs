using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using RenovoWorkshop.Application.Interfaces;
using RenovoWorkshop.Infrastructure.Persistence;
using RenovoWorkshop.Infrastructure.Services;

namespace RenovoWorkshop.Api.Auth;

// O token dura dias, então a assinatura válida não basta: a cada requisição confere se o
// usuário ainda existe, está ativo, tem o mesmo papel e a mesma senha de quando entrou.
// Assim, desativar um funcionário ou trocar a senha dele derruba o acesso na hora.
public static class SessionValidator
{
    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        if (!Guid.TryParse(principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
        {
            context.Fail("Token sem usuário.");
            return;
        }

        var services = context.HttpContext.RequestServices;
        var user = await services.GetRequiredService<RenovoWorkshopDbContext>().Users
            .AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => new { u.Role, u.PasswordHash })
            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

        if (user is null || principal!.FindFirst(ClaimTypes.Role)?.Value != user.Role)
        {
            context.Fail("Usuário inexistente, desativado ou com papel alterado.");
            return;
        }

        // Tokens emitidos antes desta versão não têm a impressão da senha (e vencem em 8h).
        var stamp = principal.FindFirst(AuthService.PasswordStampClaim)?.Value;
        if (stamp is not null && stamp != services.GetRequiredService<IAuthService>().PasswordStamp(user.PasswordHash))
            context.Fail("Senha alterada.");
    }
}

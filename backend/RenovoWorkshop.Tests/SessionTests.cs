using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RenovoWorkshop.Application.Interfaces;
using RenovoWorkshop.Domain.Constants;
using RenovoWorkshop.Domain.Entities;
using RenovoWorkshop.Infrastructure.Persistence;

namespace RenovoWorkshop.Tests;

// Sessão longa e renovável (não vence no meio de um formulário), mas que cai na hora
// quando o usuário é desativado, removido, muda de papel ou troca a senha.
public class SessionTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public SessionTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<(Guid Id, HttpClient Client)> SignInAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();
        var context = scope.ServiceProvider.GetRequiredService<RenovoWorkshopDbContext>();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = $"sessao-{Guid.NewGuid():N}",
            Email = $"{Guid.NewGuid():N}@teste.com",
            FullName = "Sessão",
            Role = UserRoles.Administrator,
            IsActive = true,
            PasswordHash = "hash-original"
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.GenerateJwtToken(user.Id, user.UserName, user.Role, user.PasswordHash));
        return (user.Id, client);
    }

    private async Task ChangeUserAsync(Guid id, Action<RenovoWorkshopDbContext, ApplicationUser> change)
    {
        using var scope = _factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RenovoWorkshopDbContext>();
        change(context, (await context.Users.FindAsync(id))!);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Refresh_ReturnsNewTokenValidForDays()
    {
        var (_, client) = await SignInAsync();

        var response = await client.PostAsync("/api/auth/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var token = body.GetProperty("token").GetString()!;
        Assert.True(new JwtSecurityTokenHandler().ReadJwtToken(token).ValidTo > DateTime.UtcNow.AddDays(6));
        Assert.Equal(UserRoles.Administrator, body.GetProperty("user").GetProperty("role").GetString());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/tow-quotes")).StatusCode);
    }

    [Fact]
    public async Task Refresh_WithoutToken_IsUnauthorized()
    {
        var response = await _factory.CreateClient().PostAsync("/api/auth/refresh", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("desativado")]
    [InlineData("removido")]
    [InlineData("papel")]
    [InlineData("senha")]
    public async Task ChangingTheUser_EndsTheSession(string change)
    {
        var (id, client) = await SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/tow-quotes")).StatusCode);

        await ChangeUserAsync(id, (context, user) =>
        {
            if (change == "desativado") user.IsActive = false;
            else if (change == "removido") context.Users.Remove(user);
            else if (change == "papel") user.Role = UserRoles.Mechanic;
            else user.PasswordHash = "hash-novo";
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/tow-quotes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/auth/refresh", null)).StatusCode);
    }
}

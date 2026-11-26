using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RenovoWorkshop.Domain.Constants;
using RenovoWorkshop.Domain.Entities;
using RenovoWorkshop.Infrastructure.Persistence;

namespace RenovoWorkshop.Tests;

// Clientes frequentes (seguradoras, empresas): o orçamento guarda o tomador e, no próximo,
// ele é achado pelo nome ou CNPJ já com os dados da nota fiscal.
public class CustomerRememberTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public CustomerRememberTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private record CustomerResponse(
        Guid Id,
        string Name,
        string Document,
        string Phone,
        string Email,
        string Address,
        string City,
        string State,
        string ZipCode,
        string StateRegistration,
        string CityRegistration);

    // CNPJ válido, diferente a cada teste para não esbarrar nos outros.
    private static string NewCnpj()
    {
        var digits = Enumerable.Range(0, 12).Select(_ => Random.Shared.Next(10)).ToList();
        digits[0] = Random.Shared.Next(1, 10);
        foreach (var weights in new[] { new[] { 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 }, new[] { 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 } })
        {
            var rest = digits.Select((d, i) => d * weights[i]).Sum() % 11;
            digits.Add(rest < 2 ? 0 : 11 - rest);
        }
        return string.Concat(digits);
    }

    private static string Formatted(string cnpj) =>
        $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";

    [Fact]
    public async Task Remember_CreatesCustomer_FoundByFormattedCnpjAndName()
    {
        var cnpj = NewCnpj();
        var name = $"Seguradora Teste {Guid.NewGuid():N}"[..30];
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);

        var response = await client.PostAsJsonAsync("/api/customers/remember", new
        {
            name,
            document = Formatted(cnpj),
            phone = "(11) 3000-0000",
            email = "nf@seguradora.com",
            address = "Av. Paulista, 1000",
            city = "São Paulo",
            state = "sp",
            zipCode = "01310-100",
            stateRegistration = "123.456.789.000",
            cityRegistration = "9876",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await response.Content.ReadFromJsonAsync<CustomerResponse>();
        Assert.Equal(cnpj, saved!.Document);
        Assert.Equal("SP", saved.State);

        var byDocument = await client.GetFromJsonAsync<List<CustomerResponse>>($"/api/customers?search={Uri.EscapeDataString(Formatted(cnpj)[..10])}");
        var found = Assert.Single(byDocument!, c => c.Id == saved.Id);
        Assert.Equal("São Paulo", found.City);
        Assert.Equal("01310-100", found.ZipCode);
        Assert.Equal("123.456.789.000", found.StateRegistration);

        var byName = await client.GetFromJsonAsync<List<CustomerResponse>>($"/api/customers?search={Uri.EscapeDataString(name.ToUpperInvariant())}&limit=5");
        Assert.Contains(byName!, c => c.Id == saved.Id);
    }

    [Fact]
    public async Task Remember_SameCnpj_UpdatesWithoutWipingAndWithoutDuplicating()
    {
        var cnpj = NewCnpj();
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);
        var first = await (await client.PostAsJsonAsync("/api/customers/remember", new
        {
            name = "Assistência Antiga",
            document = cnpj,
            email = "antigo@assist.com",
            city = "Andradina",
            state = "SP",
        })).Content.ReadFromJsonAsync<CustomerResponse>();

        var response = await client.PostAsJsonAsync("/api/customers/remember", new
        {
            name = "Assistência Nova Razão",
            document = Formatted(cnpj),
            phone = "(18) 3702-0000",
            email = "",
            city = "",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = await response.Content.ReadFromJsonAsync<CustomerResponse>();
        Assert.Equal(first!.Id, second!.Id);
        Assert.Equal("Assistência Nova Razão", second.Name);
        Assert.Equal("(18) 3702-0000", second.Phone);
        Assert.Equal("antigo@assist.com", second.Email);
        Assert.Equal("Andradina", second.City);

        using var scope = _factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RenovoWorkshopDbContext>();
        Assert.Equal(1, await context.Customers.CountAsync(c => c.Document == cnpj));
    }

    [Fact]
    public async Task Remember_WithoutDocument_ReusesCustomerWithSameName()
    {
        var name = $"Associação {Guid.NewGuid():N}"[..24];
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);

        var first = await (await client.PostAsJsonAsync("/api/customers/remember", new { name, phone = "(18) 99999-0000" }))
            .Content.ReadFromJsonAsync<CustomerResponse>();
        var second = await (await client.PostAsJsonAsync("/api/customers/remember", new { name = $"  {name.ToUpperInvariant()} ", email = "a@b.com" }))
            .Content.ReadFromJsonAsync<CustomerResponse>();

        Assert.Equal(first!.Id, second!.Id);
        Assert.Equal("(18) 99999-0000", second.Phone);
        Assert.Equal("a@b.com", second.Email);
    }

    [Fact]
    public async Task Remember_RejectsInvalidDocumentAndMissingName()
    {
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);

        var invalid = await client.PostAsJsonAsync("/api/customers/remember", new { name = "Empresa X", document = "11.111.111/1111-11" });
        var noName = await client.PostAsJsonAsync("/api/customers/remember", new { name = "  ", document = NewCnpj() });

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
    }

    // Quem faz orçamento e abre OS (ex.: mecânico/motorista) pode guardar o cliente;
    // quem não mexe em OS, não.
    [Fact]
    public async Task Remember_FollowsOrderWritePermission()
    {
        var mechanic = _factory.CreateAuthorizedClient(UserRoles.Mechanic);
        var warehouse = _factory.CreateAuthorizedClient(UserRoles.Warehouse);

        var allowed = await mechanic.PostAsJsonAsync("/api/customers/remember", new { name = "Cliente do Motorista", document = NewCnpj() });
        var denied = await warehouse.PostAsJsonAsync("/api/customers/remember", new { name = "Cliente do Estoque", document = NewCnpj() });

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    // A tela de clientes do site não conhece os campos da nota: salvar por ela não os apaga.
    [Fact]
    public async Task Update_WithoutBillingFields_KeepsThem()
    {
        var cnpj = NewCnpj();
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);
        var saved = await (await client.PostAsJsonAsync("/api/customers/remember", new
        {
            name = "Seguradora do Site",
            document = cnpj,
            city = "Araçatuba",
            state = "SP",
            stateRegistration = "555",
        })).Content.ReadFromJsonAsync<CustomerResponse>();

        var response = await client.PutAsJsonAsync($"/api/customers/{saved!.Id}", new
        {
            name = "Seguradora do Site Ltda",
            document = cnpj,
            phone = "(18) 3600-0000",
            whatsApp = "",
            email = "",
            address = "Rua Nova, 10",
            notes = "",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CustomerResponse>();
        Assert.Equal("Seguradora do Site Ltda", updated!.Name);
        Assert.Equal("Araçatuba", updated.City);
        Assert.Equal("SP", updated.State);
        Assert.Equal("555", updated.StateRegistration);
    }

    [Fact]
    public async Task TowQuotes_FilterByServiceOrder()
    {
        Guid orderId;
        Guid quoteId;
        using (var scope = _factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RenovoWorkshopDbContext>();
            var customer = new Customer { Id = Guid.NewGuid(), Name = "Cliente OS" };
            var vehicle = new Vehicle { Id = Guid.NewGuid(), Plate = $"F{Guid.NewGuid():N}"[..7].ToUpperInvariant(), CustomerId = customer.Id };
            var order = new ServiceOrder
            {
                Id = Guid.NewGuid(),
                Number = $"OS-{Guid.NewGuid():N}"[..12],
                ServiceType = ServiceOrderTypes.Guincho,
                Status = "Aberta",
                CustomerId = customer.Id,
                VehicleId = vehicle.Id,
            };
            var linked = new TowQuote { Id = Guid.NewGuid(), Number = $"Q-{Guid.NewGuid():N}"[..12], Status = TowQuoteStatuses.Aprovado, ServiceOrderId = order.Id, FormData = "{}" };
            var other = new TowQuote { Id = Guid.NewGuid(), Number = $"Q-{Guid.NewGuid():N}"[..12], FormData = "{}" };
            context.AddRange(customer, vehicle, order, linked, other);
            await context.SaveChangesAsync();
            orderId = order.Id;
            quoteId = linked.Id;
        }

        var client = _factory.CreateAuthorizedClient(UserRoles.Mechanic);
        var quotes = await client.GetFromJsonAsync<List<CustomerQuote>>($"/api/tow-quotes?serviceOrderId={orderId}");

        var quote = Assert.Single(quotes!);
        Assert.Equal(quoteId, quote.Id);
    }

    private record CustomerQuote(Guid Id, Guid? ServiceOrderId);
}

using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RenovoWorkshop.Domain.Constants;
using RenovoWorkshop.Domain.Entities;
using RenovoWorkshop.Infrastructure.Persistence;

namespace RenovoWorkshop.Tests;

// LGPD: anonimizar apaga o que identifica o cliente em todas as tabelas ligadas a ele,
// mantém os dados fiscais da OS e não toca nos dados de outros clientes.
public class CustomerAnonymizationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public CustomerAnonymizationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private static string UniquePhone() => $"(18) 9{Random.Shared.Next(1000, 9999)}-{Random.Shared.Next(1000, 9999)}";

    private async Task<(Guid customerId, Guid orderId, Guid quoteId, Guid otherCustomerId, string otherPhone)> SeedAsync(string status = "Entregue")
    {
        using var scope = _factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RenovoWorkshopDbContext>();

        var phone = UniquePhone();
        var plate = $"AN{Guid.NewGuid():N}"[..7].ToUpperInvariant();
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Maria Teste", Document = "12345678909", Phone = phone, Email = "maria@example.com", Address = "Rua A, 1", Notes = "Cliente antiga" };
        var vehicle = new Vehicle { Id = Guid.NewGuid(), Plate = plate, Chassis = "9BW000", Renavam = "123", Brand = "VW", CustomerId = customer.Id };
        var order = new ServiceOrder
        {
            Id = Guid.NewGuid(),
            Number = $"OS-{Guid.NewGuid():N}"[..12],
            ServiceType = ServiceOrderTypes.Guincho,
            Status = status,
            ProblemReported = "Maria relatou pane",
            Notes = "Falar com Maria",
            Value = 350m,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
        };
        var history = new ServiceOrderHistory { Id = Guid.NewGuid(), ServiceOrderId = order.Id, Status = status, Notes = "Maria autorizou" };
        var photo = new ServiceOrderPhoto { Id = Guid.NewGuid(), ServiceOrderId = order.Id, Url = "https://example.com/foto.jpg" };
        var tow = new TowServiceDetails { Id = Guid.NewGuid(), ServiceOrderId = order.Id, DeliveredByName = "João Terceiro", DeliveredByDocument = "98765432100", PickupLocation = "Rua B, 2" };
        // Sem vínculo com a OS: só o telefone liga este orçamento ao cliente.
        var quote = new TowQuote { Id = Guid.NewGuid(), Number = $"Q-{Guid.NewGuid():N}"[..12], CustomerName = "Maria Teste", CustomerPhone = phone, VehiclePlate = plate, FormData = "{\"customer\":\"Maria\"}", PdfContent = new byte[] { 1, 2 } };
        var message = new WhatsAppMessageLog { Id = Guid.NewGuid(), CustomerId = customer.Id, Phone = phone, Message = "Oi Maria" };
        var notification = new DashboardNotification { Id = Guid.NewGuid(), CustomerId = customer.Id, Title = "Aviso", Message = "Maria respondeu" };

        var otherPhone = UniquePhone();
        var other = new Customer { Id = Guid.NewGuid(), Name = "Outro Cliente", Phone = otherPhone };

        context.AddRange(customer, vehicle, order, history, photo, tow, quote, message, notification, other);
        await context.SaveChangesAsync();
        return (customer.Id, order.Id, quote.Id, other.Id, otherPhone);
    }

    [Fact]
    public async Task Anonymize_RemovesPersonalData_AndKeepsFiscalData()
    {
        var (customerId, orderId, quoteId, otherId, otherPhone) = await SeedAsync();
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);

        var response = await client.PostAsync($"/api/customers/{customerId}/anonymize", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RenovoWorkshopDbContext>();

        var customer = await context.Customers.SingleAsync(c => c.Id == customerId);
        Assert.Equal("Cliente anonimizado", customer.Name);
        Assert.Empty(customer.Document);
        Assert.Empty(customer.Phone);
        Assert.Empty(customer.Email);
        Assert.Empty(customer.Address);
        Assert.DoesNotContain("antiga", customer.Notes);

        var vehicle = await context.Vehicles.SingleAsync(v => v.CustomerId == customerId);
        Assert.Equal("ANONIMIZADO", vehicle.Plate);
        Assert.Empty(vehicle.Chassis);
        Assert.Equal("VW", vehicle.Brand);

        var order = await context.ServiceOrders.SingleAsync(o => o.Id == orderId);
        Assert.Empty(order.ProblemReported);
        Assert.Empty(order.Notes);
        Assert.Equal(350m, order.Value);
        Assert.StartsWith("OS-", order.Number);

        Assert.Empty((await context.ServiceOrderHistories.SingleAsync(h => h.ServiceOrderId == orderId)).Notes);
        Assert.False(await context.ServiceOrderPhotos.AnyAsync(p => p.ServiceOrderId == orderId));

        var tow = await context.TowServiceDetails.SingleAsync(t => t.ServiceOrderId == orderId);
        Assert.Empty(tow.DeliveredByName);
        Assert.Empty(tow.DeliveredByDocument);
        Assert.Empty(tow.PickupLocation);

        var quote = await context.TowQuotes.SingleAsync(q => q.Id == quoteId);
        Assert.Equal("Cliente anonimizado", quote.CustomerName);
        Assert.Empty(quote.CustomerPhone);
        Assert.Equal("{}", quote.FormData);
        Assert.Null(quote.PdfContent);

        Assert.Empty((await context.WhatsAppMessageLogs.SingleAsync(m => m.CustomerId == customerId)).Message);
        Assert.False(await context.DashboardNotifications.AnyAsync(n => n.CustomerId == customerId));

        var other = await context.Customers.SingleAsync(c => c.Id == otherId);
        Assert.Equal("Outro Cliente", other.Name);
        Assert.Equal(otherPhone, other.Phone);
    }

    [Fact]
    public async Task Anonymize_WithOpenOrder_ReturnsConflict_AndChangesNothing()
    {
        var (customerId, _, _, _, _) = await SeedAsync(status: "Em transporte");
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);

        var response = await client.PostAsync($"/api/customers/{customerId}/anonymize", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RenovoWorkshopDbContext>();
        Assert.Equal("Maria Teste", (await context.Customers.SingleAsync(c => c.Id == customerId)).Name);
    }

    [Fact]
    public async Task Anonymize_Twice_ReturnsConflict()
    {
        var (customerId, _, _, _, _) = await SeedAsync();
        var client = _factory.CreateAuthorizedClient(UserRoles.Administrator);

        await client.PostAsync($"/api/customers/{customerId}/anonymize", null);
        var response = await client.PostAsync($"/api/customers/{customerId}/anonymize", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Anonymize_WithoutUsersManage_ReturnsForbidden()
    {
        var (customerId, _, _, _, _) = await SeedAsync();
        var client = _factory.CreateAuthorizedClient(UserRoles.Reception);

        var response = await client.PostAsync($"/api/customers/{customerId}/anonymize", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}

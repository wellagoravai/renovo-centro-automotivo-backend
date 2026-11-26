using System.Security.Claims;
using System.Text.RegularExpressions;
using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RenovoWorkshop.Api.DTOs;
using RenovoWorkshop.Api.Helpers;
using RenovoWorkshop.Application.Interfaces;
using RenovoWorkshop.Domain.Entities;
using RenovoWorkshop.Infrastructure.Persistence;

namespace RenovoWorkshop.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class CustomersController : ControllerBase
{
    internal const string AnonymizedName = "Cliente anonimizado";
    internal const string AnonymizedPlate = "ANONIMIZADO";

    private readonly RenovoWorkshopDbContext _context;
    private readonly IMapper _mapper;
    private readonly IPhotoStorageService _photoStorage;
    private readonly ILogger<CustomersController> _logger;

    public CustomersController(
        RenovoWorkshopDbContext context,
        IMapper mapper,
        IPhotoStorageService photoStorage,
        ILogger<CustomersController> logger)
    {
        _context = context;
        _mapper = mapper;
        _photoStorage = photoStorage;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? search = null, [FromQuery] int? limit = null)
    {
        var query = _context.Customers
            .Include(c => c.Vehicles)
            .Include(c => c.ServiceOrders)
            .AsQueryable();

        var customers = await query.OrderByDescending(c => c.CreatedAt).ToListAsync();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            // CPF/CNPJ é gravado sem pontuação: "12.345.678/0001" também precisa achar.
            var documentTerm = DocumentValidator.Normalize(term);
            customers = customers.Where(c =>
                SearchNormalizer.Contains(c.Name, term) ||
                SearchNormalizer.Contains(c.Document, term) ||
                (documentTerm.Length >= 3 && c.Document.Contains(documentTerm, StringComparison.Ordinal)) ||
                SearchNormalizer.Contains(c.Phone, term)).ToList();
        }

        if (limit is > 0) customers = customers.Take(limit.Value).ToList();

        var customerDtos = _mapper.Map<List<CustomerDto>>(customers);
        return Ok(customerDtos);
    }

    // Guarda o cliente/tomador digitado num orçamento para ser achado no próximo (seguradoras
    // e empresas que contratam sempre). Acha pelo CPF/CNPJ ou, sem ele, pelo nome; campos
    // vazios não apagam o que já está gravado. Mesma permissão de quem faz orçamento e abre OS.
    [HttpPost("remember")]
    [Authorize(Policy = "CanManageOrders")]
    public async Task<IActionResult> Remember([FromBody] RememberCustomerDto request)
    {
        var name = request.Name.Trim();
        if (name.Length == 0)
            return BadRequest(new { message = "O nome do cliente é obrigatório." });
        if (name.Length > 200)
            return BadRequest(new { message = "Nome do cliente muito longo." });

        var document = DocumentValidator.Normalize(request.Document);
        if (document.Length > 0 && !DocumentValidator.IsValidCpfOrCnpj(document))
            return BadRequest(new { message = "Informe um CPF ou CNPJ válido." });

        Customer? customer;
        if (document.Length > 0)
        {
            customer = await _context.Customers.FirstOrDefaultAsync(c => c.Document == document);
        }
        else
        {
            // Sem documento só reaproveita um cadastro também sem documento e com o mesmo nome.
            var normalizedName = SearchNormalizer.Normalize(name);
            customer = (await _context.Customers.Where(c => c.Document == string.Empty).ToListAsync())
                .FirstOrDefault(c => c.Name != AnonymizedName && SearchNormalizer.Normalize(c.Name.Trim()) == normalizedName);
        }

        if (customer is null)
        {
            customer = new Customer { Id = Guid.NewGuid(), Name = name, Document = document, CreatedAt = DateTime.UtcNow };
            _context.Customers.Add(customer);
        }
        else
        {
            customer.Name = name;
        }

        static string Keep(string current, string incoming) =>
            string.IsNullOrWhiteSpace(incoming) ? current : incoming.Trim();

        customer.Phone = Keep(customer.Phone, request.Phone);
        customer.Email = Keep(customer.Email, request.Email);
        customer.Address = Keep(customer.Address, request.Address);
        customer.City = Keep(customer.City, request.City);
        customer.State = Keep(customer.State, request.State).ToUpperInvariant();
        customer.ZipCode = Keep(customer.ZipCode, request.ZipCode);
        customer.StateRegistration = Keep(customer.StateRegistration, request.StateRegistration);
        customer.CityRegistration = Keep(customer.CityRegistration, request.CityRegistration);

        await _context.SaveChangesAsync();
        return Ok(_mapper.Map<CustomerDto>(customer));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var customer = await _context.Customers
            .Include(c => c.Vehicles)
            .Include(c => c.ServiceOrders)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (customer is null) return NotFound();

        var customerDto = _mapper.Map<CustomerDto>(customer);
        return Ok(customerDto);
    }

    [HttpGet("lookup")]
    public async Task<IActionResult> Lookup([FromQuery] string? document = null, [FromQuery] string? plate = null)
    {
        var normalizedDocument = string.IsNullOrWhiteSpace(document) ? null : DocumentValidator.Normalize(document);
        var normalizedPlate = string.IsNullOrWhiteSpace(plate) ? null : plate.Trim().ToUpperInvariant();

        if (normalizedDocument is null && normalizedPlate is null)
            return BadRequest(new { message = "Informe CPF/CNPJ ou placa para a consulta." });

        Customer? customer = normalizedDocument is not null
            ? await _context.Customers.Include(c => c.Vehicles).FirstOrDefaultAsync(c => c.Document == normalizedDocument)
            : null;
        Vehicle? vehicle = null;

        if (normalizedPlate is not null)
        {
            vehicle = await _context.Vehicles.Include(v => v.Customer)
                .FirstOrDefaultAsync(v => v.Plate == normalizedPlate);
            customer ??= vehicle?.Customer;
        }

        if (customer is null && vehicle is null)
            return NotFound();

        return Ok(new
        {
            customer = customer is null ? null : _mapper.Map<CustomerDto>(customer),
            vehicle = vehicle is null ? null : _mapper.Map<VehicleDto>(vehicle)
        });
    }

    [HttpPost]
    [Authorize(Policy = "CanManageCustomers")]
    public async Task<IActionResult> Create([FromBody] CreateCustomerDto createCustomerDto)
    {
        var document = DocumentValidator.Normalize(createCustomerDto.Document);
        if (!DocumentValidator.IsValidCpfOrCnpj(document))
            return BadRequest(new { message = "Informe um CPF ou CNPJ válido." });

        createCustomerDto.Document = document;

        if (await _context.Customers.AnyAsync(c => c.Document == createCustomerDto.Document))
            return Conflict(new { message = "Cliente já cadastrado com este CPF/CNPJ." });

        var customer = _mapper.Map<Customer>(createCustomerDto);
        customer.Id = Guid.NewGuid();
        customer.CreatedAt = DateTime.UtcNow;

        _context.Customers.Add(customer);
        await _context.SaveChangesAsync();

        var customerDto = _mapper.Map<CustomerDto>(customer);
        return CreatedAtAction(nameof(GetById), new { id = customer.Id }, customerDto);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "CanManageCustomers")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCustomerDto updateCustomerDto)
    {
        var customer = await _context.Customers.FindAsync(id);
        if (customer is null) return NotFound();

        if (string.IsNullOrWhiteSpace(updateCustomerDto.Name))
            return BadRequest(new { message = "O nome do cliente é obrigatório." });

        // Documento vazio é aceito: clientes abertos às pressas (guincho/avulso) não têm
        // CPF e precisam poder ser corrigidos — inclusive pelo app, a partir da OS.
        var document = DocumentValidator.Normalize(updateCustomerDto.Document);
        if (!string.IsNullOrWhiteSpace(document) && !DocumentValidator.IsValidCpfOrCnpj(document))
            return BadRequest(new { message = "Informe um CPF ou CNPJ válido." });

        if (!string.IsNullOrWhiteSpace(document) && await _context.Customers.AnyAsync(c => c.Id != id && c.Document == document))
            return Conflict(new { message = "Já existe outro cliente cadastrado com este CPF/CNPJ." });

        updateCustomerDto.Document = document;

        _mapper.Map(updateCustomerDto, customer);
        await _context.SaveChangesAsync();

        var customerDto = _mapper.Map<CustomerDto>(customer);
        return Ok(customerDto);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "CanManageCustomers")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var customer = await _context.Customers.FindAsync(id);
        if (customer is null) return NotFound();

        _context.Customers.Remove(customer);
        await _context.SaveChangesAsync();

        return NoContent();
    }

    // LGPD: atende pedidos de eliminação de quem já tem ordens de serviço, que não podem
    // ser excluídas. Mantém números, datas, serviços e valores (guarda fiscal) e apaga o
    // que identifica a pessoa. Irreversível, por isso restrito a quem administra usuários.
    [HttpPost("{id:guid}/anonymize")]
    [Authorize(Policy = "CanManageUsers")]
    public async Task<IActionResult> Anonymize(Guid id)
    {
        var customer = await _context.Customers.FindAsync(id);
        if (customer is null) return NotFound();

        if (customer.Name == AnonymizedName)
            return Conflict(new { message = "Este cliente já foi anonimizado." });

        var orders = await _context.ServiceOrders.Where(o => o.CustomerId == id).ToListAsync();
        var openOrders = orders.Count(o => o.Status != "Entregue" && o.Status != "Cancelado");
        if (openOrders > 0)
            return Conflict(new { message = $"O cliente tem {openOrders} ordem(ns) de serviço em aberto. Conclua ou cancele antes de anonimizar." });

        var orderIds = orders.Select(o => o.Id).ToList();
        var photoUrls = new HashSet<string>();

        var phones = new[] { customer.Phone, customer.WhatsApp }.Select(Digits).Where(p => p.Length >= 10).ToHashSet();
        var document = Digits(customer.Document);

        var vehicles = await _context.Vehicles.Where(v => v.CustomerId == id).ToListAsync();
        var plates = vehicles.Select(v => NormalizePlate(v.Plate)).Where(p => p.Length > 0).ToHashSet();
        foreach (var vehicle in vehicles)
        {
            CollectUrls(vehicle.Photos, photoUrls);
            vehicle.Plate = AnonymizedPlate;
            vehicle.Chassis = string.Empty;
            vehicle.Renavam = string.Empty;
            vehicle.Photos = null;
        }

        var lookupLogs = await _context.VehicleLookupAuditLogs.Where(l => plates.Contains(l.Placa)).ToListAsync();
        lookupLogs.ForEach(l => l.Placa = string.Empty);

        foreach (var order in orders)
        {
            CollectUrls(order.Photos, photoUrls);
            order.ProblemReported = string.Empty;
            order.Diagnosis = string.Empty;
            order.Notes = string.Empty;
            order.Photos = string.Empty;
            order.ApprovalLink = null;
            order.QuoteVehiclePhotoId = null;
        }

        var histories = await _context.ServiceOrderHistories.Where(h => orderIds.Contains(h.ServiceOrderId)).ToListAsync();
        histories.ForEach(h => h.Notes = string.Empty);

        var orderPhotos = await _context.ServiceOrderPhotos.Where(p => orderIds.Contains(p.ServiceOrderId)).ToListAsync();
        orderPhotos.ForEach(p => photoUrls.Add(p.Url));
        _context.ServiceOrderPhotos.RemoveRange(orderPhotos);

        var checklists = await _context.VehicleCheckLists.Where(c => orderIds.Contains(c.ServiceOrderId)).ToListAsync();
        foreach (var checklist in checklists)
        {
            CollectUrls(checklist.Photos, photoUrls);
            checklist.Photos = string.Empty;
            checklist.Observations = string.Empty;
            checklist.VisualDamage = string.Empty;
            checklist.GpsLocation = null;
        }

        var towDetails = await _context.TowServiceDetails.Where(t => orderIds.Contains(t.ServiceOrderId)).ToListAsync();
        foreach (var tow in towDetails)
        {
            CollectUrls(tow.TruckStartKmPhotoUrl, photoUrls);
            CollectUrls(tow.TruckEndKmPhotoUrl, photoUrls);
            tow.TruckStartKmPhotoUrl = null;
            tow.TruckEndKmPhotoUrl = null;
            tow.ClaimNumber = string.Empty;
            tow.PickupLocation = string.Empty;
            tow.DeliveryDestination = string.Empty;
            tow.DeliveredByName = string.Empty;
            tow.DeliveredByDocument = string.Empty;
            tow.ReceivedByName = string.Empty;
            tow.ReceivedByDocument = string.Empty;
        }

        // Orçamentos e pedidos podem não ter virado OS: sem vínculo, a ligação com o
        // cliente é o telefone ou o documento. PdfContent fica fora da consulta inicial.
        var quoteKeys = await _context.TowQuotes
            .Select(q => new { q.Id, q.ServiceOrderId, q.CustomerPhone })
            .ToListAsync();
        var quoteIds = quoteKeys
            .Where(q => (q.ServiceOrderId.HasValue && orderIds.Contains(q.ServiceOrderId.Value)) || phones.Contains(Digits(q.CustomerPhone)))
            .Select(q => q.Id)
            .ToList();
        var quotes = await _context.TowQuotes.Where(q => quoteIds.Contains(q.Id)).ToListAsync();
        foreach (var quote in quotes)
        {
            quote.CustomerName = AnonymizedName;
            quote.CustomerPhone = string.Empty;
            quote.VehiclePlate = string.Empty;
            quote.VehicleDescription = string.Empty;
            quote.RouteSummary = string.Empty;
            quote.FormData = "{}";
            quote.PdfContent = null;
            quote.PdfGeneratedAt = null;
        }

        var requestCandidates = await _context.ServiceRequests.Include(r => r.Photos).ToListAsync();
        var requests = requestCandidates.Where(r =>
            (r.ServiceOrderId.HasValue && orderIds.Contains(r.ServiceOrderId.Value))
            || phones.Contains(Digits(r.CustomerPhone))
            || (document.Length > 0 && Digits(r.CustomerDocument) == document)).ToList();
        foreach (var request in requests)
        {
            foreach (var photo in request.Photos) photoUrls.Add(photo.Url);
            _context.ServiceRequestPhotos.RemoveRange(request.Photos);
            request.CustomerName = AnonymizedName;
            request.CustomerDocument = string.Empty;
            request.CustomerPhone = string.Empty;
            request.VehiclePlate = string.Empty;
            request.ProblemReported = string.Empty;
            request.Notes = string.Empty;
        }

        var messages = await _context.WhatsAppMessageLogs
            .Where(m => m.CustomerId == id || (m.ServiceOrderId.HasValue && orderIds.Contains(m.ServiceOrderId.Value)))
            .ToListAsync();
        foreach (var message in messages)
        {
            message.Phone = string.Empty;
            message.Message = string.Empty;
        }

        _context.DashboardNotifications.RemoveRange(await _context.DashboardNotifications
            .Where(n => n.CustomerId == id || (n.ServiceOrderId.HasValue && orderIds.Contains(n.ServiceOrderId.Value)))
            .ToListAsync());

        customer.Name = AnonymizedName;
        customer.Document = string.Empty;
        customer.Phone = string.Empty;
        customer.WhatsApp = string.Empty;
        customer.Email = string.Empty;
        customer.Address = string.Empty;
        customer.City = string.Empty;
        customer.State = string.Empty;
        customer.ZipCode = string.Empty;
        customer.StateRegistration = string.Empty;
        customer.CityRegistration = string.Empty;
        customer.Notes = $"Dados anonimizados em {DateTime.UtcNow:dd/MM/yyyy} (LGPD).";

        await _context.SaveChangesAsync();

        // Só depois de gravar: se o banco falhar, nenhuma foto terá sido apagada.
        foreach (var url in photoUrls)
        {
            await _photoStorage.DeleteAsync(url, HttpContext.RequestAborted);
        }

        _logger.LogInformation(
            "Cliente {CustomerId} anonimizado pelo usuário {UserId}: {Orders} OS, {Vehicles} veículos, {Photos} fotos.",
            id, User.FindFirstValue(ClaimTypes.NameIdentifier), orders.Count, vehicles.Count, photoUrls.Count);

        return Ok(new { orders = orders.Count, vehicles = vehicles.Count, photos = photoUrls.Count });
    }

    private static string Digits(string? value) => new((value ?? string.Empty).Where(char.IsDigit).ToArray());

    private static string NormalizePlate(string? plate) =>
        (plate ?? string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty).ToUpperInvariant();

    // As fotos ficam em colunas de formatos variados (URL única ou lista serializada).
    private static void CollectUrls(string? value, ISet<string> urls)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        foreach (Match match in Regex.Matches(value, "https?://[^\\s\"',\\]]+"))
        {
            urls.Add(match.Value);
        }
    }
}
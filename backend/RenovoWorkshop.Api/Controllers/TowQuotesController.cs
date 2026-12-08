using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RenovoWorkshop.Api.DTOs;
using RenovoWorkshop.Api.Helpers;
using RenovoWorkshop.Domain.Constants;
using RenovoWorkshop.Domain.Entities;
using RenovoWorkshop.Infrastructure.Persistence;

namespace RenovoWorkshop.Api.Controllers;

// Histórico de orçamentos de guincho (tela "Orçamento" do app e "Orçamentos" do
// painel): o app salva o orçamento ao gerar o PDF, e marca como aprovado quando
// abre a OS de guincho a partir dele.
[ApiController]
[Route("api/tow-quotes")]
[Authorize(Policy = "CanReadOrders")]
public class TowQuotesController : ControllerBase
{
    private const long MaxPdfSizeBytes = 10 * 1024 * 1024;
    private const int MaxFormDataLength = 200_000;

    private readonly RenovoWorkshopDbContext _context;

    public TowQuotesController(RenovoWorkshopDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status, [FromQuery] string? search, [FromQuery] Guid? serviceOrderId)
    {
        var query = _context.TowQuotes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(q => q.Status == status);
        // Tela da OS: acha o orçamento que a originou, para alterar valor/KM depois de aprovado.
        if (serviceOrderId is not null) query = query.Where(q => q.ServiceOrderId == serviceOrderId);

        // Projeção direta: a listagem nunca carrega o PDF nem o formulário completo.
        var quotes = await query
            .OrderByDescending(q => q.CreatedAt)
            .Take(500)
            .Select(ToSummary)
            .ToListAsync();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            quotes = quotes.Where(q =>
                SearchNormalizer.Contains(q.Number, term) ||
                SearchNormalizer.Contains(q.CustomerName, term) ||
                SearchNormalizer.Contains(q.VehiclePlate, term) ||
                SearchNormalizer.Contains(q.RouteSummary, term)).ToList();
        }

        return Ok(quotes);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var summary = await _context.TowQuotes.AsNoTracking().Where(q => q.Id == id).Select(ToSummary).FirstOrDefaultAsync();
        if (summary is null) return NotFound();

        var formData = await _context.TowQuotes.Where(q => q.Id == id).Select(q => q.FormData).FirstAsync();
        return Ok(WithFormData(summary, formData));
    }

    [HttpPost]
    [Authorize(Policy = "CanManageOrders")]
    public async Task<IActionResult> Create([FromBody] SaveTowQuoteRequest request)
    {
        var error = Validate(request);
        if (error is not null) return BadRequest(new { message = error });

        var now = DateTime.UtcNow;
        var quote = new TowQuote
        {
            Id = Guid.NewGuid(),
            Number = $"ORC-{now:yyyyMMddHHmmss}",
            Status = TowQuoteStatuses.Pendente,
            CreatedAt = now,
            CreatedBy = User.Identity?.Name ?? "Desconhecido",
        };
        Apply(quote, request, now);

        _context.TowQuotes.Add(quote);
        await _context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetById), new { id = quote.Id }, ToDto(quote));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "CanManageOrders")]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveTowQuoteRequest request)
    {
        var quote = await _context.TowQuotes.Include(q => q.ServiceOrder).FirstOrDefaultAsync(q => q.Id == id);
        if (quote is null) return NotFound();
        // Aprovado já virou OS: só muda quando a alteração vem com os dados da OS. Um
        // formulário aberto antes da aprovação (outro aparelho) não passa por cima dela.
        var isApproved = quote.Status == TowQuoteStatuses.Aprovado;
        if (isApproved && request.OrderSync is null)
            return Conflict(new { message = "Este orçamento já foi aprovado. Abra-o de novo para alterar." });

        var error = Validate(request);
        if (error is not null) return BadRequest(new { message = error });

        var previousTotal = quote.Total;
        Apply(quote, request, DateTime.UtcNow);
        if (isApproved && quote.ServiceOrder is not null)
            await SyncOrderAsync(quote, quote.ServiceOrder, request.OrderSync!, previousTotal);

        // Editar um orçamento recusado é renegociar: volta a ficar pendente.
        if (quote.Status == TowQuoteStatuses.Recusado)
        {
            quote.Status = TowQuoteStatuses.Pendente;
            quote.DecidedAt = null;
            quote.DecidedBy = null;
        }

        await _context.SaveChangesAsync();
        return Ok(ToDto(quote));
    }

    // PDF gerado no app (mesmo arquivo enviado ao cliente), guardado para
    // download posterior pelo painel e pelo próprio app.
    [HttpPut("{id:guid}/pdf")]
    [Authorize(Policy = "CanManageOrders")]
    [RequestSizeLimit(MaxPdfSizeBytes + 64 * 1024)]
    public async Task<IActionResult> UploadPdf(Guid id, IFormFile? file)
    {
        if (file is null || file.Length == 0) return BadRequest(new { message = "Arquivo PDF não enviado." });
        if (file.Length > MaxPdfSizeBytes) return BadRequest(new { message = "Arquivo excede o limite de 10MB." });

        var quote = await _context.TowQuotes.FindAsync(id);
        if (quote is null) return NotFound();

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, HttpContext.RequestAborted);
        var bytes = buffer.ToArray();
        if (bytes.Length < 5 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F')
            return BadRequest(new { message = "O arquivo enviado não é um PDF." });

        quote.PdfContent = bytes;
        quote.PdfGeneratedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("{id:guid}/pdf")]
    public async Task<IActionResult> DownloadPdf(Guid id)
    {
        var file = await _context.TowQuotes.AsNoTracking()
            .Where(q => q.Id == id)
            .Select(q => new { q.Number, q.PdfContent })
            .FirstOrDefaultAsync();
        if (file is null) return NotFound();
        if (file.PdfContent is null) return NotFound(new { message = "Este orçamento ainda não tem PDF salvo." });

        return File(file.PdfContent, "application/pdf", $"Orcamento-{file.Number}.pdf");
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = "CanManageOrders")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ApproveTowQuoteRequest request)
    {
        var quote = await _context.TowQuotes.FindAsync(id);
        if (quote is null) return NotFound();

        var order = await _context.ServiceOrders.FirstOrDefaultAsync(o => o.Id == request.ServiceOrderId);
        if (order is null) return BadRequest(new { message = "OS vinculada não encontrada." });

        // Repetir a aprovação com a mesma OS (retry do app) não é erro.
        if (quote.Status == TowQuoteStatuses.Aprovado && quote.ServiceOrderId != order.Id)
            return Conflict(new { message = "Orçamento já aprovado e ligado a outra OS." });

        if (quote.Status != TowQuoteStatuses.Aprovado)
        {
            quote.Status = TowQuoteStatuses.Aprovado;
            quote.DecidedAt = DateTime.UtcNow;
            quote.DecidedBy = User.Identity?.Name ?? "Desconhecido";
            quote.ServiceOrderId = order.Id;
            quote.ServiceOrder = order;
            await _context.SaveChangesAsync();
        }

        quote.ServiceOrder = order;
        return Ok(ToDto(quote));
    }

    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = "CanManageOrders")]
    public async Task<IActionResult> Reject(Guid id)
    {
        var quote = await _context.TowQuotes.FindAsync(id);
        if (quote is null) return NotFound();
        if (quote.Status == TowQuoteStatuses.Aprovado)
            return Conflict(new { message = "Orçamento já aprovado não pode ser recusado." });

        if (quote.Status != TowQuoteStatuses.Recusado)
        {
            quote.Status = TowQuoteStatuses.Recusado;
            quote.DecidedAt = DateTime.UtcNow;
            quote.DecidedBy = User.Identity?.Name ?? "Desconhecido";
            await _context.SaveChangesAsync();
        }

        return Ok(ToDto(quote));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "CanManageOrders")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var quote = await _context.TowQuotes.FindAsync(id);
        if (quote is null) return NotFound();
        if (quote.Status == TowQuoteStatuses.Aprovado)
            return Conflict(new { message = "Orçamento aprovado faz parte do histórico da OS e não pode ser excluído." });

        _context.TowQuotes.Remove(quote);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    // Alteração depois de aprovado: o valor e a rota novos vão para a OS, e o histórico
    // dela registra quem mudou e de quanto para quanto.
    private async Task SyncOrderAsync(TowQuote quote, ServiceOrder order, TowQuoteOrderSync sync, decimal previousTotal)
    {
        var details = await _context.TowServiceDetails.FirstOrDefaultAsync(t => t.ServiceOrderId == order.Id);
        if (details is null)
        {
            details = new TowServiceDetails { Id = Guid.NewGuid(), ServiceOrderId = order.Id };
            _context.TowServiceDetails.Add(details);
        }

        details.FreightTotal = quote.Total;
        if (sync.Route is not null)
        {
            details.PricePerKm = sync.Route.PricePerKm;
            details.AxleCount = sync.Route.AxleCount;
            details.DistanceKm = sync.Route.DistanceKm;
            details.TollsValue = sync.Route.TollsValue;
            if (sync.Route.OriginCity is not null)
            {
                details.OriginCity = Clip(sync.Route.OriginCity, 300);
                details.OriginState = Clip(sync.Route.OriginState, 2);
            }
            if (sync.Route.DestinationCity is not null)
            {
                details.DestinationCity = Clip(sync.Route.DestinationCity, 300);
                details.DestinationState = Clip(sync.Route.DestinationState, 2);
            }
        }

        order.Notes = MergeAgreement(order.Notes, sync.AgreementLines);

        var change = previousTotal == quote.Total
            ? $"mantido em {FormatMoney(quote.Total)}"
            : $"de {FormatMoney(previousTotal)} para {FormatMoney(quote.Total)}";
        _context.ServiceOrderHistories.Add(new ServiceOrderHistory
        {
            Id = Guid.NewGuid(),
            ServiceOrderId = order.Id,
            Status = order.Status,
            ChangedAt = DateTime.UtcNow,
            ChangedBy = User.Identity?.Name ?? "Desconhecido",
            Notes = $"Orçamento {quote.Number} alterado depois de aprovado: valor {change}"
        });
    }

    // Troca nas observações da OS só as linhas do acordo; o que a equipe escreveu fica.
    private static string MergeAgreement(string? notes, List<TowQuoteAgreementLine> agreementLines)
    {
        var lines = (notes ?? string.Empty).Replace("\r\n", "\n").Split('\n').ToList();
        foreach (var line in agreementLines.Where(l => !string.IsNullOrWhiteSpace(l.Label)))
        {
            var index = lines.FindIndex(l =>
                l.StartsWith(line.Label + ":", StringComparison.Ordinal) ||
                l.StartsWith(line.Label + " (", StringComparison.Ordinal));
            var text = line.Text?.Trim();

            if (string.IsNullOrEmpty(text))
            {
                if (index >= 0) lines.RemoveAt(index);
            }
            else if (index >= 0) lines[index] = text;
            else lines.Add(text);
        }

        return string.Join("\n", lines).Trim();
    }

    // Sem GetCultureInfo("pt-BR"): com InvariantGlobalization=true ele lança exceção
    // em produção. Formata em invariante e troca os separadores (1,234.56 → 1.234,56).
    private static string FormatMoney(decimal value) => "R$ " + value.ToString("N2", CultureInfo.InvariantCulture)
        .Replace(',', '\u0001').Replace('.', ',').Replace('\u0001', '.');

    private static string? Validate(SaveTowQuoteRequest request)
    {
        if (request.Total < 0) return "Total do orçamento inválido.";
        if (request.TotalKm is < 0) return "KM total inválido.";
        if (string.IsNullOrWhiteSpace(request.FormData) || request.FormData.Length > MaxFormDataLength)
            return "Dados do orçamento inválidos.";

        try
        {
            using var doc = JsonDocument.Parse(request.FormData);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return "Dados do orçamento inválidos.";
        }
        catch (JsonException)
        {
            return "Dados do orçamento inválidos.";
        }

        return null;
    }

    private static string Clip(string? value, int max)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private static void Apply(TowQuote quote, SaveTowQuoteRequest request, DateTime now)
    {
        quote.CustomerName = Clip(request.CustomerName, 200);
        quote.CustomerPhone = Clip(request.CustomerPhone, 50);
        quote.VehiclePlate = Clip(request.VehiclePlate, 20);
        quote.VehicleDescription = Clip(request.VehicleDescription, 200);
        quote.RouteSummary = Clip(request.RouteSummary, 1000);
        quote.TotalKm = request.TotalKm.HasValue ? Math.Round(request.TotalKm.Value, 1) : null;
        quote.Total = Math.Round(request.Total, 2);
        quote.FormData = request.FormData;
        quote.UpdatedAt = now;
    }

    private static readonly Expression<Func<TowQuote, TowQuoteSummaryDto>> ToSummary = q => new TowQuoteSummaryDto
    {
        Id = q.Id,
        Number = q.Number,
        Status = q.Status,
        CustomerName = q.CustomerName,
        CustomerPhone = q.CustomerPhone,
        VehiclePlate = q.VehiclePlate,
        VehicleDescription = q.VehicleDescription,
        RouteSummary = q.RouteSummary,
        TotalKm = q.TotalKm,
        Total = q.Total,
        HasPdf = q.PdfContent != null,
        CreatedAt = q.CreatedAt,
        CreatedBy = q.CreatedBy,
        UpdatedAt = q.UpdatedAt,
        DecidedAt = q.DecidedAt,
        DecidedBy = q.DecidedBy,
        ServiceOrderId = q.ServiceOrderId,
        ServiceOrderNumber = q.ServiceOrder != null ? q.ServiceOrder.Number : null,
    };

    private static readonly Func<TowQuote, TowQuoteSummaryDto> ToSummaryCompiled = ToSummary.Compile();

    private static TowQuoteDto WithFormData(TowQuoteSummaryDto s, string formData) => new()
    {
        Id = s.Id,
        Number = s.Number,
        Status = s.Status,
        CustomerName = s.CustomerName,
        CustomerPhone = s.CustomerPhone,
        VehiclePlate = s.VehiclePlate,
        VehicleDescription = s.VehicleDescription,
        RouteSummary = s.RouteSummary,
        TotalKm = s.TotalKm,
        Total = s.Total,
        HasPdf = s.HasPdf,
        CreatedAt = s.CreatedAt,
        CreatedBy = s.CreatedBy,
        UpdatedAt = s.UpdatedAt,
        DecidedAt = s.DecidedAt,
        DecidedBy = s.DecidedBy,
        ServiceOrderId = s.ServiceOrderId,
        ServiceOrderNumber = s.ServiceOrderNumber,
        FormData = formData,
    };

    private static TowQuoteDto ToDto(TowQuote quote) => WithFormData(ToSummaryCompiled(quote), quote.FormData);
}

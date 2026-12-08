namespace RenovoWorkshop.Api.DTOs;

// Linha da listagem: sem FormData nem o PDF, que só vêm no detalhe/download.
public class TowQuoteSummaryDto
{
    public Guid Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string CustomerPhone { get; set; } = string.Empty;
    public string VehiclePlate { get; set; } = string.Empty;
    public string VehicleDescription { get; set; } = string.Empty;
    public string RouteSummary { get; set; } = string.Empty;
    public decimal? TotalKm { get; set; }
    public decimal Total { get; set; }
    public bool HasPdf { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public Guid? ServiceOrderId { get; set; }
    public string? ServiceOrderNumber { get; set; }
}

public class TowQuoteDto : TowQuoteSummaryDto
{
    public string FormData { get; set; } = "{}";
}

public class SaveTowQuoteRequest
{
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public string? VehiclePlate { get; set; }
    public string? VehicleDescription { get; set; }
    public string? RouteSummary { get; set; }
    public decimal? TotalKm { get; set; }
    public decimal Total { get; set; }
    public string FormData { get; set; } = "{}";

    // Obrigatório para alterar um orçamento já aprovado: leva a alteração para a OS
    // aberta a partir dele. Ignorado enquanto o orçamento não foi aprovado.
    public TowQuoteOrderSync? OrderSync { get; set; }
}

public class TowQuoteOrderSync
{
    // Linhas do acordo gravadas nas observações da OS ao aprovar ("Rota: ...").
    public List<TowQuoteAgreementLine> AgreementLines { get; set; } = new();

    // Ausente na locação de empilhadeira, que não tem rota.
    public TowQuoteRoute? Route { get; set; }
}

public class TowQuoteAgreementLine
{
    // Começo fixo da linha, usado para achar a versão antiga dela nas observações.
    public string Label { get; set; } = string.Empty;
    // Linha completa; nulo quando ela deixou de existir no orçamento.
    public string? Text { get; set; }
}

public class TowQuoteRoute
{
    public decimal? PricePerKm { get; set; }
    public int? AxleCount { get; set; }
    public double? DistanceKm { get; set; }
    public decimal? TollsValue { get; set; }
    // Coleta e entrega da rota ("Rota e frete" da OS). Ausentes (app antigo): mantém o que está na OS.
    public string? OriginCity { get; set; }
    public string? OriginState { get; set; }
    public string? DestinationCity { get; set; }
    public string? DestinationState { get; set; }
}

public class ApproveTowQuoteRequest
{
    public Guid ServiceOrderId { get; set; }
}

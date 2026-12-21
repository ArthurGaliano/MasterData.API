namespace MasterData.Domain;

/// <summary>Datos publicos de una empresa (o persona natural con RUC 10) identificada por RUC.</summary>
public sealed class Empresa
{
    public required string Ruc { get; set; }
    public required string RazonSocial { get; set; }
    public string Estado { get; set; } = "";
    public string Condicion { get; set; } = "";
    public string? Direccion { get; set; }
    public string Fuente { get; set; } = "";
    public DateTime FechaConsultaFuente { get; set; }
}

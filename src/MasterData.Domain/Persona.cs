namespace MasterData.Domain;

/// <summary>Datos maestros de una persona identificada por documento.</summary>
public sealed class Persona
{
    public required string TipoDocumento { get; set; }   // codigo SUNAT: 01=DNI, 06=RUC, 04=CE, 07=PAS
    public required string NumeroDocumento { get; set; }
    public required string Nombres { get; set; }
    public string? ApellidoPaterno { get; set; }
    public string? ApellidoMaterno { get; set; }
    public DateTime? FechaNacimiento { get; set; }
    public string? Nacionalidad { get; set; }
    public string? Email { get; set; }
    public string Fuente { get; set; } = "local";
    public DateTime? FechaConsultaFuente { get; set; }

    public string NombreCompleto =>
        string.Join(' ', new[] { Nombres, ApellidoPaterno, ApellidoMaterno }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim()));
}

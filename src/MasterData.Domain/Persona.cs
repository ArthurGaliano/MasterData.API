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

    /// <summary>true cuando un consumidor confirmo que el dato es correcto (no implica fuente oficial).</summary>
    public bool Verificado { get; set; }
    public DateTime? FechaVerificacion { get; set; }

    // El origen (dbo.Cliente) a veces mete el nombre completo en Nombres y repite los apellidos
    // en ApellidoPaterno (~3.6% de las filas). Se omite el apellido si Nombres ya lo contiene,
    // para no duplicar ("Ana Peralta Anticona Peralta Anticona").
    public string NombreCompleto
    {
        get
        {
            var nombres = (Nombres ?? "").Trim();
            var partes = new List<string> { nombres };
            foreach (var ap in new[] { ApellidoPaterno, ApellidoMaterno })
            {
                var t = ap?.Trim();
                if (!string.IsNullOrWhiteSpace(t) && !nombres.Contains(t, StringComparison.OrdinalIgnoreCase))
                    partes.Add(t);
            }
            return string.Join(' ', partes.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }
}

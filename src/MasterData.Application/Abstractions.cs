using MasterData.Domain;

namespace MasterData.Application;

/// <summary>Acceso a la BD propia de personas (puerto).</summary>
public interface IPersonaRepository
{
    Task<Persona?> BuscarAsync(string tipoDocumento, string numeroDocumento, CancellationToken ct);
    Task UpsertAsync(Persona persona, CancellationToken ct);
}

/// <summary>Proveedor externo de consulta de documentos (puerto). Cada proveedor es una
/// implementacion; la cascada los recorre en el orden en que estan registrados. En Fase 1
/// no hay ninguno registrado: todo miss local termina en 404.</summary>
public interface IProveedorConsultaExterna
{
    string Nombre { get; }
    /// <summary>Devuelve la persona, o null si el proveedor respondio "no encontrado".
    /// Lanza excepcion si el proveedor fallo/timeout (eso dispara el fallback).</summary>
    Task<Persona?> ConsultarAsync(string tipoDocumento, string numeroDocumento, CancellationToken ct);
}

/// <summary>Registro de cada consulta para auditoria y metering (puerto).</summary>
public interface IConsultaLogRepository
{
    Task RegistrarAsync(ConsultaLogEntry entry, CancellationToken ct);
}

public sealed record ConsultaLogEntry(
    int? ApiKeyId,
    string DocumentoHash,
    string? TipoDocumento,
    string Resultado,
    string? Proveedor,
    int LatenciaMs);

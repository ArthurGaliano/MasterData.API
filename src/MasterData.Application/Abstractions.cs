using MasterData.Domain;

namespace MasterData.Application;

/// <summary>Acceso a la BD propia de personas (puerto).</summary>
public interface IPersonaRepository
{
    Task<Persona?> BuscarAsync(string tipoDocumento, string numeroDocumento, CancellationToken ct);
    Task UpsertAsync(Persona persona, CancellationToken ct);

    /// <summary>Marca el registro como verificado por el consumidor. false si no existe localmente.</summary>
    Task<bool> MarcarVerificadoAsync(string tipoDocumento, string numeroDocumento, int? apiKeyId, CancellationToken ct);

    /// <summary>Actualiza los datos del registro con la correccion del consumidor y lo deja verificado.
    /// false si no existe localmente (no crea registros nuevos).</summary>
    Task<bool> CorregirYVerificarAsync(Persona correccion, int? apiKeyId, CancellationToken ct);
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

/// <summary>Acceso a la BD propia de empresas (puerto).</summary>
public interface IEmpresaRepository
{
    Task<Empresa?> BuscarAsync(string ruc, CancellationToken ct);
    Task UpsertAsync(Empresa empresa, CancellationToken ct);
}

public enum EstadoRespuestaRuc { Encontrado, NoExiste, NoDisponible }

/// <summary>Respuesta de un proveedor de RUC. NoExiste = el proveedor respondio que no hay tal RUC;
/// NoDisponible = fallo, espera agotada, sin credencial o sin cupo (no cuenta como respuesta).</summary>
public sealed record RespuestaRuc(EstadoRespuestaRuc Estado, Empresa? Empresa = null);

/// <summary>Proveedor externo de consulta de RUC (puerto). No lanza por fallos del proveedor.</summary>
public interface IProveedorRuc
{
    string Nombre { get; }
    Task<RespuestaRuc> ConsultarAsync(string ruc, CancellationToken ct);
}

/// <summary>Registro de cada consulta para auditoria y metering (puerto).</summary>
public interface IConsultaLogRepository
{
    Task RegistrarAsync(ConsultaLogEntry entry, CancellationToken ct);

    /// <summary>Consultas registradas con ese proveedor desde la fecha (UTC), para el tope mensual.</summary>
    Task<int> ContarPorProveedorAsync(string proveedor, DateTime desdeUtc, CancellationToken ct);
}

public sealed record ConsultaLogEntry(
    int? ApiKeyId,
    string DocumentoHash,
    string? TipoDocumento,
    string Resultado,
    string? Proveedor,
    int LatenciaMs);

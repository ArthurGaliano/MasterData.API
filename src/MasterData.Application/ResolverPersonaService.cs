using MasterData.Domain;
using Microsoft.Extensions.Logging;

namespace MasterData.Application;

public enum EstadoResolucion { Local, Externo, NoEncontrado, ProveedoresCaidos }

public sealed record ResultadoResolucion(EstadoResolucion Estado, Persona? Persona, string? Proveedor)
{
    public static ResultadoResolucion Local(Persona p) => new(EstadoResolucion.Local, p, null);
    public static ResultadoResolucion Externo(Persona p, string prov) => new(EstadoResolucion.Externo, p, prov);
    public static readonly ResultadoResolucion NoEncontrado = new(EstadoResolucion.NoEncontrado, null, null);
    public static readonly ResultadoResolucion ProveedoresCaidos = new(EstadoResolucion.ProveedoresCaidos, null, null);
}

/// <summary>Caso de uso central: resuelve un documento en cascada
/// (1) BD propia -> (2) proveedores externos en orden -> (3) persiste el hit externo.</summary>
public sealed class ResolverPersonaService
{
    private readonly IPersonaRepository _repo;
    private readonly IReadOnlyList<IProveedorConsultaExterna> _proveedores;
    private readonly ILogger<ResolverPersonaService> _log;

    public ResolverPersonaService(
        IPersonaRepository repo,
        IEnumerable<IProveedorConsultaExterna> proveedores,
        ILogger<ResolverPersonaService> log)
    {
        _repo = repo;
        _proveedores = proveedores.ToArray();
        _log = log;
    }

    public async Task<ResultadoResolucion> ResolverAsync(string tipoDocumento, string numeroDocumento, CancellationToken ct)
    {
        // 1. BD propia.
        var local = await _repo.BuscarAsync(tipoDocumento, numeroDocumento, ct);
        if (local is not null)
            return ResultadoResolucion.Local(local);

        // 2. Cascada de proveedores externos.
        int respondieron = 0, cayeron = 0;
        foreach (var prov in _proveedores)
        {
            try
            {
                var p = await prov.ConsultarAsync(tipoDocumento, numeroDocumento, ct);
                respondieron++;
                if (p is not null)
                {
                    // 3. Persistir el hit externo en la BD propia.
                    p.Fuente = prov.Nombre;
                    p.FechaConsultaFuente = DateTime.UtcNow;
                    await _repo.UpsertAsync(p, ct);
                    return ResultadoResolucion.Externo(p, prov.Nombre);
                }
            }
            catch (Exception ex)
            {
                cayeron++;
                _log.LogWarning(ex, "Proveedor {Proveedor} fallo; se intenta el siguiente", prov.Nombre);
            }
        }

        // Todos los proveedores cayeron y ninguno respondio -> 503. En cualquier otro caso
        // (incluido 0 proveedores configurados) es un genuino no-encontrado -> 404.
        return (cayeron > 0 && respondieron == 0)
            ? ResultadoResolucion.ProveedoresCaidos
            : ResultadoResolucion.NoEncontrado;
    }
}

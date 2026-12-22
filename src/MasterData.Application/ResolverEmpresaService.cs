using MasterData.Domain;
using Microsoft.Extensions.Logging;

namespace MasterData.Application;

public enum EstadoEmpresa { Local, LocalDesactualizado, Externo, NoEncontrado, ProveedorNoDisponible }

/// <summary>Proveedor es el nombre del proveedor solo cuando este respondio (200, 404 o 422): eso es lo que cuenta para el tope.</summary>
public sealed record ResultadoEmpresa(EstadoEmpresa Estado, Empresa? Empresa, string? Proveedor);

/// <summary>Caso de uso de RUC: (1) BD propia vigente -> (2) tope mensual -> (3) proveedor externo -> (4) persistir;
/// si el proveedor no esta disponible responde el registro vencido, si lo hay. Una vez que la consulta sale,
/// no se cancela con la peticion: ya gasto cupo y debe guardarse y contarse.</summary>
public sealed class ResolverEmpresaService(
    IEmpresaRepository repo,
    IConsultaLogRepository log,
    IProveedorRuc proveedor,
    int topeMensual,
    ILogger<ResolverEmpresaService> logger)
{
    public static readonly TimeSpan Vigencia = TimeSpan.FromDays(30);

    public async Task<ResultadoEmpresa> ResolverAsync(string ruc, CancellationToken ct)
    {
        var local = await repo.BuscarAsync(ruc, ct);
        var ahora = DateTime.UtcNow;
        if (local is not null && ahora - local.FechaConsultaFuente <= Vigencia)
            return new(EstadoEmpresa.Local, local, null);

        var inicioMes = new DateTime(ahora.Year, ahora.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (await log.ContarPorProveedorAsync(proveedor.Nombre, inicioMes, ct) < topeMensual)
        {
            var r = await proveedor.ConsultarAsync(ruc, CancellationToken.None);
            switch (r.Estado)
            {
                case EstadoRespuestaRuc.Encontrado:
                    var e = r.Empresa!;
                    e.Fuente = proveedor.Nombre;
                    e.FechaConsultaFuente = DateTime.UtcNow;
                    try
                    {
                        await repo.UpsertAsync(e, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning("No se pudo guardar la empresa traida de {Proveedor} ({Tipo}); se responde igual.",
                            proveedor.Nombre, ex.GetType().Name);
                    }
                    return new(EstadoEmpresa.Externo, e, proveedor.Nombre);
                case EstadoRespuestaRuc.NoExiste:
                    return new(EstadoEmpresa.NoEncontrado, null, proveedor.Nombre);
            }
        }

        return local is not null
            ? new(EstadoEmpresa.LocalDesactualizado, local, null)
            : new(EstadoEmpresa.ProveedorNoDisponible, null, null);
    }
}

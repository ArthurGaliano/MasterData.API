using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using MasterData.Application;
using MasterData.Domain;
using MasterData.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace MasterData.Api;

public sealed record PersonaDto(
    string TipoDocumento, string NumeroDocumento, string Nombres,
    string? ApellidoPaterno, string? ApellidoMaterno, string NombreCompleto,
    string? FechaNacimiento, string? Nacionalidad, string Fuente,
    bool Verificado, string? FechaVerificacion);

[ApiController]
[Route("api/v1/personas")]
public sealed class PersonasController(
    ResolverPersonaService resolver,
    IPersonaRepository personas,
    IConsultaLogRepository logRepo) : ControllerBase
{
    /// <summary>Consulta una persona por DNI (8 digitos). Cascada: BD propia -> externos -> persistir.</summary>
    [HttpGet("dni/{numero}")]
    public async Task<IActionResult> Dni(string numero, CancellationToken ct)
    {
        var apiKey = HttpContext.Items[ApiKeyMiddleware.ItemKey] as ApiKeyInfo;

        if (!Documento.EsDniValido(numero))
        {
            await Log(apiKey, Documento.Dni, numero, "invalido", null, 0, ct);
            return Problem(statusCode: 400, title: "DNI invalido", detail: "El DNI debe tener 8 digitos numericos.");
        }

        var sw = Stopwatch.StartNew();
        var r = await resolver.ResolverAsync(Documento.Dni, numero, ct);
        sw.Stop();

        var resultado = r.Estado switch
        {
            EstadoResolucion.Local => "local",
            EstadoResolucion.Externo => "externo",
            EstadoResolucion.ProveedoresCaidos => "proveedores-caidos",
            _ => "no-encontrado"
        };
        await Log(apiKey, Documento.Dni, numero, resultado, r.Proveedor, (int)sw.ElapsedMilliseconds, ct);

        return r.Estado switch
        {
            EstadoResolucion.Local or EstadoResolucion.Externo => Ok(Map(r.Persona!, r.Estado)),
            EstadoResolucion.ProveedoresCaidos => Problem(statusCode: 503,
                title: "Proveedores no disponibles",
                detail: "No hay dato local y todos los proveedores externos estan caidos."),
            _ => Problem(statusCode: 404, title: "No encontrado",
                detail: $"No se encontro la persona con DNI {numero}.")
        };
    }

    /// <summary>El consumidor confirma que el dato es correcto -> Verificado=1 (queda quien y cuando).</summary>
    [HttpPost("dni/{numero}/verificar")]
    public async Task<IActionResult> Verificar(string numero, CancellationToken ct)
    {
        if (!Documento.EsDniValido(numero))
            return Problem(statusCode: 400, title: "DNI invalido", detail: "El DNI debe tener 8 digitos numericos.");

        var apiKey = HttpContext.Items[ApiKeyMiddleware.ItemKey] as ApiKeyInfo;
        var ok = await personas.MarcarVerificadoAsync(Documento.Dni, numero, apiKey?.Id, ct);
        return ok
            ? Ok(new { numeroDocumento = numero, verificado = true })
            : Problem(statusCode: 404, title: "No encontrado",
                detail: $"No existe la persona con DNI {numero} para verificar.");
    }

    private Task Log(ApiKeyInfo? k, string tipo, string numero, string resultado, string? prov, int ms, CancellationToken ct) =>
        logRepo.RegistrarAsync(new ConsultaLogEntry(
            k?.Id, DocumentoHasher.Hash(tipo, numero), tipo, resultado, prov, ms), ct);

    private static PersonaDto Map(Persona p, EstadoResolucion estado) => new(
        Documento.Etiqueta(p.TipoDocumento), p.NumeroDocumento, p.Nombres,
        p.ApellidoPaterno, p.ApellidoMaterno, p.NombreCompleto,
        p.FechaNacimiento?.ToString("yyyy-MM-dd"), p.Nacionalidad,
        estado == EstadoResolucion.Externo ? "externo" : "local",
        p.Verificado, p.FechaVerificacion?.ToString("yyyy-MM-ddTHH:mm:ssZ"));
}

// --- Administracion (gestion de API keys y consumo facturable) -------------
public sealed record CrearApiKeyRequest(string ClienteNombre, string? Plan, int? LimiteDiario);

[ApiController]
[Route("api/v1/admin")]
public sealed class AdminController(
    ApiKeyService apiKeys,
    ConsumoRepository consumo,
    SecurityOptions security) : ControllerBase
{
    private bool AdminAutorizado()
    {
        var presented = Request.Headers["X-Admin-Token"].FirstOrDefault() ?? "";
        return !string.IsNullOrEmpty(security.AdminToken) &&
               CryptographicOperations.FixedTimeEquals(
                   Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(security.AdminToken));
    }

    /// <summary>Crea una API key. Devuelve el valor en claro UNA sola vez.</summary>
    [HttpPost("apikeys")]
    public async Task<IActionResult> Crear([FromBody] CrearApiKeyRequest req, CancellationToken ct)
    {
        if (!AdminAutorizado()) return Unauthorized();
        var key = await apiKeys.GenerarAsync(
            req.ClienteNombre, req.Plan ?? "free", req.LimiteDiario ?? 1000, ct);
        return Ok(new { apiKey = key, aviso = "Guardalo ahora: no se vuelve a mostrar." });
    }

    /// <summary>Consultas facturables de una API key en un rango [desde, hasta).</summary>
    [HttpGet("consumo")]
    public async Task<IActionResult> Consumo(int apiKeyId, DateTime desde, DateTime hasta, CancellationToken ct)
    {
        if (!AdminAutorizado()) return Unauthorized();
        var total = await consumo.ConsultasFacturablesAsync(apiKeyId, desde, hasta, ct);
        return Ok(new { apiKeyId, desde, hasta, consultasFacturables = total });
    }
}

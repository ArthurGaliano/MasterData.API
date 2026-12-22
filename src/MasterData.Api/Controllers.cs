using System.Diagnostics;
using System.Globalization;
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

/// <summary>Datos corregidos que envia el consumidor (PUT). La clave (tipo+numero) va en la ruta.</summary>
public sealed record CorregirPersonaRequest(
    string Nombres, string? ApellidoPaterno, string? ApellidoMaterno,
    string? FechaNacimiento, string? Nacionalidad, string? Email);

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

    /// <summary>El consumidor corrige los datos y quedan verificados (Verificado=1, Fuente=correccion-consumidor).
    /// 404 si el DNI no existe localmente (no se crean registros nuevos por esta via).</summary>
    [HttpPut("dni/{numero}")]
    public async Task<IActionResult> Corregir(string numero, [FromBody] CorregirPersonaRequest req, CancellationToken ct)
    {
        if (!Documento.EsDniValido(numero))
            return Problem(statusCode: 400, title: "DNI invalido", detail: "El DNI debe tener 8 digitos numericos.");
        if (string.IsNullOrWhiteSpace(req.Nombres))
            return Problem(statusCode: 400, title: "Nombres requerido", detail: "El campo 'nombres' no puede ir vacio.");

        DateTime? fnac = null;
        if (!string.IsNullOrWhiteSpace(req.FechaNacimiento))
        {
            if (!DateTime.TryParse(req.FechaNacimiento, CultureInfo.InvariantCulture, DateTimeStyles.None, out var f))
                return Problem(statusCode: 400, title: "fechaNacimiento invalida", detail: "Formato esperado: yyyy-MM-dd.");
            fnac = f;
        }

        var apiKey = HttpContext.Items[ApiKeyMiddleware.ItemKey] as ApiKeyInfo;
        var correccion = new Persona
        {
            TipoDocumento = Documento.Dni, NumeroDocumento = numero,
            Nombres = req.Nombres.Trim(),
            ApellidoPaterno = req.ApellidoPaterno?.Trim(),
            ApellidoMaterno = req.ApellidoMaterno?.Trim(),
            FechaNacimiento = fnac,
            Nacionalidad = req.Nacionalidad?.Trim(),
            Email = req.Email?.Trim()
        };
        var ok = await personas.CorregirYVerificarAsync(correccion, apiKey?.Id, ct);
        if (!ok)
            return Problem(statusCode: 404, title: "No encontrado", detail: $"No existe la persona con DNI {numero}.");

        var actualizado = await personas.BuscarAsync(Documento.Dni, numero, ct);
        return Ok(Map(actualizado!, EstadoResolucion.Local));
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

public sealed record EmpresaDto(
    string Ruc, string RazonSocial, string Estado, string Condicion, string? Direccion,
    string Fuente, string FechaConsulta, bool Desactualizado);

[ApiController]
[Route("api/v1/empresas")]
public sealed class EmpresasController(
    ResolverEmpresaService resolver,
    IConsultaLogRepository logRepo) : ControllerBase
{
    /// <summary>Consulta una empresa por RUC (11 digitos, digito verificador). BD propia vigente -> Decolecta -> persistir.
    /// Con el proveedor no disponible responde el registro vencido (desactualizado=true) o 503.</summary>
    [HttpGet("ruc/{numero}")]
    public async Task<IActionResult> Ruc(string numero, CancellationToken ct)
    {
        var apiKey = HttpContext.Items[ApiKeyMiddleware.ItemKey] as ApiKeyInfo;

        if (!Documento.EsRucValido(numero))
        {
            await Log(apiKey, numero, "invalido", null, 0);
            return Problem(statusCode: 400, title: "RUC invalido",
                detail: "El RUC debe tener 11 digitos numericos y un digito verificador correcto.");
        }

        var sw = Stopwatch.StartNew();
        var r = await resolver.ResolverAsync(numero, ct);
        sw.Stop();

        var resultado = r.Estado switch
        {
            EstadoEmpresa.Local => "local",
            EstadoEmpresa.LocalDesactualizado => "local-desactualizado",
            EstadoEmpresa.Externo => "externo",
            EstadoEmpresa.ProveedorNoDisponible => "proveedores-caidos",
            _ => "no-encontrado"
        };
        await Log(apiKey, numero, resultado, r.Proveedor, (int)sw.ElapsedMilliseconds);

        return r.Estado switch
        {
            EstadoEmpresa.NoEncontrado => Problem(statusCode: 404, title: "No encontrado",
                detail: $"No se encontro la empresa con RUC {numero}."),
            EstadoEmpresa.ProveedorNoDisponible => Problem(statusCode: 503, title: "Proveedor no disponible",
                detail: "No hay dato local y el proveedor externo no esta disponible."),
            _ => Ok(Map(r.Empresa!, r.Estado))
        };
    }

    // Sin el token de la peticion: si el cliente corta, la consulta ya hecha igual se cuenta para el tope.
    private Task Log(ApiKeyInfo? k, string numero, string resultado, string? prov, int ms) =>
        logRepo.RegistrarAsync(new ConsultaLogEntry(
            k?.Id, DocumentoHasher.Hash(Documento.Ruc, numero), Documento.Ruc, resultado, prov, ms), CancellationToken.None);

    private static EmpresaDto Map(Empresa e, EstadoEmpresa estado) => new(
        e.Ruc, e.RazonSocial, e.Estado, e.Condicion, e.Direccion,
        estado == EstadoEmpresa.Externo ? "externo" : "local",
        e.FechaConsultaFuente.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        estado == EstadoEmpresa.LocalDesactualizado);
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

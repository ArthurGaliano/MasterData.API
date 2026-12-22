using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using MasterData.Application;
using MasterData.Domain;
using Microsoft.Extensions.Logging;

namespace MasterData.Infrastructure;

public sealed class DecolectaOptions
{
    public const string Section = "Decolecta";
    /// <summary>Bearer de Decolecta. Vive en el app setting Decolecta__Token; vacio = proveedor no disponible.</summary>
    public string Token { get; set; } = "";
    /// <summary>Tope mensual propio de consultas a Decolecta (el plan gratuito da 100).</summary>
    public int TopeMensual { get; set; } = 90;
}

/// <summary>Consulta de RUC a Decolecta (SUNAT). Nunca lanza por fallos del proveedor: los devuelve como NoDisponible.</summary>
public sealed class DecolectaRucClient(HttpClient http, DecolectaOptions options, ILogger<DecolectaRucClient> log) : IProveedorRuc
{
    public const string NombreCliente = "decolecta";
    public const string Url = "https://api.decolecta.com/v1/sunat/ruc";
    public static readonly TimeSpan Espera = TimeSpan.FromSeconds(4);

    private static readonly RespuestaRuc NoDisponible = new(EstadoRespuestaRuc.NoDisponible);

    public string Nombre => "decolecta";

    private sealed record Ruc(
        [property: JsonPropertyName("razon_social")] string? RazonSocial,
        [property: JsonPropertyName("estado")] string? Estado,
        [property: JsonPropertyName("condicion")] string? Condicion,
        [property: JsonPropertyName("direccion")] string? Direccion);

    /// <summary>Trim y largo maximo de la columna: un exceso no debe romper el guardado de una consulta ya pagada.</summary>
    private static string? Recortar(string? valor, int max)
    {
        var t = valor?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        return t.Length <= max ? t : t[..max].TrimEnd();
    }

    public async Task<RespuestaRuc> ConsultarAsync(string ruc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.Token))
        {
            log.LogWarning("Decolecta:Token no esta configurado; la consulta de RUC queda como proveedor no disponible.");
            return NoDisponible;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{Url}?numero={Uri.EscapeDataString(ruc)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
            using var res = await http.SendAsync(req, ct);

            switch (res.StatusCode)
            {
                case HttpStatusCode.OK:
                    var d = await res.Content.ReadFromJsonAsync<Ruc>(ct);
                    if (string.IsNullOrWhiteSpace(d?.RazonSocial))
                    {
                        log.LogWarning("Decolecta respondio 200 sin razon social.");
                        return NoDisponible;
                    }
                    return new(EstadoRespuestaRuc.Encontrado, new Empresa
                    {
                        Ruc = ruc,
                        RazonSocial = Recortar(d.RazonSocial, 300)!,
                        Estado = Recortar(d.Estado, 40) ?? "",
                        Condicion = Recortar(d.Condicion, 40) ?? "",
                        Direccion = Recortar(d.Direccion, 400)
                    });
                case HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity:
                    return new(EstadoRespuestaRuc.NoExiste);
                case HttpStatusCode.Unauthorized:
                    log.LogWarning("Decolecta respondio 401: token invalido o cupo agotado.");
                    return NoDisponible;
                default:
                    log.LogWarning("Decolecta respondio {Status}.", (int)res.StatusCode);
                    return NoDisponible;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Decolecta fallo o agoto la espera.");
            return NoDisponible;
        }
    }
}

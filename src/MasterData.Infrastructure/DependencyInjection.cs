using Dapper;
using MasterData.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MasterData.Infrastructure;

/// <summary>Consulta de consumo facturable por API key y periodo (criterio 11).</summary>
public sealed class ConsumoRepository(SqlConnectionFactory factory)
{
    public async Task<int> ConsultasFacturablesAsync(int apiKeyId, DateTime desde, DateTime hasta, CancellationToken ct)
    {
        await using var cn = factory.Create();
        return await cn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM masterdata.ConsultaLog " +
            "WHERE ApiKeyId=@apiKeyId AND Fecha >= @desde AND Fecha < @hasta AND Resultado <> 'invalido'",
            new { apiKeyId, desde, hasta }, cancellationToken: ct));
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var connStr = config.GetConnectionString("MasterData")
            ?? throw new InvalidOperationException("Falta ConnectionStrings:MasterData (no se versiona; viene de env/User Secrets/Key Vault).");

        var security = new SecurityOptions();
        config.GetSection(SecurityOptions.Section).Bind(security);
        if (string.IsNullOrWhiteSpace(security.ApiKeyPepper))
            throw new InvalidOperationException("Falta Security:ApiKeyPepper (secreto, no se versiona).");

        services.AddSingleton(new SqlConnectionFactory(connStr));
        services.AddSingleton(security);
        services.AddScoped<IPersonaRepository, PersonaRepository>();
        services.AddScoped<IConsultaLogRepository, ConsultaLogRepository>();
        services.AddScoped<ApiKeyService>();
        services.AddScoped<ConsumoRepository>();
        services.AddScoped<ResolverPersonaService>();

        // Sin Bind: un TopeMensual no numerico no debe tumbar el arranque (tambien cae el DNI).
        var decolecta = new DecolectaOptions
        {
            Token = config[$"{DecolectaOptions.Section}:Token"] ?? "",
            TopeMensual = int.TryParse(config[$"{DecolectaOptions.Section}:TopeMensual"], out var tope) ? tope : 90
        };
        services.AddSingleton(decolecta);
        services.AddHttpClient(DecolectaRucClient.NombreCliente, c => c.Timeout = DecolectaRucClient.Espera);
        // La URI de Decolecta lleva el RUC: el HttpClient no la registra.
        services.AddLogging(b => b.AddFilter("System.Net.Http.HttpClient." + DecolectaRucClient.NombreCliente, LogLevel.None));
        services.AddScoped<IEmpresaRepository, EmpresaRepository>();
        services.AddScoped<IProveedorRuc>(sp => new DecolectaRucClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(DecolectaRucClient.NombreCliente),
            decolecta, sp.GetRequiredService<ILogger<DecolectaRucClient>>()));
        services.AddScoped(sp => new ResolverEmpresaService(
            sp.GetRequiredService<IEmpresaRepository>(),
            sp.GetRequiredService<IConsultaLogRepository>(),
            sp.GetRequiredService<IProveedorRuc>(),
            decolecta.TopeMensual,
            sp.GetRequiredService<ILogger<ResolverEmpresaService>>()));
        // Fase 1: ningun IProveedorConsultaExterna registrado. Cada proveedor se agregara
        // como su propia feature: services.AddScoped<IProveedorConsultaExterna, ApisNetPe>();
        return services;
    }
}

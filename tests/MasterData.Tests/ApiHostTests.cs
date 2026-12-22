using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace MasterData.Tests;

/// <summary>Host real de la API con configuracion ficticia: sin base ni red. El 401 sale del middleware antes de tocar la BD.</summary>
public class ApiHostTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ApiHostTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(b => b
            .UseSetting("ConnectionStrings:MasterData", "Server=ficticio;Database=x")
            .UseSetting("Security:ApiKeyPepper", "pepper-ficticio"));

    // Criterio 14: no hay Decolecta:Token y el host arranca.
    // Criterios 11 y 12: personas y empresas exigen X-Api-Key.
    [Theory]
    [InlineData("/api/v1/personas/dni/12345678")]
    [InlineData("/api/v1/empresas/ruc/20131312955")]
    [InlineData("/API/V1/EMPRESAS/RUC/20131312955")]
    [InlineData("/api/v1/empresas/ruc/no-es-un-ruc")]
    public async Task Sin_api_key_responde_401(string ruta)
    {
        var client = _factory.CreateClient();
        var res = await client.GetAsync(ruta);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    // Correccion 4: un TopeMensual no numerico no tumba el arranque (tambien cae el DNI de la garita).
    [Fact]
    public async Task TopeMensual_no_numerico_no_tumba_el_arranque()
    {
        var factory = _factory.WithWebHostBuilder(b => b.UseSetting("Decolecta:TopeMensual", "noventa"));
        var res = await factory.CreateClient().GetAsync("/api/v1/personas/dni/12345678");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}

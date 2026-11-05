using MasterData.Application;
using MasterData.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MasterData.Tests;

public class ResolverPersonaServiceTests
{
    private static Persona Dni(string n) => new() { TipoDocumento = Documento.Dni, NumeroDocumento = n, Nombres = "TEST" };

    private sealed class FakeRepo : IPersonaRepository
    {
        public readonly Dictionary<string, Persona> Data = new();
        public readonly List<Persona> Upserts = new();
        public Task<Persona?> BuscarAsync(string t, string n, CancellationToken ct) =>
            Task.FromResult(Data.TryGetValue($"{t}-{n}", out var p) ? p : null);
        public Task UpsertAsync(Persona p, CancellationToken ct) { Upserts.Add(p); return Task.CompletedTask; }
        public Task<bool> MarcarVerificadoAsync(string t, string n, int? apiKeyId, CancellationToken ct)
        {
            if (!Data.TryGetValue($"{t}-{n}", out var p)) return Task.FromResult(false);
            p.Verificado = true; return Task.FromResult(true);
        }
        public Task<bool> CorregirYVerificarAsync(Persona c, int? apiKeyId, CancellationToken ct)
        {
            var k = $"{c.TipoDocumento}-{c.NumeroDocumento}";
            if (!Data.ContainsKey(k)) return Task.FromResult(false);
            c.Verificado = true; c.Fuente = "correccion-consumidor"; Data[k] = c;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeProveedor(string nombre, Func<Persona?> comportamiento) : IProveedorConsultaExterna
    {
        public string Nombre => nombre;
        public Task<Persona?> ConsultarAsync(string t, string n, CancellationToken ct) => Task.FromResult(comportamiento());
    }

    private static ResolverPersonaService Sut(IPersonaRepository repo, params IProveedorConsultaExterna[] provs) =>
        new(repo, provs, NullLogger<ResolverPersonaService>.Instance);

    [Fact]
    public async Task Hit_local_responde_local_sin_tocar_proveedores()
    {
        var repo = new FakeRepo { Data = { ["01-12345678"] = Dni("12345678") } };
        var prov = new FakeProveedor("x", () => throw new Exception("no debio llamarse"));
        var r = await Sut(repo, prov).ResolverAsync(Documento.Dni, "12345678", default);
        Assert.Equal(EstadoResolucion.Local, r.Estado);
        Assert.Empty(repo.Upserts);
    }

    [Fact]
    public async Task Sin_proveedores_devuelve_NoEncontrado()
    {
        var r = await Sut(new FakeRepo()).ResolverAsync(Documento.Dni, "12345678", default);
        Assert.Equal(EstadoResolucion.NoEncontrado, r.Estado);
    }

    [Fact]
    public async Task Hit_externo_persiste_y_devuelve_externo()
    {
        var repo = new FakeRepo();
        var prov = new FakeProveedor("apis.net.pe", () => Dni("12345678"));
        var r = await Sut(repo, prov).ResolverAsync(Documento.Dni, "12345678", default);
        Assert.Equal(EstadoResolucion.Externo, r.Estado);
        Assert.Equal("apis.net.pe", r.Proveedor);
        Assert.Single(repo.Upserts);
        Assert.Equal("apis.net.pe", repo.Upserts[0].Fuente);
    }

    [Fact]
    public async Task Primer_proveedor_falla_cae_al_segundo()
    {
        var repo = new FakeRepo();
        var p1 = new FakeProveedor("caido", () => throw new Exception("timeout"));
        var p2 = new FakeProveedor("ok", () => Dni("12345678"));
        var r = await Sut(repo, p1, p2).ResolverAsync(Documento.Dni, "12345678", default);
        Assert.Equal(EstadoResolucion.Externo, r.Estado);
        Assert.Equal("ok", r.Proveedor);
    }

    [Fact]
    public async Task Todos_los_proveedores_caidos_devuelve_ProveedoresCaidos()
    {
        var p1 = new FakeProveedor("c1", () => throw new Exception("down"));
        var p2 = new FakeProveedor("c2", () => throw new Exception("down"));
        var r = await Sut(new FakeRepo(), p1, p2).ResolverAsync(Documento.Dni, "12345678", default);
        Assert.Equal(EstadoResolucion.ProveedoresCaidos, r.Estado);
    }

    [Theory]
    [InlineData("12345678", true)]
    [InlineData("1234567", false)]
    [InlineData("123456789", false)]
    [InlineData("1234567a", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Validacion_DNI(string? numero, bool esperado) =>
        Assert.Equal(esperado, Documento.EsDniValido(numero));
}

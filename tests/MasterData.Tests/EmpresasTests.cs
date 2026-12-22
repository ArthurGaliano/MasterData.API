using System.Net;
using System.Text;
using MasterData.Api;
using MasterData.Application;
using MasterData.Domain;
using MasterData.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MasterData.Tests;

public class EmpresasTests
{
    private const string Ruc20 = "20131312955";
    private const string Ruc10 = "10123456781";
    private const string Json200 =
        """{"razon_social":"SUNAT","numero_documento":"20131312955","estado":"ACTIVO","condicion":"HABIDO","direccion":"AV. GARCILASO DE LA VEGA NRO 1472"}""";

    private sealed class FakeEmpresaRepo : IEmpresaRepository
    {
        public readonly Dictionary<string, Empresa> Data = new();
        public int Upserts;
        public bool FallaAlGuardar;
        public Task<Empresa?> BuscarAsync(string ruc, CancellationToken ct) =>
            Task.FromResult(Data.TryGetValue(ruc, out var e) ? e : null);
        public Task UpsertAsync(Empresa e, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (FallaAlGuardar) throw new InvalidOperationException("datos personales: RAZON SA");
            Upserts++; Data[e.Ruc] = e; return Task.CompletedTask;
        }
    }

    private sealed class FakeLogRepo : IConsultaLogRepository
    {
        public readonly List<ConsultaLogEntry> Entries = new();
        public int PrevioDelMes;
        public Task RegistrarAsync(ConsultaLogEntry e, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Entries.Add(e); return Task.CompletedTask;
        }
        public Task<int> ContarPorProveedorAsync(string proveedor, DateTime desdeUtc, CancellationToken ct) =>
            Task.FromResult(PrevioDelMes + Entries.Count(e => e.Proveedor == proveedor));
    }

    private sealed class FakeHandler(Func<HttpResponseMessage> respuesta) : HttpMessageHandler
    {
        public int Llamadas;
        public HttpRequestMessage? Ultima;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Llamadas++; Ultima = request;
            return Task.FromResult(respuesta());
        }
    }

    private static HttpResponseMessage Resp(HttpStatusCode code, string body = "{}") =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Entorno
    {
        public FakeEmpresaRepo Repo = new();
        public FakeLogRepo Log = new();
        public FakeHandler Handler;
        public EmpresasController Controller;
        public CapturaLogger<ResolverEmpresaService> Logs = new();

        public Entorno(Func<HttpResponseMessage> respuesta, string token = "token-de-prueba", int tope = 90)
        {
            Handler = new FakeHandler(respuesta);
            var cliente = new DecolectaRucClient(new HttpClient(Handler), new DecolectaOptions { Token = token },
                NullLogger<DecolectaRucClient>.Instance);
            var servicios = new ServiceCollection().AddLogging().AddControllers().Services.BuildServiceProvider();
            Controller = new EmpresasController(new ResolverEmpresaService(Repo, Log, cliente, tope, Logs), Log)
            {
                ControllerContext = new() { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = servicios } }
            };
        }

        public async Task<IActionResult> Consultar(string ruc, CancellationToken ct = default) => await Controller.Ruc(ruc, ct);
    }

    private static Empresa Guardada(string ruc, int dias) => new()
    {
        Ruc = ruc, RazonSocial = "VIEJA SA", Estado = "ACTIVO", Condicion = "HABIDO", Fuente = "decolecta",
        FechaConsultaFuente = DateTime.UtcNow.AddDays(-dias)
    };

    private static int Status(IActionResult r) => r switch
    {
        OkObjectResult ok => ok.StatusCode ?? 200,
        ObjectResult o => o.StatusCode!.Value,
        _ => throw new InvalidOperationException(r.GetType().Name)
    };

    private static EmpresaDto Dto(IActionResult r) => (EmpresaDto)((OkObjectResult)r).Value!;

    // Criterio 1
    [Fact]
    public async Task Ruc_nuevo_se_trae_de_Decolecta_se_guarda_y_responde_externo()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.OK, Json200));
        var r = await e.Consultar(Ruc20);

        Assert.Equal(200, Status(r));
        var dto = Dto(r);
        Assert.Equal("externo", dto.Fuente);
        Assert.False(dto.Desactualizado);
        Assert.Equal("SUNAT", dto.RazonSocial);
        Assert.Equal("ACTIVO", dto.Estado);
        Assert.Equal("HABIDO", dto.Condicion);
        Assert.Equal("AV. GARCILASO DE LA VEGA NRO 1472", dto.Direccion);
        Assert.Equal(1, e.Repo.Upserts);
        Assert.Equal(Ruc20, e.Repo.Data[Ruc20].Ruc);
        Assert.Equal("Bearer token-de-prueba", e.Handler.Ultima!.Headers.Authorization!.ToString());
        Assert.Equal("https://api.decolecta.com/v1/sunat/ruc?numero=" + Ruc20, e.Handler.Ultima.RequestUri!.ToString());
    }

    // Criterio 2
    [Fact]
    public async Task Segunda_consulta_responde_local_sin_llamar_a_Decolecta()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.OK, Json200));
        await e.Consultar(Ruc20);
        var r = await e.Consultar(Ruc20);

        Assert.Equal("local", Dto(r).Fuente);
        Assert.False(Dto(r).Desactualizado);
        Assert.Equal(1, e.Handler.Llamadas);
    }

    // Criterio 2 (borde de la vigencia: 30 dias o menos es vigente)
    [Fact]
    public async Task Registro_de_29_dias_es_vigente()
    {
        var e = new Entorno(() => throw new Exception("no debio llamarse"));
        e.Repo.Data[Ruc20] = Guardada(Ruc20, 29);
        Assert.Equal("local", Dto(await e.Consultar(Ruc20)).Fuente);
        Assert.Equal(0, e.Handler.Llamadas);
    }

    // Criterio 3
    [Fact]
    public async Task Registro_de_mas_de_30_dias_se_vuelve_a_consultar_y_se_actualiza()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.OK, Json200));
        e.Repo.Data[Ruc20] = Guardada(Ruc20, 31);
        var r = await e.Consultar(Ruc20);

        Assert.Equal("externo", Dto(r).Fuente);
        Assert.Equal(1, e.Handler.Llamadas);
        Assert.Equal(1, e.Repo.Upserts);
        Assert.Equal("SUNAT", e.Repo.Data[Ruc20].RazonSocial);
        Assert.True(e.Repo.Data[Ruc20].FechaConsultaFuente > DateTime.UtcNow.AddMinutes(-1));
    }

    // Criterio 4
    [Fact]
    public async Task Decolecta_caido_con_registro_vencido_responde_desactualizado()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.InternalServerError));
        e.Repo.Data[Ruc20] = Guardada(Ruc20, 60);
        var r = await e.Consultar(Ruc20);

        Assert.Equal(200, Status(r));
        Assert.True(Dto(r).Desactualizado);
        Assert.Equal("VIEJA SA", Dto(r).RazonSocial);
        Assert.Equal("local", Dto(r).Fuente);
        Assert.Equal("local-desactualizado", e.Log.Entries.Single().Resultado);
        Assert.Null(e.Log.Entries.Single().Proveedor);
    }

    // Criterio 4 y 5: el timeout (TaskCanceledException del HttpClient) y el fallo de red son "no disponible"
    [Fact]
    public async Task Excepcion_de_red_o_timeout_es_proveedor_no_disponible()
    {
        var e = new Entorno(() => throw new TaskCanceledException("timeout"));
        e.Repo.Data[Ruc20] = Guardada(Ruc20, 60);
        Assert.True(Dto(await e.Consultar(Ruc20)).Desactualizado);

        var sinRegistro = new Entorno(() => throw new HttpRequestException("caido"));
        Assert.Equal(503, Status(await sinRegistro.Consultar(Ruc20)));
    }

    // Criterio 5
    [Fact]
    public async Task Decolecta_caido_sin_registro_responde_503()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.BadGateway));
        var r = await e.Consultar(Ruc20);

        Assert.Equal(503, Status(r));
        Assert.Equal("proveedores-caidos", e.Log.Entries.Single().Resultado);
        Assert.Null(e.Log.Entries.Single().Proveedor);
        Assert.Equal(0, e.Repo.Upserts);
    }

    // Criterio 6
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Decolecta_401_o_429_nunca_llega_al_consumidor(HttpStatusCode codigo)
    {
        var sinRegistro = new Entorno(() => Resp(codigo, """{"error":"Apikey Required / Limit Exceeded"}"""));
        Assert.Equal(503, Status(await sinRegistro.Consultar(Ruc20)));
        Assert.Null(sinRegistro.Log.Entries.Single().Proveedor);

        var conVencido = new Entorno(() => Resp(codigo));
        conVencido.Repo.Data[Ruc20] = Guardada(Ruc20, 60);
        var r = await conVencido.Consultar(Ruc20);
        Assert.Equal(200, Status(r));
        Assert.True(Dto(r).Desactualizado);
    }

    // Criterio 6 (el cliente no registra el token)
    [Fact]
    public async Task El_401_se_registra_como_warning_sin_el_token()
    {
        var logger = new CapturaLogger<DecolectaRucClient>();
        var cliente = new DecolectaRucClient(new HttpClient(new FakeHandler(() => Resp(HttpStatusCode.Unauthorized))),
            new DecolectaOptions { Token = "secreto-123" }, logger);

        var r = await cliente.ConsultarAsync(Ruc20, default);

        Assert.Equal(EstadoRespuestaRuc.NoDisponible, r.Estado);
        var linea = Assert.Single(logger.Lineas);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, linea.Nivel);
        Assert.DoesNotContain("secreto-123", linea.Mensaje);
    }

    public sealed class CapturaLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public readonly List<(Microsoft.Extensions.Logging.LogLevel Nivel, string Mensaje)> Lineas = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel l) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel l, Microsoft.Extensions.Logging.EventId id,
            TState state, Exception? ex, Func<TState, Exception?, string> f) => Lineas.Add((l, f(state, ex)));
    }

    // Correccion 1a: si el cliente corta mientras Decolecta responde, la consulta igual se guarda y se cuenta
    [Fact]
    public async Task Cancelacion_de_la_peticion_no_evita_guardar_ni_contar_la_consulta()
    {
        using var cts = new CancellationTokenSource();
        var e = new Entorno(() => { cts.Cancel(); return Resp(HttpStatusCode.OK, Json200); });
        var r = await e.Consultar(Ruc20, cts.Token);

        Assert.Equal("externo", Dto(r).Fuente);
        Assert.Equal(1, e.Repo.Upserts);
        Assert.Equal("decolecta", Assert.Single(e.Log.Entries).Proveedor);
    }

    // Correccion 1b: si guardar falla tras un 200, igual se cuenta y se responde el dato
    [Fact]
    public async Task Upsert_que_falla_tras_un_200_igual_cuenta_y_responde_externo()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.OK, Json200));
        e.Repo.FallaAlGuardar = true;
        var r = await e.Consultar(Ruc20);

        Assert.Equal(200, Status(r));
        Assert.Equal("externo", Dto(r).Fuente);
        Assert.Equal("SUNAT", Dto(r).RazonSocial);
        var log = Assert.Single(e.Log.Entries);
        Assert.Equal(("externo", "decolecta"), (log.Resultado, log.Proveedor));
        var linea = Assert.Single(e.Logs.Lineas);
        Assert.Equal(LogLevel.Warning, linea.Nivel);
        Assert.DoesNotContain("RAZON SA", linea.Mensaje);
        Assert.DoesNotContain(Ruc20, linea.Mensaje);
    }

    // Correccion 3: los largos de columna se respetan antes de guardar
    [Fact]
    public async Task Cliente_recorta_a_los_largos_de_columna()
    {
        var largo = new string('A', 500);
        var cuerpo = $$"""{"razon_social":"{{largo}}","estado":"{{largo}}","condicion":"{{largo}}","direccion":"{{largo}}"}""";
        var cliente = new DecolectaRucClient(new HttpClient(new FakeHandler(() => Resp(HttpStatusCode.OK, cuerpo))),
            new DecolectaOptions { Token = "t" }, NullLogger<DecolectaRucClient>.Instance);

        var emp = (await cliente.ConsultarAsync(Ruc20, default)).Empresa!;

        Assert.Equal(300, emp.RazonSocial.Length);
        Assert.Equal(40, emp.Estado.Length);
        Assert.Equal(40, emp.Condicion.Length);
        Assert.Equal(400, emp.Direccion!.Length);
    }

    // Criterio 7
    [Fact]
    public async Task Con_90_consultas_en_el_mes_no_llama_a_Decolecta()
    {
        var sinRegistro = new Entorno(() => throw new Exception("no debio llamarse")) { };
        sinRegistro.Log.PrevioDelMes = 90;
        Assert.Equal(503, Status(await sinRegistro.Consultar(Ruc20)));
        Assert.Equal(0, sinRegistro.Handler.Llamadas);

        var conVencido = new Entorno(() => throw new Exception("no debio llamarse"));
        conVencido.Log.PrevioDelMes = 90;
        conVencido.Repo.Data[Ruc20] = Guardada(Ruc20, 60);
        Assert.True(Dto(await conVencido.Consultar(Ruc20)).Desactualizado);
        Assert.Equal(0, conVencido.Handler.Llamadas);
    }

    [Fact]
    public async Task Con_89_consultas_todavia_llama_y_el_tope_es_configurable()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.OK, Json200));
        e.Log.PrevioDelMes = 89;
        Assert.Equal("externo", Dto(await e.Consultar(Ruc20)).Fuente);

        var conTope = new Entorno(() => throw new Exception("no debio llamarse"), tope: 5);
        conTope.Log.PrevioDelMes = 5;
        Assert.Equal(503, Status(await conTope.Consultar(Ruc20)));
    }

    // Criterio 8
    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"message":"not found"}""")]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"message":"ruc no valido"}""")]
    public async Task Ruc_inexistente_responde_404_no_crea_fila_y_cuenta_para_el_tope(HttpStatusCode codigo, string cuerpo)
    {
        var e = new Entorno(() => Resp(codigo, cuerpo));
        var r = await e.Consultar(Ruc20);

        Assert.Equal(404, Status(r));
        Assert.Empty(e.Repo.Data);
        Assert.Equal(0, e.Repo.Upserts);
        var log = Assert.Single(e.Log.Entries);
        Assert.Equal("no-encontrado", log.Resultado);
        Assert.Equal("decolecta", log.Proveedor);
    }

    // Criterio 9
    [Theory]
    [InlineData("2013131295")]      // 10 digitos
    [InlineData("201313129555")]    // 12 digitos
    [InlineData("2013131295A")]     // letra
    [InlineData("20131312956")]     // digito verificador incorrecto
    public async Task Ruc_mal_formado_o_con_digito_incorrecto_responde_400_sin_llamar(string ruc)
    {
        var e = new Entorno(() => throw new Exception("no debio llamarse"));
        var r = await e.Consultar(ruc);

        Assert.Equal(400, Status(r));
        Assert.Equal(0, e.Handler.Llamadas);
        Assert.Equal("invalido", e.Log.Entries.Single().Resultado);
    }

    [Theory]
    [InlineData(Ruc20, true)]
    [InlineData(Ruc10, true)]
    [InlineData("20000000010", true)]   // resto 1 -> 10 -> digito 0
    [InlineData("20000000061", true)]   // resto 0 -> 11 -> digito 1
    [InlineData("20131312956", false)]
    [InlineData("20000000011", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Validacion_RUC_modulo_11(string? ruc, bool esperado) =>
        Assert.Equal(esperado, Documento.EsRucValido(ruc));

    // Criterio 10
    [Fact]
    public async Task Ruc_que_empieza_con_10_se_resuelve_igual_que_uno_con_20()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.OK, Json200));
        var r = await e.Consultar(Ruc10);

        Assert.Equal(200, Status(r));
        Assert.Equal("externo", Dto(r).Fuente);
        Assert.Equal(Ruc10, Dto(r).Ruc);
        Assert.Equal(Ruc10, e.Repo.Data[Ruc10].Ruc);
        Assert.Equal("local", Dto(await e.Consultar(Ruc10)).Fuente);
    }

    // Criterio 13 (tipo 06 y resultado de cada camino)
    [Fact]
    public async Task Cada_consulta_queda_en_ConsultaLog_con_tipo_06_y_hash()
    {
        var e = new Entorno(() => Resp(HttpStatusCode.OK, Json200));
        await e.Consultar(Ruc20);
        await e.Consultar(Ruc20);

        Assert.Equal(["externo", "local"], e.Log.Entries.Select(x => x.Resultado));
        Assert.Equal(["decolecta", null], e.Log.Entries.Select(x => x.Proveedor));
        Assert.All(e.Log.Entries, x =>
        {
            Assert.Equal("06", x.TipoDocumento);
            Assert.Equal(DocumentoHasher.Hash("06", Ruc20), x.DocumentoHash);
        });
    }

    // Resiliencia 4.3: sin token el cliente no sale a la red
    [Fact]
    public async Task Sin_token_no_llama_y_responde_desde_la_base_o_503()
    {
        var sinRegistro = new Entorno(() => throw new Exception("no debio llamarse"), token: "");
        Assert.Equal(503, Status(await sinRegistro.Consultar(Ruc20)));

        var conVencido = new Entorno(() => throw new Exception("no debio llamarse"), token: "");
        conVencido.Repo.Data[Ruc20] = Guardada(Ruc20, 60);
        Assert.True(Dto(await conVencido.Consultar(Ruc20)).Desactualizado);
        Assert.Equal(0, conVencido.Handler.Llamadas);
    }

    // Resiliencia 4.3: el HttpClient con nombre no registra la URI (lleva el RUC) y espera 4 s
    [Fact]
    public async Task El_HttpClient_de_Decolecta_no_registra_la_URI_y_espera_4_segundos()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MasterData"] = "Server=ficticio;Database=x",
            ["Security:ApiKeyPepper"] = "pepper-ficticio"
        }).Build();
        var proveedor = new ProveedorDeLogs();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(proveedor));
        services.AddInfrastructure(config);
        services.AddHttpClient(DecolectaRucClient.NombreCliente)
            .ConfigurePrimaryHttpMessageHandler(() => new FakeHandler(() => Resp(HttpStatusCode.NotFound)));
        await using var sp = services.BuildServiceProvider();

        var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient(DecolectaRucClient.NombreCliente);
        using var res = await http.GetAsync($"{DecolectaRucClient.Url}?numero={Ruc20}");

        Assert.Equal(TimeSpan.FromSeconds(4), http.Timeout);
        Assert.DoesNotContain(proveedor.Lineas, l => l.Contains(Ruc20));
        Assert.DoesNotContain(proveedor.Lineas, l => l.Contains("decolecta", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class ProveedorDeLogs : Microsoft.Extensions.Logging.ILoggerProvider
    {
        public readonly List<string> Lineas = new();
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoria) => new Capturador(categoria, Lineas);
        public void Dispose() { }

        private sealed class Capturador(string categoria, List<string> lineas) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel l) => true;
            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel l, Microsoft.Extensions.Logging.EventId id,
                TState state, Exception? ex, Func<TState, Exception?, string> f) => lineas.Add($"{categoria}: {f(state, ex)}");
        }
    }
}

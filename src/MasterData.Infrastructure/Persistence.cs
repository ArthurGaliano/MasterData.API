using Dapper;
using MasterData.Application;
using MasterData.Domain;
using Microsoft.Data.SqlClient;

namespace MasterData.Infrastructure;

public sealed class SqlConnectionFactory(string connectionString)
{
    // ponytail: retry integrado de SqlClient para faults transitorios de Azure SQL (throttling, cortes de conexion).
    // Cubre el open de conexion; no reintenta queries ya en vuelo con Dapper. Subir a Polly si eso hace falta.
    private static readonly SqlRetryLogicBaseProvider Retry =
        SqlConfigurableRetryFactory.CreateExponentialRetryProvider(new SqlRetryLogicOption
        {
            NumberOfTries = 5,
            DeltaTime = TimeSpan.FromSeconds(1),
            MaxTimeInterval = TimeSpan.FromSeconds(20)
        });

    public SqlConnection Create(bool retry = true) =>
        retry ? new(connectionString) { RetryLogicProvider = Retry } : new(connectionString);
}

public sealed class PersonaRepository(SqlConnectionFactory factory) : IPersonaRepository
{
    private const string Columnas =
        "TipoDocumento, NumeroDocumento, Nombres, ApellidoPaterno, ApellidoMaterno, " +
        "FechaNacimiento, Nacionalidad, Email, Fuente, FechaConsultaFuente, Verificado, FechaVerificacion";

    public async Task<Persona?> BuscarAsync(string tipoDocumento, string numeroDocumento, CancellationToken ct)
    {
        await using var cn = factory.Create();
        return await cn.QuerySingleOrDefaultAsync<Persona>(new CommandDefinition(
            $"SELECT {Columnas} FROM masterdata.Persona WHERE TipoDocumento=@tipoDocumento AND NumeroDocumento=@numeroDocumento",
            new { tipoDocumento, numeroDocumento }, cancellationToken: ct));
    }

    public async Task UpsertAsync(Persona p, CancellationToken ct)
    {
        await using var cn = factory.Create();
        await cn.ExecuteAsync(new CommandDefinition(
            """
            MERGE masterdata.Persona AS t
            USING (SELECT @TipoDocumento AS TipoDocumento, @NumeroDocumento AS NumeroDocumento) AS s
            ON t.TipoDocumento = s.TipoDocumento AND t.NumeroDocumento = s.NumeroDocumento
            WHEN MATCHED THEN UPDATE SET
                Nombres=@Nombres, ApellidoPaterno=@ApellidoPaterno, ApellidoMaterno=@ApellidoMaterno,
                FechaNacimiento=@FechaNacimiento, Nacionalidad=@Nacionalidad, Email=@Email,
                Fuente=@Fuente, FechaConsultaFuente=@FechaConsultaFuente, FechaActualizacion=SYSUTCDATETIME()
            WHEN NOT MATCHED THEN INSERT
                (TipoDocumento, NumeroDocumento, Nombres, ApellidoPaterno, ApellidoMaterno,
                 FechaNacimiento, Nacionalidad, Email, Fuente, FechaConsultaFuente)
                VALUES (@TipoDocumento, @NumeroDocumento, @Nombres, @ApellidoPaterno, @ApellidoMaterno,
                 @FechaNacimiento, @Nacionalidad, @Email, @Fuente, @FechaConsultaFuente);
            """,
            new
            {
                p.TipoDocumento, p.NumeroDocumento, p.Nombres, p.ApellidoPaterno, p.ApellidoMaterno,
                p.FechaNacimiento, p.Nacionalidad, p.Email, p.Fuente, p.FechaConsultaFuente
            }, cancellationToken: ct));
    }

    public async Task<bool> MarcarVerificadoAsync(string tipoDocumento, string numeroDocumento, int? apiKeyId, CancellationToken ct)
    {
        await using var cn = factory.Create();
        var filas = await cn.ExecuteAsync(new CommandDefinition(
            "UPDATE masterdata.Persona SET Verificado=1, FechaVerificacion=SYSUTCDATETIME(), " +
            "VerificadoPorApiKeyId=@apiKeyId, FechaActualizacion=SYSUTCDATETIME() " +
            "WHERE TipoDocumento=@tipoDocumento AND NumeroDocumento=@numeroDocumento",
            new { tipoDocumento, numeroDocumento, apiKeyId }, cancellationToken: ct));
        return filas > 0;
    }

    public async Task<bool> CorregirYVerificarAsync(Persona c, int? apiKeyId, CancellationToken ct)
    {
        await using var cn = factory.Create();
        var filas = await cn.ExecuteAsync(new CommandDefinition(
            "UPDATE masterdata.Persona SET " +
            "Nombres=@Nombres, ApellidoPaterno=@ApellidoPaterno, ApellidoMaterno=@ApellidoMaterno, " +
            "FechaNacimiento=@FechaNacimiento, Nacionalidad=@Nacionalidad, Email=@Email, " +
            "Fuente='correccion-consumidor', Verificado=1, FechaVerificacion=SYSUTCDATETIME(), " +
            "VerificadoPorApiKeyId=@apiKeyId, FechaActualizacion=SYSUTCDATETIME() " +
            "WHERE TipoDocumento=@TipoDocumento AND NumeroDocumento=@NumeroDocumento",
            new
            {
                c.TipoDocumento, c.NumeroDocumento, c.Nombres, c.ApellidoPaterno, c.ApellidoMaterno,
                c.FechaNacimiento, c.Nacionalidad, c.Email, apiKeyId
            }, cancellationToken: ct));
        return filas > 0;
    }
}

public sealed class EmpresaRepository(SqlConnectionFactory factory) : IEmpresaRepository
{
    public async Task<Empresa?> BuscarAsync(string ruc, CancellationToken ct)
    {
        await using var cn = factory.Create();
        return await cn.QuerySingleOrDefaultAsync<Empresa>(new CommandDefinition(
            "SELECT Ruc, RazonSocial, Estado, Condicion, Direccion, Fuente, FechaConsultaFuente " +
            "FROM masterdata.Empresa WHERE Ruc=@ruc",
            new { ruc }, cancellationToken: ct));
    }

    public async Task UpsertAsync(Empresa e, CancellationToken ct)
    {
        await using var cn = factory.Create();
        await cn.ExecuteAsync(new CommandDefinition(
            """
            MERGE masterdata.Empresa WITH (HOLDLOCK) AS t
            USING (SELECT @Ruc AS Ruc) AS s ON t.Ruc = s.Ruc
            WHEN MATCHED THEN UPDATE SET
                RazonSocial=@RazonSocial, Estado=@Estado, Condicion=@Condicion, Direccion=@Direccion,
                Fuente=@Fuente, FechaConsultaFuente=@FechaConsultaFuente, FechaActualizacion=SYSUTCDATETIME()
            WHEN NOT MATCHED THEN INSERT
                (Ruc, RazonSocial, Estado, Condicion, Direccion, Fuente, FechaConsultaFuente)
                VALUES (@Ruc, @RazonSocial, @Estado, @Condicion, @Direccion, @Fuente, @FechaConsultaFuente);
            """,
            new { e.Ruc, e.RazonSocial, e.Estado, e.Condicion, e.Direccion, e.Fuente, e.FechaConsultaFuente },
            cancellationToken: ct));
    }
}

public sealed class ConsultaLogRepository(SqlConnectionFactory factory) : IConsultaLogRepository
{
    public async Task RegistrarAsync(ConsultaLogEntry e, CancellationToken ct)
    {
        await using var cn = factory.Create();
        await cn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO masterdata.ConsultaLog (ApiKeyId, DocumentoHash, TipoDocumento, Resultado, Proveedor, LatenciaMs)
            VALUES (@ApiKeyId, @DocumentoHash, @TipoDocumento, @Resultado, @Proveedor, @LatenciaMs)
            """,
            new { e.ApiKeyId, e.DocumentoHash, e.TipoDocumento, e.Resultado, e.Proveedor, e.LatenciaMs },
            cancellationToken: ct));
    }

    public async Task<int> ContarPorProveedorAsync(string proveedor, DateTime desdeUtc, CancellationToken ct)
    {
        await using var cn = factory.Create();
        return await cn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM masterdata.ConsultaLog WHERE Proveedor=@proveedor AND Fecha >= @desdeUtc",
            new { proveedor, desdeUtc }, cancellationToken: ct));
    }
}

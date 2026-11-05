using Microsoft.Data.SqlClient;

// Carga inicial SPEC-002 (Fase 1): dbo.Cliente (DNI) -> masterdata.Persona.
// Idempotente (staging + MERGE) y con reconciliacion de conteos (criterio 7, 10).
// Cadenas de conexion por variables de entorno (R9): nunca en el repo.
//   MD_SOURCE_CONN  -> prdbdunvmasterdata
//   MD_DEST_CONN    -> sqlTorreCentral

var src = Environment.GetEnvironmentVariable("MD_SOURCE_CONN");
var dest = Environment.GetEnvironmentVariable("MD_DEST_CONN");
if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dest))
{
    Console.Error.WriteLine("Faltan MD_SOURCE_CONN y/o MD_DEST_CONN (variables de entorno).");
    return 1;
}

// Query de origen: por defecto dbo.Cliente (primera fuente). Se puede sobrescribir con
// MD_SOURCE_QUERY para cargar desde otra BD/tabla, siempre que devuelva las MISMAS columnas
// (TipoDocumento, NumeroDocumento, Nombres, ApellidoPaterno, ApellidoMaterno, FechaNacimiento,
//  Nacionalidad, Email, Fuente). Asi no hay que tocar codigo por cada fuente nueva.
// Solo DNI: codigo interno '1' en Cliente + 8 digitos numericos -> SUNAT '01'.
// Se recortan los textos al tamano de masterdata.Persona para evitar truncamientos en el bulk.
const string DefaultSelectSource = """
    SELECT
        '01' AS TipoDocumento,
        LTRIM(RTRIM(NumeroDocumento))              AS NumeroDocumento,
        LEFT(LTRIM(RTRIM(Nombres)), 150)           AS Nombres,
        LEFT(LTRIM(RTRIM(ApellidoPaterno)), 100)   AS ApellidoPaterno,
        LEFT(LTRIM(RTRIM(ApellidoMaterno)), 100)   AS ApellidoMaterno,
        TRY_CONVERT(date, FechaNacimiento)         AS FechaNacimiento,
        LEFT(LTRIM(RTRIM(Nacionalidad)), 10)       AS Nacionalidad,
        LEFT(LTRIM(RTRIM(Email)), 256)             AS Email,
        'carga-inicial'                            AS Fuente
    FROM dbo.Cliente
    WHERE TipoDocumento = '1'
      AND NumeroDocumento IS NOT NULL AND Nombres IS NOT NULL
      AND LEN(LTRIM(RTRIM(NumeroDocumento))) = 8
      AND LTRIM(RTRIM(NumeroDocumento)) NOT LIKE '%[^0-9]%'
    """;

var SelectSource = Environment.GetEnvironmentVariable("MD_SOURCE_QUERY") ?? DefaultSelectSource;

const string CreateStaging = """
    IF OBJECT_ID('masterdata.Persona_Staging') IS NULL
    CREATE TABLE masterdata.Persona_Staging (
        TipoDocumento CHAR(2) NOT NULL, NumeroDocumento VARCHAR(20) NOT NULL,
        Nombres NVARCHAR(150) NOT NULL, ApellidoPaterno NVARCHAR(100) NULL, ApellidoMaterno NVARCHAR(100) NULL,
        FechaNacimiento DATE NULL, Nacionalidad VARCHAR(10) NULL, Email NVARCHAR(256) NULL, Fuente VARCHAR(40) NOT NULL);
    TRUNCATE TABLE masterdata.Persona_Staging;
    """;

// Dedup defensivo por si el filtro expusiera duplicados (el MERGE exige clave unica en el origen).
const string MergeSql = """
    ;WITH dedup AS (
        SELECT *, ROW_NUMBER() OVER (PARTITION BY TipoDocumento, NumeroDocumento ORDER BY (SELECT 1)) rn
        FROM masterdata.Persona_Staging)
    MERGE masterdata.Persona AS t
    USING (SELECT * FROM dedup WHERE rn = 1) AS s
    ON t.TipoDocumento = s.TipoDocumento AND t.NumeroDocumento = s.NumeroDocumento
    WHEN MATCHED THEN UPDATE SET
        Nombres=s.Nombres, ApellidoPaterno=s.ApellidoPaterno, ApellidoMaterno=s.ApellidoMaterno,
        FechaNacimiento=s.FechaNacimiento, Nacionalidad=s.Nacionalidad, Email=s.Email,
        Fuente=s.Fuente, FechaActualizacion=SYSUTCDATETIME()
    WHEN NOT MATCHED THEN INSERT
        (TipoDocumento, NumeroDocumento, Nombres, ApellidoPaterno, ApellidoMaterno, FechaNacimiento, Nacionalidad, Email, Fuente)
        VALUES (s.TipoDocumento, s.NumeroDocumento, s.Nombres, s.ApellidoPaterno, s.ApellidoMaterno, s.FechaNacimiento, s.Nacionalidad, s.Email, s.Fuente);
    """;

try
{
    await using var destCn = new SqlConnection(dest);
    await destCn.OpenAsync();

    Console.WriteLine("1/4 Preparando staging...");
    await Exec(destCn, CreateStaging);

    Console.WriteLine("2/4 Copiando dbo.Cliente (DNI) -> staging...");
    await using (var srcCn = new SqlConnection(src))
    {
        await srcCn.OpenAsync();
        await using var cmd = new SqlCommand(SelectSource, srcCn) { CommandTimeout = 0 };
        await using var reader = await cmd.ExecuteReaderAsync();
        using var bulk = new SqlBulkCopy(dest) { DestinationTableName = "masterdata.Persona_Staging", BulkCopyTimeout = 0, BatchSize = 10000 };
        foreach (var c in new[] { "TipoDocumento","NumeroDocumento","Nombres","ApellidoPaterno","ApellidoMaterno","FechaNacimiento","Nacionalidad","Email","Fuente" })
            bulk.ColumnMappings.Add(c, c);
        await bulk.WriteToServerAsync(reader);
    }

    var staged = await Scalar(destCn, "SELECT COUNT(*) FROM masterdata.Persona_Staging");
    Console.WriteLine($"   staging: {staged:N0} filas");

    Console.WriteLine("3/4 MERGE staging -> masterdata.Persona...");
    await Exec(destCn, MergeSql);

    Console.WriteLine("4/4 Reconciliacion:");
    var persona = await Scalar(destCn, "SELECT COUNT(*) FROM masterdata.Persona");
    Console.WriteLine($"   masterdata.Persona total: {persona:N0}");
    Console.WriteLine(staged == persona
        ? "   OK: staging == Persona (sin perdidas en esta carga)."
        : $"   Nota: Persona ({persona:N0}) != staging ({staged:N0}) — normal si ya habia datos previos o reejecuciones.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 1;
}

static async Task Exec(SqlConnection cn, string sql)
{
    await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 0 };
    await cmd.ExecuteNonQueryAsync();
}
static async Task<long> Scalar(SqlConnection cn, string sql)
{
    await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 0 };
    return Convert.ToInt64(await cmd.ExecuteScalarAsync());
}

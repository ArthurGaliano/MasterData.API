using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;

namespace MasterData.Infrastructure;

public sealed class SecurityOptions
{
    public const string Section = "Security";
    /// <summary>Pepper para el HMAC de las API keys. Vive en Key Vault / User Secrets (R9).</summary>
    public string ApiKeyPepper { get; set; } = "";
    /// <summary>Token que protege los endpoints de administracion.</summary>
    public string AdminToken { get; set; } = "";
}

public sealed record ApiKeyInfo(int Id, string ClienteNombre, string Plan, int LimiteDiario);

/// <summary>Hash determinista (sin secreto) del documento, para el ConsultaLog.
/// No se guarda el documento en claro (hallazgo seguridad M-3).</summary>
public static class DocumentoHasher
{
    public static string Hash(string tipoDocumento, string numeroDocumento)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{tipoDocumento}-{numeroDocumento}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}

public sealed class ApiKeyService(SqlConnectionFactory factory, SecurityOptions options)
{
    private const int PrefixLen = 12;

    /// <summary>Crea una API key: devuelve el valor en claro UNA sola vez; se guarda hasheada.</summary>
    public async Task<string> GenerarAsync(string clienteNombre, string plan, int limiteDiario, CancellationToken ct)
    {
        var secreto = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var key = "md_" + secreto;                 // la key completa que ve el cliente
        var prefix = key[..PrefixLen];             // prefijo publico para el lookup
        var hash = Hmac(key);

        await using var cn = factory.Create();
        await cn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO masterdata.ApiKey (ClienteNombre, KeyPrefix, HashApiKey, [Plan], LimiteDiario) " +
            "VALUES (@clienteNombre, @prefix, @hash, @plan, @limiteDiario)",
            new { clienteNombre, prefix, hash, plan, limiteDiario }, cancellationToken: ct));
        return key;
    }

    /// <summary>Valida la key presentada; null si no existe, esta inactiva o el hash no coincide.</summary>
    public async Task<ApiKeyInfo?> ValidarAsync(string? presentedKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(presentedKey) || presentedKey.Length < PrefixLen) return null;
        var prefix = presentedKey[..PrefixLen];

        await using var cn = factory.Create();
        var row = await cn.QuerySingleOrDefaultAsync<(int Id, string ClienteNombre, string HashApiKey, string Plan, int LimiteDiario, bool Activo)?>(
            new CommandDefinition(
                "SELECT Id, ClienteNombre, HashApiKey, [Plan], LimiteDiario, Activo " +
                "FROM masterdata.ApiKey WHERE KeyPrefix=@prefix",
                new { prefix }, cancellationToken: ct));

        if (row is null || !row.Value.Activo) return null;

        var expected = Encoding.UTF8.GetBytes(row.Value.HashApiKey);
        var actual = Encoding.UTF8.GetBytes(Hmac(presentedKey));
        if (!CryptographicOperations.FixedTimeEquals(expected, actual)) return null;

        return new ApiKeyInfo(row.Value.Id, row.Value.ClienteNombre, row.Value.Plan, row.Value.LimiteDiario);
    }

    private string Hmac(string key)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(options.ApiKeyPepper));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(key)));
    }
}

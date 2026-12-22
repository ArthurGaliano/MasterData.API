namespace MasterData.Domain;

/// <summary>Codigos SUNAT de tipo de documento y validaciones de formato.</summary>
public static class Documento
{
    public const string Dni = "01";
    public const string Ruc = "06";
    public const string CarnetExtranjeria = "04";
    public const string Pasaporte = "07";

    /// <summary>DNI peruano: exactamente 8 digitos numericos.</summary>
    public static bool EsDniValido(string? numero) =>
        !string.IsNullOrEmpty(numero) && numero.Length == 8 && numero.All(char.IsDigit);

    private static readonly int[] FactoresRuc = [5, 4, 3, 2, 7, 6, 5, 4, 3, 2];

    /// <summary>RUC peruano: 11 digitos numericos con digito verificador correcto (modulo 11).</summary>
    public static bool EsRucValido(string? numero)
    {
        if (string.IsNullOrEmpty(numero) || numero.Length != 11 || !numero.All(char.IsAsciiDigit))
            return false;
        var suma = 0;
        for (var i = 0; i < FactoresRuc.Length; i++)
            suma += (numero[i] - '0') * FactoresRuc[i];
        return (11 - suma % 11) % 10 == numero[10] - '0';
    }

    /// <summary>Etiqueta legible para la respuesta de la API.</summary>
    public static string Etiqueta(string codigo) => codigo switch
    {
        Dni => "DNI",
        Ruc => "RUC",
        CarnetExtranjeria => "CARNET EXTRANJERIA",
        Pasaporte => "PASAPORTE",
        _ => codigo
    };
}

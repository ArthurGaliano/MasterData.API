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

    /// <summary>RUC peruano: 11 digitos numericos (validacion de formato, no de digito verificador).</summary>
    public static bool EsRucValido(string? numero) =>
        !string.IsNullOrEmpty(numero) && numero.Length == 11 && numero.All(char.IsDigit);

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

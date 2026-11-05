using MasterData.Domain;
using Xunit;

namespace MasterData.Tests;

public class PersonaTests
{
    [Theory]
    // limpio: nombre + apellidos separados -> se concatenan
    [InlineData("Ana", "Peralta", "Anticona", "Ana Peralta Anticona")]
    // sucio: Nombres ya trae los apellidos -> no se duplican
    [InlineData("Ana Peralta Anticona", "Peralta Anticona", null, "Ana Peralta Anticona")]
    // sucio parcial: solo paterno ya incluido
    [InlineData("Juan Perez", "Perez", "Gomez", "Juan Perez Gomez")]
    // sin apellidos
    [InlineData("Maria", null, null, "Maria")]
    public void NombreCompleto_no_duplica(string nombres, string? ap, string? am, string esperado)
    {
        var p = new Persona
        {
            TipoDocumento = Documento.Dni, NumeroDocumento = "00000001",
            Nombres = nombres, ApellidoPaterno = ap, ApellidoMaterno = am
        };
        Assert.Equal(esperado, p.NombreCompleto);
    }
}

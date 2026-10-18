using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// A recepção digita o celular como fala: (22) 99942-2253. Sem o 55 o provedor de SMS lê "22"
// como o DDI de outro país e a mensagem não chega a ninguém.
public sealed class TelefoneBrasileiroTests
{
    [Theory]
    [InlineData("(22) 99942-2253", "5522999422253")]
    [InlineData("22999422253", "5522999422253")]
    [InlineData("2233334444", "552233334444")]
    [InlineData("5522999422253", "5522999422253")]
    [InlineData("+55 22 99942-2253", "5522999422253")]
    [InlineData("441234567890", "441234567890")]
    public void Ddd_e_numero_ganham_o_55(string digitado, string esperado) =>
        Assert.Equal(esperado, Store.BrazilianPhone(digitado));
}

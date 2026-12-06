using AnalisisOpiniones.Infrastructure.Hechos;
using Xunit;

namespace AnalisisOpiniones.Tests;

public sealed class OpinionParaCargaTests
{
    [Fact]
    public void Normaliza_claves_y_conserva_clasificacion_y_puntaje_validos()
    {
        var opinion = OpinionParaCarga.Transformar(42, " w001 ", " 2024-02-29 ",
            " c001 ", " 001 ", " Positiva ", " 4.25 ");

        Assert.Equal(new OpinionParaCarga(42, "W001", new DateOnly(2024, 2, 29), "C001", "001",
            "Positiva", 4.25m) { ClasificacionEsOriginal = true }, opinion);
    }

    [Fact]
    public void Conserva_las_referencias_y_el_puntaje_ausentes_como_nulos()
    {
        var opinion = OpinionParaCarga.Transformar(42, "C001", "2024-02-29", " ", null, " ", null);

        Assert.Equal(new OpinionParaCarga(42, "C001", new DateOnly(2024, 2, 29), null, null, null, null), opinion);
    }

    [Theory]
    [InlineData(" ", "2024-02-29", "4")]
    [InlineData("12", "2023-02-29", "4")]
    [InlineData("12", "29/02/2024", "4")]
    [InlineData("12", "2024-02-29", "5.01")]
    [InlineData("12", "2024-02-29", "0")]
    [InlineData("12", "2024-02-29", "4.125")]
    [InlineData("12", "2024-02-29", "4,25")]
    public void Rechaza_identificadores_fechas_y_puntajes_invalidos(string id, string fecha, string puntaje)
    {
        Assert.Null(OpinionParaCarga.Transformar(42, id, fecha, null, null, null, puntaje));
    }
}

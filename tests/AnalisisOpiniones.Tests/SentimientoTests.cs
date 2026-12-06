using AnalisisOpiniones.Domain;
using AnalisisOpiniones.Infrastructure.Hechos;
using Xunit;

namespace AnalisisOpiniones.Tests;

public sealed class SentimientoTests
{
    [Theory]
    [InlineData("Gran relación calidad-precio", "Positiva")]
    [InlineData("No solo es excelente, también funciona", "Positiva")]
    [InlineData("No es excelente", "Negativa")]
    [InlineData("No me gustó", "Negativa")]
    [InlineData("El producto funciona mal", "Negativa")]
    [InlineData("No volvería a comprar", "Negativa")]
    [InlineData("La pésima calidad me decepcionó", "Negativa")]
    [InlineData("Es lo que esperaba, nada excepcional", "Neutra")]
    [InlineData("Entrega correcta, sin comentarios adicionales", "Neutra")]
    [InlineData("Excelente atención, pero el producto llegó dañado", null)]
    [InlineData("No es malo", null)]
    [InlineData("Recibí el paquete el martes", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Clasifica_solo_si_hay_evidencia(string? comentario, string? esperado) =>
        Assert.Equal(esperado, ClasificadorSentimiento.Clasificar(comentario));

    [Theory]
    [InlineData(" negativa ", "excelente", "Negativa", true)]
    [InlineData("desconocida", "excelente", "Positiva", false)]
    [InlineData(null, "excelente", "Positiva", false)]
    [InlineData(null, "llegó el martes", null, false)]
    public void Conserva_la_clasificacion_original_valida(
        string? original, string comentario, string? esperado, bool esOriginal)
    {
        var opinion = OpinionParaCarga.Transformar(1, "1", "2025-01-01", null, null, original, "1", comentario);
        Assert.NotNull(opinion);
        Assert.Equal(esperado, opinion.Clasificacion);
        Assert.Equal(esOriginal, opinion.ClasificacionEsOriginal);
        Assert.True(opinion.TieneComentario);
    }
}

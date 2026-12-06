using System.Globalization;
using AnalisisOpiniones.Domain;

namespace AnalisisOpiniones.Infrastructure.Hechos;

internal sealed record OpinionParaCarga(
    long RegistroId, string OpinionId, DateOnly Fecha, string? ClienteId, string? ProductoId,
    string? Clasificacion, decimal? Puntaje)
{
    public bool ClasificacionEsOriginal { get; init; }
    public bool TieneComentario { get; init; }

    internal static OpinionParaCarga? Transformar(
        long registroId, string? opinionOriginal, string? fechaOriginal, string? clienteOriginal,
        string? productoOriginal, string? clasificacionOriginal, string? puntajeOriginal, string? comentario = null)
    {
        var opinionId = ValoresOpinion.NormalizarId(opinionOriginal);
        var clienteId = ValoresOpinion.NormalizarId(clienteOriginal);
        var productoId = ValoresOpinion.NormalizarId(productoOriginal);
        var clasificacion = ClasificadorSentimiento.ReconocerOriginal(clasificacionOriginal);
        if (opinionId is null || !ValoresOpinion.IntentarFecha(fechaOriginal, out var fecha) ||
            (clienteId is null && !string.IsNullOrWhiteSpace(clienteOriginal)) ||
            (productoId is null && !string.IsNullOrWhiteSpace(productoOriginal)))
        {
            return null;
        }

        decimal? puntaje = null;
        if (!string.IsNullOrWhiteSpace(puntajeOriginal))
        {
            if (!decimal.TryParse(puntajeOriginal.Trim(), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var valor) ||
                valor is < 1 or > 5 || decimal.Round(valor, 2) != valor)
            {
                return null;
            }

            puntaje = valor;
        }

        return new OpinionParaCarga(registroId, opinionId, fecha, clienteId, productoId,
            clasificacion ?? ClasificadorSentimiento.Clasificar(comentario), puntaje)
        {
            ClasificacionEsOriginal = clasificacion is not null,
            TieneComentario = !string.IsNullOrWhiteSpace(comentario)
        };
    }
}

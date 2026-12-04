using System.Globalization;
using AnalisisOpiniones.Domain;

namespace AnalisisOpiniones.Infrastructure.Hechos;

internal sealed record OpinionParaCarga(
    long RegistroId, string OpinionId, DateOnly Fecha, string? ClienteId, string? ProductoId,
    string? Clasificacion, decimal? Puntaje)
{
    internal static OpinionParaCarga? Transformar(
        long registroId, string? opinionOriginal, string? fechaOriginal, string? clienteOriginal,
        string? productoOriginal, string? clasificacionOriginal, string? puntajeOriginal)
    {
        var opinionId = ValoresOpinion.NormalizarId(opinionOriginal);
        var clienteId = ValoresOpinion.NormalizarId(clienteOriginal);
        var productoId = ValoresOpinion.NormalizarId(productoOriginal);
        var clasificacion = string.IsNullOrWhiteSpace(clasificacionOriginal) ? null : clasificacionOriginal.Trim();
        if (opinionId is null || !ValoresOpinion.IntentarFecha(fechaOriginal, out var fecha) ||
            (clienteId is null && !string.IsNullOrWhiteSpace(clienteOriginal)) ||
            (productoId is null && !string.IsNullOrWhiteSpace(productoOriginal)) || clasificacion?.Length > 30)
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

        return new OpinionParaCarga(registroId, opinionId, fecha, clienteId, productoId, clasificacion, puntaje);
    }
}

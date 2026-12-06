using Microsoft.Extensions.Logging;

namespace AnalisisOpiniones.Application.Hechos;

public interface IAlmacenHechos
{
    Task<IReadOnlyList<ResultadoFuenteHechos>> CargarAsync(CancellationToken cancellationToken);
}

public sealed record ResultadoFuenteHechos(
    string Fuente, long Leidas, long Insertadas, long ClasificacionesCompletadas, long Omitidas, long Invalidas);

public sealed class CargarHechos(IAlmacenHechos almacen, ILogger<CargarHechos> logger)
{
    public async Task EjecutarAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Iniciando carga de dw.FactOpinion desde staging.");
        var resultados = await almacen.CargarAsync(cancellationToken);
        foreach (var resultado in resultados)
        {
            logger.LogInformation(
                "{Fuente}: {Leidas} leidas, {Insertadas} insertadas, {Completadas} clasificaciones completadas, " +
                "{Omitidas} omitidas por duplicadas o existentes, {Invalidas} invalidas.",
                resultado.Fuente, resultado.Leidas, resultado.Insertadas, resultado.ClasificacionesCompletadas,
                resultado.Omitidas, resultado.Invalidas);
        }

        logger.LogInformation("Carga de hechos completada: {Insertadas} insertadas, {Completadas} clasificaciones completadas, {Leidas} leidas.",
            resultados.Sum(f => f.Insertadas), resultados.Sum(f => f.ClasificacionesCompletadas),
            resultados.Sum(f => f.Leidas));
    }
}

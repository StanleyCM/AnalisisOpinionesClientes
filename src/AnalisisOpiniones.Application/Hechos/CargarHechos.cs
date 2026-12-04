using Microsoft.Extensions.Logging;

namespace AnalisisOpiniones.Application.Hechos;

public interface IAlmacenHechos
{
    Task<IReadOnlyList<ResultadoFuenteHechos>> CargarAsync(CancellationToken cancellationToken);
}

public sealed record ResultadoFuenteHechos(string Fuente, long Leidas, long Insertadas, long Omitidas, long Invalidas);

public sealed class CargarHechos(IAlmacenHechos almacen, ILogger<CargarHechos> logger)
{
    public async Task EjecutarAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Iniciando carga de dw.FactOpinion desde staging.");
        var resultados = await almacen.CargarAsync(cancellationToken);
        foreach (var resultado in resultados)
        {
            logger.LogInformation(
                "{Fuente}: {Leidas} leidas, {Insertadas} insertadas, {Omitidas} duplicadas o existentes, {Invalidas} invalidas.",
                resultado.Fuente, resultado.Leidas, resultado.Insertadas, resultado.Omitidas, resultado.Invalidas);
        }

        logger.LogInformation("Carga de hechos completada: {Insertadas} insertadas de {Leidas} leidas.",
            resultados.Sum(f => f.Insertadas), resultados.Sum(f => f.Leidas));
    }
}

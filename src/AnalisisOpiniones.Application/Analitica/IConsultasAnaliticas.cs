namespace AnalisisOpiniones.Application.Analitica;

public interface IConsultasAnaliticas
{
    Task<ResumenAnalitico> ResumenAsync(FiltroAnalitico filtro, CancellationToken cancellationToken);
    Task<DistribucionSentimientos> SentimientosAsync(FiltroAnalitico filtro, CancellationToken cancellationToken);
    Task<IReadOnlyList<IndicadoresFuente>> FuentesAsync(FiltroAnalitico filtro, CancellationToken cancellationToken);
    Task<IReadOnlyList<IndicadoresMes>> TendenciasAsync(FiltroAnalitico filtro, CancellationToken cancellationToken);
    Task<PaginaAnalitica<IndicadoresProducto>> ProductosAsync(FiltroAnalitico filtro, PaginacionAnalitica pagina,
        OrdenProducto orden, bool descendente, CancellationToken cancellationToken);
    Task<PaginaAnalitica<OpinionAnalitica>> OpinionesAsync(FiltroAnalitico filtro, PaginacionAnalitica pagina,
        CancellationToken cancellationToken);
    Task<OpcionesFiltro> FiltrosAsync(FiltroAnalitico filtro, CancellationToken cancellationToken);
}

public sealed record FiltroAnalitico(
    DateOnly? FechaInicial, DateOnly? FechaFinal, int? FuenteKey, int? ProductoKey,
    int? ClasificacionKey, bool? SinClasificar);

public enum OrdenProducto { Opiniones, Puntuacion, Satisfaccion, Positividad, Producto }

public sealed record PaginacionAnalitica(int Pagina, int TamanoPagina)
{
    public long Desplazamiento => ((long)Pagina - 1) * TamanoPagina;
}

public sealed record PaginaAnalitica<T>(int Pagina, int TamanoPagina, long Total, IReadOnlyList<T> Elementos);

public sealed record DistribucionSentimientos(long Positivas, long Negativas, long Neutras, long SinClasificar);

public sealed record IndicadoresOpiniones(
    long TotalOpiniones, DistribucionSentimientos Sentimientos, long ConPuntuacion, long SinPuntuacion,
    decimal? PuntuacionPromedio, decimal? SatisfaccionPorPuntuacion, decimal? PositividadPorSentimiento);

public sealed record ResumenAnalitico(IndicadoresOpiniones Indicadores, long ClientesIdentificados, long ProductosConOpiniones);

public sealed record FuenteAnalitica(int FuenteKey, string Codigo, string Nombre);
public sealed record ProductoAnalitico(int ProductoKey, string ProductoIdOriginal, string SistemaOrigen, string Etiqueta, string? Categoria);
public sealed record ClasificacionAnalitica(int ClasificacionKey, string Nombre);

public sealed record IndicadoresFuente(FuenteAnalitica Fuente, IndicadoresOpiniones Indicadores);
public sealed record IndicadoresProducto(ProductoAnalitico Producto, IndicadoresOpiniones Indicadores);
public sealed record IndicadoresMes(DateOnly Mes, IndicadoresOpiniones Indicadores);

public sealed record OpinionAnalitica(
    long OpinionKey, string OpinionIdOriginal, DateOnly? Fecha, FuenteAnalitica Fuente,
    ProductoAnalitico? Producto, ClasificacionAnalitica? Clasificacion, decimal? Puntaje, string? Comentario);

public sealed record OpcionesFiltro(
    DateOnly? FechaInicial, DateOnly? FechaFinal, IReadOnlyList<FuenteAnalitica> Fuentes,
    IReadOnlyList<ProductoAnalitico> Productos, IReadOnlyList<ClasificacionAnalitica> Clasificaciones, bool IncluyeSinClasificar);

using System.Data;
using AnalisisOpiniones.Application.Analitica;
using Microsoft.Data.SqlClient;

namespace AnalisisOpiniones.Infrastructure.Analitica;

internal sealed class ConsultasAnaliticasSql(string cadenaConexion) : IConsultasAnaliticas
{
    private const string Filtradas = """
        WITH Filtradas AS (
            SELECT o.OpinionKey, o.OpinionIdOriginal, o.ClienteKey, o.ProductoKey, o.FuenteKey,
                   o.ClasificacionKey, k.Nombre AS Clasificacion, o.PuntajeSatisfaccion, o.Comentario, d.Fecha
            FROM dw.FactOpinion AS o
            LEFT JOIN dw.DimFecha AS d ON d.FechaKey = o.FechaKey
            LEFT JOIN dw.DimClasificacion AS k ON k.ClasificacionKey = o.ClasificacionKey
            WHERE (@fechaInicial IS NULL OR d.Fecha >= @fechaInicial)
              AND (@fechaFinal IS NULL OR d.Fecha <= @fechaFinal)
              AND (@fuenteKey IS NULL OR o.FuenteKey = @fuenteKey)
              AND (@productoKey IS NULL OR o.ProductoKey = @productoKey)
              AND (@clasificacionKey IS NULL OR o.ClasificacionKey = @clasificacionKey)
              AND (@sinClasificar IS NULL OR @sinClasificar = CASE WHEN o.ClasificacionKey IS NULL THEN 1 ELSE 0 END)
        )
        """;

    private const string SentimientosSql = """
        COUNT_BIG(CASE WHEN Clasificacion = N'Positiva' THEN 1 END) AS Positivas,
        COUNT_BIG(CASE WHEN Clasificacion = N'Negativa' THEN 1 END) AS Negativas,
        COUNT_BIG(CASE WHEN Clasificacion = N'Neutra' THEN 1 END) AS Neutras,
        COUNT_BIG(CASE WHEN ClasificacionKey IS NULL THEN 1 END) AS SinClasificar
        """;

    private const string IndicadoresSql = $"""
        COUNT_BIG(*) AS TotalOpiniones,
        {SentimientosSql},
        COUNT_BIG(PuntajeSatisfaccion) AS ConPuntuacion,
        COUNT_BIG(*) - COUNT_BIG(PuntajeSatisfaccion) AS SinPuntuacion,
        CAST(AVG(PuntajeSatisfaccion) AS decimal(6,3)) AS PuntuacionPromedio,
        CAST(100.0 * COUNT_BIG(CASE WHEN PuntajeSatisfaccion >= 4 THEN 1 END)
             / NULLIF(COUNT_BIG(PuntajeSatisfaccion), 0) AS decimal(5,2)) AS SatisfaccionPorPuntuacion,
        CAST(100.0 * COUNT_BIG(CASE WHEN Clasificacion = N'Positiva' THEN 1 END)
             / NULLIF(COUNT_BIG(ClasificacionKey), 0) AS decimal(5,2)) AS PositividadPorSentimiento
        """;

    private const string EtiquetaProducto = """
        COALESCE(NULLIF(TRIM(p.Nombre), N''), CONCAT(p.ProductoIdOriginal, N' (', p.SistemaOrigen, N')'))
        """;

    public Task<ResumenAnalitico> ResumenAsync(FiltroAnalitico filtro, CancellationToken cancellationToken) =>
        LeerAsync($"""
            {Filtradas}
            SELECT {IndicadoresSql}, COUNT_BIG(DISTINCT cliente.ClienteKey) AS ClientesIdentificados,
                   COUNT_BIG(DISTINCT o.ProductoKey) AS ProductosConOpiniones
            FROM Filtradas AS o LEFT JOIN dw.DimCliente AS cliente ON cliente.ClienteKey = o.ClienteKey;
            """, filtro, async (lector, ct) =>
            {
                await lector.ReadAsync(ct);
                return new ResumenAnalitico(Indicadores(lector, 0), lector.GetInt64(10), lector.GetInt64(11));
            }, cancellationToken);

    public Task<DistribucionSentimientos> SentimientosAsync(FiltroAnalitico filtro, CancellationToken cancellationToken) =>
        LeerAsync($"{Filtradas} SELECT {SentimientosSql} FROM Filtradas;", filtro, async (lector, ct) =>
        {
            await lector.ReadAsync(ct);
            return Sentimientos(lector, 0);
        }, cancellationToken);

    public Task<IReadOnlyList<IndicadoresFuente>> FuentesAsync(FiltroAnalitico filtro, CancellationToken cancellationToken) =>
        LeerAsync($"""
            {Filtradas}
            SELECT f.FuenteKey, f.CodigoFuente, f.NombreFuente, {IndicadoresSql}
            FROM Filtradas AS o JOIN dw.DimFuente AS f ON f.FuenteKey = o.FuenteKey
            GROUP BY f.FuenteKey, f.CodigoFuente, f.NombreFuente
            ORDER BY f.CodigoFuente;
            """, filtro, (lector, ct) => FilasAsync(lector,
                r => new IndicadoresFuente(Fuente(r, 0), Indicadores(r, 3)), ct), cancellationToken);

    public Task<IReadOnlyList<IndicadoresMes>> TendenciasAsync(FiltroAnalitico filtro, CancellationToken cancellationToken) =>
        LeerAsync($"""
            {Filtradas}
            SELECT DATEFROMPARTS(YEAR(Fecha), MONTH(Fecha), 1) AS Mes, {IndicadoresSql}
            FROM Filtradas WHERE Fecha IS NOT NULL
            GROUP BY DATEFROMPARTS(YEAR(Fecha), MONTH(Fecha), 1)
            ORDER BY Mes;
            """, filtro, (lector, ct) => FilasAsync(lector,
                r => new IndicadoresMes(DateOnly.FromDateTime(r.GetDateTime(0)), Indicadores(r, 1)), ct), cancellationToken);

    public Task<PaginaAnalitica<IndicadoresProducto>> ProductosAsync(FiltroAnalitico filtro, PaginacionAnalitica pagina,
        OrdenProducto orden, bool descendente, CancellationToken cancellationToken)
    {
        var columna = orden switch
        {
            OrdenProducto.Opiniones => "TotalOpiniones",
            OrdenProducto.Puntuacion => "PuntuacionPromedio",
            OrdenProducto.Satisfaccion => "SatisfaccionPorPuntuacion",
            OrdenProducto.Positividad => "PositividadPorSentimiento",
            OrdenProducto.Producto => "Etiqueta",
            _ => throw new ArgumentOutOfRangeException(nameof(orden))
        };
        var ordenar = $"CASE WHEN {columna} IS NULL THEN 1 ELSE 0 END, {columna} {(descendente ? "DESC" : "ASC")}, ProductoKey";
        return LeerPaginaAsync($"""
            {Filtradas}, Agrupadas AS (
                SELECT p.ProductoKey, p.ProductoIdOriginal, p.SistemaOrigen, {EtiquetaProducto} AS Etiqueta,
                       p.Categoria, {IndicadoresSql}
                FROM Filtradas AS o JOIN dw.DimProducto AS p ON p.ProductoKey = o.ProductoKey
                GROUP BY p.ProductoKey, p.ProductoIdOriginal, p.SistemaOrigen, p.Nombre, p.Categoria
            )
            SELECT conteo.TotalFilas, pagina.*
            FROM (SELECT COUNT_BIG(*) AS TotalFilas FROM Agrupadas) AS conteo
            OUTER APPLY (
                SELECT * FROM Agrupadas ORDER BY {ordenar}
                OFFSET @desplazamiento ROWS FETCH NEXT @tamano ROWS ONLY
            ) AS pagina
            ORDER BY {ordenar};
            """, filtro, pagina, r => new IndicadoresProducto(Producto(r, 1), Indicadores(r, 6)), cancellationToken);
    }

    public Task<PaginaAnalitica<OpinionAnalitica>> OpinionesAsync(FiltroAnalitico filtro, PaginacionAnalitica pagina,
        CancellationToken cancellationToken) =>
        LeerPaginaAsync($"""
            {Filtradas}
            SELECT conteo.TotalFilas, pagina.*
            FROM (SELECT COUNT_BIG(*) AS TotalFilas FROM Filtradas) AS conteo
            OUTER APPLY (
                SELECT o.OpinionKey, o.OpinionIdOriginal, o.Fecha, f.FuenteKey, f.CodigoFuente, f.NombreFuente,
                       p.ProductoKey, p.ProductoIdOriginal, p.SistemaOrigen, {EtiquetaProducto} AS Etiqueta,
                       p.Categoria, o.ClasificacionKey, o.Clasificacion, o.PuntajeSatisfaccion, o.Comentario
                FROM Filtradas AS o JOIN dw.DimFuente AS f ON f.FuenteKey = o.FuenteKey
                LEFT JOIN dw.DimProducto AS p ON p.ProductoKey = o.ProductoKey
                ORDER BY o.Fecha DESC, o.OpinionKey DESC
                OFFSET @desplazamiento ROWS FETCH NEXT @tamano ROWS ONLY
            ) AS pagina
            ORDER BY pagina.Fecha DESC, pagina.OpinionKey DESC;
            """, filtro, pagina, r => new OpinionAnalitica(
                r.GetInt64(1), r.GetString(2), Fecha(r, 3), Fuente(r, 4), r.IsDBNull(7) ? null : Producto(r, 7),
                r.IsDBNull(12) ? null : Clasificacion(r, 12), Decimal(r, 14), Texto(r, 15)), cancellationToken);

    public Task<OpcionesFiltro> FiltrosAsync(FiltroAnalitico filtro, CancellationToken cancellationToken) =>
        LeerAsync($"""
            {Filtradas}
            SELECT MIN(Fecha), MAX(Fecha), COUNT_BIG(CASE WHEN ClasificacionKey IS NULL THEN 1 END) FROM Filtradas;
            {Filtradas}
            SELECT f.FuenteKey, f.CodigoFuente, f.NombreFuente
            FROM dw.DimFuente AS f WHERE EXISTS (SELECT 1 FROM Filtradas AS o WHERE o.FuenteKey = f.FuenteKey)
            ORDER BY f.CodigoFuente;
            {Filtradas}
            SELECT p.ProductoKey, p.ProductoIdOriginal, p.SistemaOrigen, {EtiquetaProducto} AS Etiqueta, p.Categoria
            FROM dw.DimProducto AS p WHERE EXISTS (SELECT 1 FROM Filtradas AS o WHERE o.ProductoKey = p.ProductoKey)
            ORDER BY Etiqueta, p.ProductoKey;
            {Filtradas}
            SELECT k.ClasificacionKey, k.Nombre FROM dw.DimClasificacion AS k
            WHERE EXISTS (SELECT 1 FROM Filtradas AS o WHERE o.ClasificacionKey = k.ClasificacionKey)
            ORDER BY k.Nombre;
            """, filtro, async (lector, ct) =>
            {
                await lector.ReadAsync(ct);
                var inicial = Fecha(lector, 0);
                var final = Fecha(lector, 1);
                var incluyeSinClasificar = lector.GetInt64(2) > 0;
                await lector.NextResultAsync(ct);
                var fuentes = await FilasAsync(lector, r => Fuente(r, 0), ct);
                await lector.NextResultAsync(ct);
                var productos = await FilasAsync(lector, r => Producto(r, 0), ct);
                await lector.NextResultAsync(ct);
                var clasificaciones = await FilasAsync(lector, r => Clasificacion(r, 0), ct);
                return new OpcionesFiltro(inicial, final, fuentes, productos, clasificaciones, incluyeSinClasificar);
            }, cancellationToken);

    private Task<PaginaAnalitica<T>> LeerPaginaAsync<T>(string sql, FiltroAnalitico filtro, PaginacionAnalitica pagina,
        Func<SqlDataReader, T> mapear, CancellationToken cancellationToken) =>
        LeerAsync(sql, filtro, async (lector, ct) =>
        {
            var total = 0L;
            var filas = new List<T>();
            while (await lector.ReadAsync(ct))
            {
                total = lector.GetInt64(0);
                if (!lector.IsDBNull(1))
                    filas.Add(mapear(lector));
            }
            return new PaginaAnalitica<T>(pagina.Pagina, pagina.TamanoPagina, total, filas);
        }, cancellationToken, pagina);

    private async Task<T> LeerAsync<T>(string sql, FiltroAnalitico filtro,
        Func<SqlDataReader, CancellationToken, Task<T>> mapear, CancellationToken cancellationToken,
        PaginacionAnalitica? pagina = null)
    {
        await using var conexion = new SqlConnection(cadenaConexion);
        await conexion.OpenAsync(cancellationToken);
        using var comando = new SqlCommand(sql, conexion);
        Parametro("@fechaInicial", SqlDbType.Date, filtro.FechaInicial);
        Parametro("@fechaFinal", SqlDbType.Date, filtro.FechaFinal);
        Parametro("@fuenteKey", SqlDbType.Int, filtro.FuenteKey);
        Parametro("@productoKey", SqlDbType.Int, filtro.ProductoKey);
        Parametro("@clasificacionKey", SqlDbType.Int, filtro.ClasificacionKey);
        Parametro("@sinClasificar", SqlDbType.Bit, filtro.SinClasificar);
        if (pagina is not null)
        {
            Parametro("@desplazamiento", SqlDbType.BigInt, pagina.Desplazamiento);
            Parametro("@tamano", SqlDbType.Int, pagina.TamanoPagina);
        }

        await using var lector = await comando.ExecuteReaderAsync(cancellationToken);
        return await mapear(lector, cancellationToken);

        void Parametro(string nombre, SqlDbType tipo, object? valor) =>
            comando.Parameters.Add(nombre, tipo).Value = valor ?? DBNull.Value;
    }

    private static async Task<IReadOnlyList<T>> FilasAsync<T>(
        SqlDataReader lector, Func<SqlDataReader, T> mapear, CancellationToken cancellationToken)
    {
        var filas = new List<T>();
        while (await lector.ReadAsync(cancellationToken))
            filas.Add(mapear(lector));
        return filas;
    }

    private static IndicadoresOpiniones Indicadores(SqlDataReader r, int i) =>
        new(r.GetInt64(i), Sentimientos(r, i + 1), r.GetInt64(i + 5), r.GetInt64(i + 6),
            Decimal(r, i + 7), Decimal(r, i + 8), Decimal(r, i + 9));

    private static DistribucionSentimientos Sentimientos(SqlDataReader r, int i) =>
        new(r.GetInt64(i), r.GetInt64(i + 1), r.GetInt64(i + 2), r.GetInt64(i + 3));

    private static FuenteAnalitica Fuente(SqlDataReader r, int i) => new(r.GetInt32(i), r.GetString(i + 1), r.GetString(i + 2));
    private static ProductoAnalitico Producto(SqlDataReader r, int i) =>
        new(r.GetInt32(i), r.GetString(i + 1), r.GetString(i + 2), r.GetString(i + 3), Texto(r, i + 4));
    private static ClasificacionAnalitica Clasificacion(SqlDataReader r, int i) => new(r.GetInt32(i), r.GetString(i + 1));
    private static DateOnly? Fecha(SqlDataReader r, int i) => r.IsDBNull(i) ? null : DateOnly.FromDateTime(r.GetDateTime(i));
    private static decimal? Decimal(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDecimal(i);
    private static string? Texto(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}

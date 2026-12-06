using System.Data;
using System.Text.Json;
using AnalisisOpiniones.Application.Hechos;
using Microsoft.Data.SqlClient;

namespace AnalisisOpiniones.Infrastructure.Hechos;

internal sealed class AlmacenHechosSql(string cadenaConexion) : IAlmacenHechos
{
    public async Task<IReadOnlyList<ResultadoFuenteHechos>> CargarAsync(CancellationToken cancellationToken)
    {
        await using var conexion = new SqlConnection(cadenaConexion);
        await conexion.OpenAsync(cancellationToken);
        await using var transaccion = (SqlTransaction)await conexion.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        var resultados = await CargarAsync(conexion, transaccion, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await transaccion.CommitAsync(CancellationToken.None);
        return resultados;
    }

    internal static async Task<IReadOnlyList<ResultadoFuenteHechos>> CargarAsync(
        SqlConnection conexion, SqlTransaction transaccion, CancellationToken cancellationToken)
    {
        using var bloqueo = new SqlCommand("""
            DECLARE @resultado int;
            EXEC @resultado = sys.sp_getapplock @Resource = N'AnalisisOpinionesETL.CargaHechos',
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
            SELECT @resultado;
            """, conexion, transaccion);
        if ((int)(await bloqueo.ExecuteScalarAsync(cancellationToken))! < 0)
            throw new InvalidOperationException("No se pudo obtener el bloqueo para la carga de hechos.");

        var opiniones = new List<OpinionParaCarga>();
        using var lectura = new SqlCommand("""
            SELECT r.RegistroId, r.RegistroExternoId, r.FechaOriginal, r.ClienteExternoId,
                   r.ProductoExternoId, r.ClasificacionOriginal, r.PuntajeOriginal, r.ComentarioOriginal
            FROM staging.RegistroExtraido AS r
            JOIN staging.Ejecucion AS e ON e.EjecucionId = r.EjecucionId
            WHERE e.Estado IN (N'Completada', N'Parcial') AND e.FechaFinUtc IS NOT NULL;
            """, conexion, transaccion);
        await using (var lector = await lectura.ExecuteReaderAsync(cancellationToken))
        {
            while (await lector.ReadAsync(cancellationToken))
            {
                var opinion = OpinionParaCarga.Transformar(lector.GetInt64(0),
                    Texto(1), Texto(2), Texto(3), Texto(4), Texto(5), Texto(6), Texto(7));
                if (opinion is not null)
                    opiniones.Add(opinion);
            }

            string? Texto(int ordinal) => lector.IsDBNull(ordinal) ? null : lector.GetString(ordinal);
        }

        using var carga = new SqlCommand(CargaSql, conexion, transaccion) { CommandTimeout = 120 };
        carga.Parameters.Add("@opiniones", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(opiniones);
        var resultados = new List<ResultadoFuenteHechos>();
        await using (var lector = await carga.ExecuteReaderAsync(cancellationToken))
        {
            while (await lector.ReadAsync(cancellationToken))
            {
                resultados.Add(new ResultadoFuenteHechos(lector.GetString(0), lector.GetInt64(1), lector.GetInt64(2),
                    lector.GetInt64(3), lector.GetInt64(4), lector.GetInt64(5)));
            }
        }

        return resultados;
    }

    private const string CargaSql = """
        SET NOCOUNT ON;
        SET XACT_ABORT ON;

        CREATE TABLE #normalizadas (
            RegistroId bigint PRIMARY KEY, OpinionId nvarchar(100) COLLATE DATABASE_DEFAULT, Fecha date,
            ClienteId nvarchar(100) COLLATE DATABASE_DEFAULT, ProductoId nvarchar(100) COLLATE DATABASE_DEFAULT,
            Clasificacion nvarchar(30) COLLATE DATABASE_DEFAULT, Puntaje decimal(5,2),
            ClasificacionEsOriginal bit, TieneComentario bit
        );
        INSERT #normalizadas
        SELECT RegistroId, OpinionId, Fecha, ClienteId, ProductoId, Clasificacion, Puntaje,
               ClasificacionEsOriginal, TieneComentario
        FROM OPENJSON(@opiniones)
        WITH (RegistroId bigint, OpinionId nvarchar(100), Fecha date, ClienteId nvarchar(100),
              ProductoId nvarchar(100), Clasificacion nvarchar(30), Puntaje decimal(5,2),
              ClasificacionEsOriginal bit, TieneComentario bit);

        CREATE TABLE #evaluadas (
            RegistroId bigint PRIMARY KEY, CodigoFuente nvarchar(50) COLLATE DATABASE_DEFAULT,
            OpinionId nvarchar(100) COLLATE DATABASE_DEFAULT,
            FechaExtraccionUtc datetime2, FechaKey int, ProductoKey int, ClienteKey int,
            FuenteKey int, ClasificacionKey int, Puntaje decimal(5,2), Valida bit,
            ClasificacionEsOriginal bit, TieneComentario bit, HuellaComentario binary(32)
        );

        INSERT #evaluadas
        SELECT r.RegistroId, f.Codigo, o.OpinionId, r.FechaExtraccionUtc, fecha.FechaKey, producto.ProductoKey,
               cliente.ClienteKey, fuente.FuenteKey, clasificacion.ClasificacionKey, o.Puntaje,
               CASE WHEN o.RegistroId IS NULL OR fecha.FechaKey IS NULL OR fuente.FuenteKey IS NULL
                       OR (o.ProductoId IS NOT NULL AND producto.ProductoKey IS NULL)
                       OR (o.ClienteId IS NOT NULL AND cliente.ClienteKey IS NULL)
                       OR (o.Clasificacion IS NOT NULL AND clasificacion.ClasificacionKey IS NULL)
                    THEN 0 ELSE 1 END,
               o.ClasificacionEsOriginal, o.TieneComentario,
               CASE WHEN o.TieneComentario = 1 THEN HASHBYTES('SHA2_256', r.ComentarioOriginal) END
        FROM staging.RegistroExtraido AS r
        JOIN staging.Ejecucion AS e ON e.EjecucionId = r.EjecucionId
        JOIN config.FuenteDatos AS f ON f.FuenteId = r.FuenteId
        LEFT JOIN #normalizadas AS o ON o.RegistroId = r.RegistroId
        LEFT JOIN dw.DimFecha AS fecha ON fecha.Fecha = o.Fecha
        LEFT JOIN dw.DimFuente AS fuente ON fuente.CodigoFuente = f.Codigo
        LEFT JOIN dw.DimProducto AS producto ON producto.SistemaOrigen = f.Codigo AND producto.ProductoIdOriginal = o.ProductoId
        LEFT JOIN dw.DimCliente AS cliente ON cliente.SistemaOrigen = f.Codigo AND cliente.ClienteIdOriginal = o.ClienteId
        LEFT JOIN dw.DimClasificacion AS clasificacion ON clasificacion.Nombre = o.Clasificacion
        WHERE e.Estado IN (N'Completada', N'Parcial') AND e.FechaFinUtc IS NOT NULL
        OPTION (LOOP JOIN, MAXDOP 1, MAX_GRANT_PERCENT = 1);

        -- Prioriza la clasificacion original entre copias de una opinion con el mismo comentario.
        ;WITH clasificaciones AS (
            SELECT FuenteKey, OpinionId, HuellaComentario, ClasificacionKey,
                   ROW_NUMBER() OVER (
                       PARTITION BY FuenteKey, OpinionId, HuellaComentario
                       ORDER BY ClasificacionEsOriginal DESC, FechaExtraccionUtc DESC, RegistroId DESC
                   ) AS Prioridad
            FROM #evaluadas WHERE Valida = 1 AND ClasificacionKey IS NOT NULL
        )
        SELECT FuenteKey, OpinionId, HuellaComentario, ClasificacionKey
        INTO #clasificacionesHechos
        FROM clasificaciones WHERE Prioridad = 1 OPTION (MAXDOP 1, MAX_GRANT_PERCENT = 1);
        CREATE UNIQUE CLUSTERED INDEX IX_ClasificacionOpinion
            ON #clasificacionesHechos (FuenteKey, OpinionId, HuellaComentario) WITH (MAXDOP = 1);

        DECLARE @completadas table (FuenteKey int);
        UPDATE existente SET ClasificacionKey = clasificacion.ClasificacionKey
        OUTPUT inserted.FuenteKey INTO @completadas
        FROM dw.FactOpinion AS existente
        JOIN #clasificacionesHechos AS clasificacion
            ON clasificacion.FuenteKey = existente.FuenteKey AND clasificacion.OpinionId = existente.OpinionIdOriginal
            AND (clasificacion.HuellaComentario = HASHBYTES('SHA2_256', existente.Comentario)
                 OR (clasificacion.HuellaComentario IS NULL AND existente.Comentario IS NULL))
        WHERE existente.ClasificacionKey IS NULL
        OPTION (MAXDOP 1, MAX_GRANT_PERCENT = 1);

        DECLARE @insertadas table (FuenteKey int);
        ;WITH candidatas AS (
            SELECT *, ROW_NUMBER() OVER (
                PARTITION BY FuenteKey, OpinionId ORDER BY FechaExtraccionUtc DESC, RegistroId DESC
            ) AS Prioridad
            FROM #evaluadas WHERE Valida = 1
        )
        INSERT dw.FactOpinion (OpinionIdOriginal, FechaKey, ProductoKey, ClienteKey, FuenteKey,
                               ClasificacionKey, Comentario, PuntajeSatisfaccion)
        OUTPUT inserted.FuenteKey INTO @insertadas
        SELECT c.OpinionId, c.FechaKey, c.ProductoKey, c.ClienteKey, c.FuenteKey,
               clasificacion.ClasificacionKey, CASE WHEN c.TieneComentario = 1 THEN r.ComentarioOriginal END, c.Puntaje
        FROM candidatas AS c
        JOIN staging.RegistroExtraido AS r ON r.RegistroId = c.RegistroId
        LEFT JOIN #clasificacionesHechos AS clasificacion
            ON clasificacion.FuenteKey = c.FuenteKey AND clasificacion.OpinionId = c.OpinionId
            AND (clasificacion.HuellaComentario = c.HuellaComentario
                 OR (clasificacion.HuellaComentario IS NULL AND c.HuellaComentario IS NULL))
        WHERE c.Prioridad = 1 AND NOT EXISTS (
            SELECT 1 FROM dw.FactOpinion AS existente
            WHERE existente.FuenteKey = c.FuenteKey AND existente.OpinionIdOriginal = c.OpinionId
        )
        OPTION (MAXDOP 1, MAX_GRANT_PERCENT = 1);

        WITH conteos AS (
            SELECT CodigoFuente, FuenteKey, COUNT_BIG(*) AS Leidas,
                   COUNT_BIG(CASE WHEN Valida = 0 THEN 1 END) AS Invalidas
            FROM #evaluadas
            GROUP BY CodigoFuente, FuenteKey
        ), inserciones AS (
            SELECT FuenteKey, COUNT_BIG(*) AS Cantidad FROM @insertadas GROUP BY FuenteKey
        ), completadas AS (
            SELECT FuenteKey, COUNT_BIG(*) AS Cantidad FROM @completadas GROUP BY FuenteKey
        )
        SELECT c.CodigoFuente, c.Leidas, COALESCE(i.Cantidad, 0), COALESCE(a.Cantidad, 0),
               c.Leidas - c.Invalidas - COALESCE(i.Cantidad, 0) - COALESCE(a.Cantidad, 0), c.Invalidas
        FROM conteos AS c
        LEFT JOIN inserciones AS i ON i.FuenteKey = c.FuenteKey
        LEFT JOIN completadas AS a ON a.FuenteKey = c.FuenteKey
        ORDER BY c.CodigoFuente
        OPTION (MAXDOP 1, MAX_GRANT_PERCENT = 1);
        """;
}

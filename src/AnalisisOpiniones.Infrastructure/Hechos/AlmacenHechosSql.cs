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
                   r.ProductoExternoId, r.ClasificacionOriginal, r.PuntajeOriginal
            FROM staging.RegistroExtraido AS r
            JOIN staging.Ejecucion AS e ON e.EjecucionId = r.EjecucionId
            WHERE e.Estado IN (N'Completada', N'Parcial') AND e.FechaFinUtc IS NOT NULL;
            """, conexion, transaccion);
        await using (var lector = await lectura.ExecuteReaderAsync(cancellationToken))
        {
            while (await lector.ReadAsync(cancellationToken))
            {
                var opinion = OpinionParaCarga.Transformar(lector.GetInt64(0),
                    Texto(1), Texto(2), Texto(3), Texto(4), Texto(5), Texto(6));
                if (opinion is not null)
                    opiniones.Add(opinion);
            }

            string? Texto(int ordinal) => lector.IsDBNull(ordinal) ? null : lector.GetString(ordinal);
        }

        using var carga = new SqlCommand(CargaSql, conexion, transaccion);
        carga.Parameters.Add("@opiniones", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(opiniones);
        var resultados = new List<ResultadoFuenteHechos>();
        await using (var lector = await carga.ExecuteReaderAsync(cancellationToken))
        {
            while (await lector.ReadAsync(cancellationToken))
            {
                resultados.Add(new ResultadoFuenteHechos(lector.GetString(0), lector.GetInt64(1), lector.GetInt64(2),
                    lector.GetInt64(3), lector.GetInt64(4)));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await transaccion.CommitAsync(CancellationToken.None);
        return resultados;
    }

    private const string CargaSql = """
        SET NOCOUNT ON;
        SET XACT_ABORT ON;

        DECLARE @evaluadas table (
            RegistroId bigint PRIMARY KEY, CodigoFuente nvarchar(50), OpinionId nvarchar(100),
            FechaExtraccionUtc datetime2, FechaKey int, ProductoKey int, ClienteKey int,
            FuenteKey int, ClasificacionKey int, Puntaje decimal(5,2), Valida bit
        );

        INSERT @evaluadas
        SELECT r.RegistroId, f.Codigo, o.OpinionId, r.FechaExtraccionUtc, fecha.FechaKey, producto.ProductoKey,
               cliente.ClienteKey, fuente.FuenteKey, clasificacion.ClasificacionKey, o.Puntaje,
               CASE WHEN o.RegistroId IS NULL OR fecha.FechaKey IS NULL OR fuente.FuenteKey IS NULL
                       OR (o.ProductoId IS NOT NULL AND producto.ProductoKey IS NULL)
                       OR (o.ClienteId IS NOT NULL AND cliente.ClienteKey IS NULL)
                       OR (o.Clasificacion IS NOT NULL AND clasificacion.ClasificacionKey IS NULL)
                    THEN 0 ELSE 1 END
        FROM staging.RegistroExtraido AS r
        JOIN staging.Ejecucion AS e ON e.EjecucionId = r.EjecucionId
        JOIN config.FuenteDatos AS f ON f.FuenteId = r.FuenteId
        LEFT JOIN OPENJSON(@opiniones)
            WITH (RegistroId bigint, OpinionId nvarchar(100), Fecha date, ClienteId nvarchar(100),
                  ProductoId nvarchar(100), Clasificacion nvarchar(30), Puntaje decimal(5,2)) AS o
            ON o.RegistroId = r.RegistroId
        LEFT JOIN dw.DimFecha AS fecha ON fecha.Fecha = o.Fecha
        LEFT JOIN dw.DimFuente AS fuente ON fuente.CodigoFuente = f.Codigo
        LEFT JOIN dw.DimProducto AS producto ON producto.SistemaOrigen = f.Codigo AND producto.ProductoIdOriginal = o.ProductoId
        LEFT JOIN dw.DimCliente AS cliente ON cliente.SistemaOrigen = f.Codigo AND cliente.ClienteIdOriginal = o.ClienteId
        LEFT JOIN dw.DimClasificacion AS clasificacion ON clasificacion.Nombre = o.Clasificacion
        WHERE e.Estado IN (N'Completada', N'Parcial') AND e.FechaFinUtc IS NOT NULL;

        DECLARE @insertadas table (FuenteKey int);
        ;WITH candidatas AS (
            SELECT *, ROW_NUMBER() OVER (
                PARTITION BY FuenteKey, OpinionId ORDER BY FechaExtraccionUtc DESC, RegistroId DESC
            ) AS Prioridad
            FROM @evaluadas WHERE Valida = 1
        )
        INSERT dw.FactOpinion (OpinionIdOriginal, FechaKey, ProductoKey, ClienteKey, FuenteKey,
                               ClasificacionKey, Comentario, PuntajeSatisfaccion)
        OUTPUT inserted.FuenteKey INTO @insertadas
        SELECT c.OpinionId, c.FechaKey, c.ProductoKey, c.ClienteKey, c.FuenteKey,
               c.ClasificacionKey, r.ComentarioOriginal, c.Puntaje
        FROM candidatas AS c
        JOIN staging.RegistroExtraido AS r ON r.RegistroId = c.RegistroId
        WHERE c.Prioridad = 1 AND NOT EXISTS (
            SELECT 1 FROM dw.FactOpinion AS existente
            WHERE existente.FuenteKey = c.FuenteKey AND existente.OpinionIdOriginal = c.OpinionId
        );

        WITH conteos AS (
            SELECT CodigoFuente, FuenteKey, COUNT_BIG(*) AS Leidas,
                   COUNT_BIG(CASE WHEN Valida = 0 THEN 1 END) AS Invalidas
            FROM @evaluadas
            GROUP BY CodigoFuente, FuenteKey
        ), inserciones AS (
            SELECT FuenteKey, COUNT_BIG(*) AS Cantidad FROM @insertadas GROUP BY FuenteKey
        )
        SELECT c.CodigoFuente, c.Leidas, COALESCE(i.Cantidad, 0),
               c.Leidas - c.Invalidas - COALESCE(i.Cantidad, 0), c.Invalidas
        FROM conteos AS c
        LEFT JOIN inserciones AS i ON i.FuenteKey = c.FuenteKey
        ORDER BY c.CodigoFuente;
        """;
}

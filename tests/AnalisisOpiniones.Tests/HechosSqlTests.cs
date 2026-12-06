using System.Data;
using System.Diagnostics;
using AnalisisOpiniones.Infrastructure.Hechos;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace AnalisisOpiniones.Tests;

[Collection("Carga SQL de hechos")]
public sealed class HechosSqlTests(ITestOutputHelper salida)
{
    [SqlHechosFact]
    public async Task Completa_solo_clasificaciones_ausentes_y_repite_la_carga()
    {
        var volumen = Environment.GetEnvironmentVariable("ETL_VOLUMEN_HECHOS") == "50000" ? 50000 : 0;
        var prefijo = "PRUEBA-" + Guid.NewGuid().ToString("N") + "-";
        await using var conexion = new SqlConnection(Environment.GetEnvironmentVariable("ETL_SQL_PRUEBAS"));
        await conexion.OpenAsync();
        await using var transaccion = (SqlTransaction)await conexion.BeginTransactionAsync(IsolationLevel.Serializable);
        using var datos = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @fecha varchar(10) = (SELECT CONVERT(varchar(10), MIN(Fecha), 23) FROM dw.DimFecha);
            DECLARE @fuenteId int = (SELECT FuenteId FROM config.FuenteDatos WHERE Codigo = N'RESENAS_WEB');
            DECLARE @fuenteKey int = (SELECT FuenteKey FROM dw.DimFuente WHERE CodigoFuente = N'RESENAS_WEB');
            DECLARE @positiva int = (SELECT ClasificacionKey FROM dw.DimClasificacion WHERE Nombre = N'Positiva');
            INSERT staging.Ejecucion (Estado, FechaFinUtc) VALUES (N'Completada', SYSUTCDATETIME());
            DECLARE @ejecucion bigint = CONVERT(bigint, SCOPE_IDENTITY());
            INSERT dw.FactOpinion (OpinionIdOriginal, FuenteKey, ClasificacionKey, Comentario, PuntajeSatisfaccion)
            VALUES (@prefijo + 'A', @fuenteKey, NULL, N'Excelente', 2),
                   (@prefijo + 'B', @fuenteKey, @positiva, N'Excelente', 4),
                   (@prefijo + 'C', @fuenteKey, NULL, N'Recibido el martes', NULL);

            INSERT staging.RegistroExtraido
                (EjecucionId, FuenteId, RegistroExternoId, FechaOriginal, ComentarioOriginal,
                 ClasificacionOriginal, DatosOriginalesJson, FechaExtraccionUtc)
            SELECT @ejecucion, @fuenteId, @prefijo + v.Id, v.Fecha, v.Comentario, v.Clasificacion,
                   N'{}', DATEADD(SECOND, v.Orden, SYSUTCDATETIME())
            FROM (VALUES
                ('A', @fecha, N'Excelente', N'Negativa', 0),
                ('A', @fecha, N'Excelente', NULL, 1),
                ('B', @fecha, N'Excelente', N'Negativa', 0),
                ('C', @fecha, N'Excelente', NULL, 0),
                ('D', @fecha, N'Cumple su funcion', NULL, 0),
                ('D', @fecha, N'Cumple su funcion', NULL, 1),
                ('E', '2025-02-30', N'Excelente', NULL, 0)
            ) AS v(Id, Fecha, Comentario, Clasificacion, Orden);

            IF @volumen > 0
            BEGIN
                SELECT ROW_NUMBER() OVER (ORDER BY RegistroId) AS Fila,
                       FechaOriginal, ClienteExternoId, ProductoExternoId, ComentarioOriginal, PuntajeOriginal
                INTO #muestraHechos
                FROM staging.RegistroExtraido WHERE EjecucionId = 6 AND FuenteId = @fuenteId;
                DECLARE @muestra int = (SELECT COUNT(*) FROM #muestraHechos);
                IF @muestra = 0 THROW 50000, 'Faltan resenas de la ejecucion 6 para la prueba de volumen.', 1;

                INSERT staging.RegistroExtraido
                    (EjecucionId, FuenteId, RegistroExternoId, FechaOriginal, ClienteExternoId, ProductoExternoId,
                     ComentarioOriginal, PuntajeOriginal, DatosOriginalesJson)
                SELECT @ejecucion, @fuenteId, @prefijo + CONVERT(varchar(10), n.value), m.FechaOriginal,
                       m.ClienteExternoId, m.ProductoExternoId, m.ComentarioOriginal, m.PuntajeOriginal, N'{}'
                FROM GENERATE_SERIES(1, @volumen, 1) AS n
                JOIN #muestraHechos AS m ON m.Fila = (n.value - 1) % @muestra + 1;
            END;
            """, conexion, transaccion);
        datos.Parameters.Add("@prefijo", SqlDbType.NVarChar, 50).Value = prefijo;
        datos.Parameters.Add("@volumen", SqlDbType.Int).Value = volumen;
        await datos.ExecuteNonQueryAsync();

        using var claves = new SqlCommand("""
            SELECT OpinionKey FROM dw.FactOpinion WHERE OpinionIdOriginal = @id;
            """, conexion, transaccion);
        claves.Parameters.Add("@id", SqlDbType.NVarChar, 100).Value = prefijo + "A";
        var claveOriginal = (long)(await claves.ExecuteScalarAsync())!;

        var reloj = Stopwatch.StartNew();
        await AlmacenHechosSql.CargarAsync(conexion, transaccion, CancellationToken.None);
        reloj.Stop();
        if (volumen > 0)
        {
            salida.WriteLine("Transformacion y carga SQL de 50.000 resenas replicadas: {0:F3} segundos.",
                reloj.Elapsed.TotalSeconds);
            Assert.True(reloj.Elapsed < TimeSpan.FromMinutes(5));
        }

        var repeticion = await AlmacenHechosSql.CargarAsync(conexion, transaccion, CancellationToken.None);
        Assert.All(repeticion, resultado =>
        {
            Assert.Equal(0, resultado.Insertadas);
            Assert.Equal(0, resultado.ClasificacionesCompletadas);
        });
        Assert.True(repeticion.Single(r => r.Fuente == "RESENAS_WEB").Invalidas >= 1);
        Assert.Equal(claveOriginal, (long)(await claves.ExecuteScalarAsync())!);

        using var consulta = new SqlCommand("""
            SELECT RIGHT(o.OpinionIdOriginal, 1), c.Nombre, o.PuntajeSatisfaccion
            FROM dw.FactOpinion o LEFT JOIN dw.DimClasificacion c ON o.ClasificacionKey = c.ClasificacionKey
            WHERE o.OpinionIdOriginal IN (@prefijo + 'A', @prefijo + 'B', @prefijo + 'C', @prefijo + 'D', @prefijo + 'E')
            ORDER BY o.OpinionIdOriginal;
            SELECT COUNT(*) FROM dw.FactOpinion WHERE OpinionIdOriginal LIKE @prefijo + N'%';
            """, conexion, transaccion);
        consulta.Parameters.Add("@prefijo", SqlDbType.NVarChar, 50).Value = prefijo;
        await using (var lector = await consulta.ExecuteReaderAsync())
        {
            var resultados = new List<(string, string?, decimal?)>();
            while (await lector.ReadAsync())
                resultados.Add((lector.GetString(0), lector.IsDBNull(1) ? null : lector.GetString(1),
                    lector.IsDBNull(2) ? null : lector.GetDecimal(2)));

            Assert.Equal(new (string, string?, decimal?)[]
            {
                ("A", "Negativa", 2), ("B", "Positiva", 4), ("C", null, null), ("D", "Neutra", null)
            }, resultados);
            Assert.True(await lector.NextResultAsync());
            Assert.True(await lector.ReadAsync());
            Assert.Equal(volumen + 4, lector.GetInt32(0));
        }
        await transaccion.RollbackAsync();
    }

    private sealed class SqlHechosFactAttribute : FactAttribute
    {
        public SqlHechosFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ETL_SQL_PRUEBAS")))
                Skip = "Requiere ETL_SQL_PRUEBAS con las cinco dimensiones cargadas.";
        }
    }
}

[CollectionDefinition("Carga SQL de hechos", DisableParallelization = true)]
public sealed class CargaHechosSqlCollection;

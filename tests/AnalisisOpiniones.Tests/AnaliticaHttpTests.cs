using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AnalisisOpiniones.Application.Analitica;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AnalisisOpiniones.Tests;

public sealed class AnaliticaHttpTests(SitioHttpLocal api) : IClassFixture<SitioHttpLocal>
{
    private const string Base = "/api/v1/analitica";
    internal const string ConexionPruebas = "ETL_SQL_PRUEBAS";

    [SqlAnaliticaFact]
    public async Task Resumen_y_sentimientos_coinciden_con_el_warehouse()
    {
        var resumen = await ConsultarAsync<ResumenAnalitico>("/resumen");
        var sentimientos = await ConsultarAsync<DistribucionSentimientos>("/sentimientos");
        var esperado = (await IndicadoresSqlAsync("N'Total'")).Single().Value;
        Assert.Equal(esperado, resumen.Indicadores);
        Assert.Equal(esperado.Sentimientos, sentimientos);

        var entidades = await SqlAsync("""
            SELECT COUNT(DISTINCT ClienteKey), COUNT(DISTINCT ProductoKey) FROM dw.FactOpinion;
            """, r => (r.GetInt32(0), r.GetInt32(1)));
        Assert.Equal(entidades.Single(), ((int)resumen.ClientesIdentificados, (int)resumen.ProductosConOpiniones));
    }

    [SqlAnaliticaFact]
    public async Task Fuentes_tendencias_y_productos_coinciden_con_totales_agrupados_en_sql()
    {
        var fuentes = await ConsultarAsync<List<IndicadoresFuente>>("/fuentes");
        var tendencias = await ConsultarAsync<List<IndicadoresMes>>("/tendencias");

        var fuentesSql = await IndicadoresSqlAsync("CONVERT(nvarchar(50), o.FuenteKey)", "o.FuenteKey");
        Assert.Equal(fuentesSql.Count, fuentes.Count);
        Assert.All(fuentes, f => Assert.Equal(fuentesSql[f.Fuente.FuenteKey.ToString()], f.Indicadores));

        var fechasSql = await IndicadoresSqlAsync("CONVERT(nvarchar(7), d.Fecha, 126)", "CONVERT(nvarchar(7), d.Fecha, 126)",
            "d.Fecha IS NOT NULL");
        Assert.Equal(fechasSql.Count, tendencias.Count);
        Assert.All(tendencias, f => Assert.Equal(fechasSql[f.Mes.ToString("yyyy-MM", CultureInfo.InvariantCulture)], f.Indicadores));
        Assert.Equal(tendencias.OrderBy(t => t.Mes), tendencias);

        var productosSql = await IndicadoresSqlAsync("CONVERT(nvarchar(20), o.ProductoKey)", "o.ProductoKey",
            "o.ProductoKey IS NOT NULL");
        const int tamanoPagina = 100;
        var productos = new List<IndicadoresProducto>();
        for (var pagina = 1; (pagina - 1) * tamanoPagina < productosSql.Count; pagina++)
        {
            var resultado = await ConsultarAsync<PaginaAnalitica<IndicadoresProducto>>(
                $"/productos?tamanoPagina={tamanoPagina}&pagina={pagina}");
            Assert.Equal(productosSql.Count, resultado.Total);
            productos.AddRange(resultado.Elementos);
        }

        var ordenSql = productosSql.OrderByDescending(p => p.Value.TotalOpiniones).ThenBy(p => int.Parse(p.Key));
        Assert.Equal(ordenSql.Select(p => p.Key), productos.Select(p => p.Producto.ProductoKey.ToString()));
        Assert.All(productos, p => Assert.Equal(productosSql[p.Producto.ProductoKey.ToString()], p.Indicadores));

        var filtros = await ConsultarAsync<OpcionesFiltro>("/filtros");
        Assert.Equal(productosSql.Count, filtros.Productos.Count);
        Assert.Equal(fuentesSql.Count, filtros.Fuentes.Count);
        var dimensiones = await SqlAsync("""
            SELECT MIN(d.Fecha), MAX(d.Fecha), COUNT(DISTINCT o.ClasificacionKey),
                   COUNT(CASE WHEN o.ClasificacionKey IS NULL THEN 1 END)
            FROM dw.FactOpinion o LEFT JOIN dw.DimFecha d ON d.FechaKey=o.FechaKey;
            """, r => (DateOnly.FromDateTime(r.GetDateTime(0)), DateOnly.FromDateTime(r.GetDateTime(1)), r.GetInt32(2), r.GetInt32(3)));
        var (inicio, fin, clasificaciones, sinClasificar) = dimensiones.Single();
        Assert.Equal(inicio, filtros.FechaInicial);
        Assert.Equal(fin, filtros.FechaFinal);
        Assert.Equal(clasificaciones, filtros.Clasificaciones.Count);
        Assert.Equal(sinClasificar > 0, filtros.IncluyeSinClasificar);
        Assert.Contains(filtros.Productos, p => p.Etiqueta == $"{p.ProductoIdOriginal} ({p.SistemaOrigen})");
        Assert.Contains(filtros.Productos.GroupBy(p => p.ProductoIdOriginal), g => g.Select(p => p.SistemaOrigen).Distinct().Count() > 1);
    }

    [SqlAnaliticaFact]
    public async Task Filtros_individuales_y_combinados_se_reflejan_en_los_resultados()
    {
        var muestra = (await SqlAsync("""
            SELECT TOP(1) d.Fecha, o.FuenteKey, o.ProductoKey, o.ClasificacionKey
            FROM dw.FactOpinion o JOIN dw.DimFecha d ON d.FechaKey=o.FechaKey
            WHERE o.ProductoKey IS NOT NULL AND o.ClasificacionKey IS NOT NULL ORDER BY o.OpinionKey;
            """, r => (DateOnly.FromDateTime(r.GetDateTime(0)), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)))).Single();
        var fecha = muestra.Item1.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var (consulta, predicado) in new[]
        {
            ($"fechaInicial={fecha}", $"d.Fecha >= '{fecha}'"),
            ($"fechaFinal={fecha}", $"d.Fecha <= '{fecha}'"),
            ($"fuenteKey={muestra.Item2}", $"o.FuenteKey = {muestra.Item2}"),
            ($"productoKey={muestra.Item3}", $"o.ProductoKey = {muestra.Item3}"),
            ($"clasificacionKey={muestra.Item4}", $"o.ClasificacionKey = {muestra.Item4}"),
            ("sinClasificar=true", "o.ClasificacionKey IS NULL")
        })
        {
            var esperado = (await IndicadoresSqlAsync("N'Total'", condicion: predicado)).Single().Value;
            Assert.Equal(esperado, (await ConsultarAsync<ResumenAnalitico>($"/resumen?{consulta}")).Indicadores);
        }

        var combinados = $"fechaInicial={fecha}&fechaFinal={fecha}&fuenteKey={muestra.Item2}" +
            $"&productoKey={muestra.Item3}&clasificacionKey={muestra.Item4}";
        var combinadoSql = (await IndicadoresSqlAsync("N'Total'", condicion: $"""
            d.Fecha = '{fecha}' AND o.FuenteKey = {muestra.Item2} AND o.ProductoKey = {muestra.Item3}
            AND o.ClasificacionKey = {muestra.Item4}
            """)).Single().Value;
        Assert.Equal(combinadoSql, (await ConsultarAsync<ResumenAnalitico>($"/resumen?{combinados}")).Indicadores);
        Assert.Equal(combinadoSql, Assert.Single(await ConsultarAsync<List<IndicadoresMes>>($"/tendencias?{combinados}")).Indicadores);
        var opiniones = await ConsultarAsync<PaginaAnalitica<OpinionAnalitica>>($"/opiniones?{combinados}");
        Assert.Equal(combinadoSql.TotalOpiniones, opiniones.Total);
        Assert.NotEmpty(opiniones.Elementos);
        Assert.All(opiniones.Elementos, o =>
        {
            Assert.Equal(muestra.Item1, o.Fecha);
            Assert.Equal(muestra.Item2, o.Fuente.FuenteKey);
            Assert.Equal(muestra.Item3, o.Producto?.ProductoKey);
            Assert.Equal(muestra.Item4, o.Clasificacion?.ClasificacionKey);
        });
    }

    [SqlAnaliticaFact]
    public async Task Paginacion_y_orden_respetan_empates_totales_y_puntajes_nulos()
    {
        var primera = await ConsultarAsync<PaginaAnalitica<IndicadoresProducto>>("/productos?orden=puntuacion&direccion=asc&tamanoPagina=3");
        var segunda = await ConsultarAsync<PaginaAnalitica<IndicadoresProducto>>("/productos?orden=puntuacion&direccion=asc&tamanoPagina=3&pagina=2");
        var claves = await SqlAsync("""
            SELECT TOP (6) ProductoKey FROM dw.FactOpinion WHERE ProductoKey IS NOT NULL GROUP BY ProductoKey
            ORDER BY CASE WHEN COUNT(PuntajeSatisfaccion)=0 THEN 1 ELSE 0 END,
                     ROUND(AVG(PuntajeSatisfaccion), 3), ProductoKey;
            """, r => r.GetInt32(0));
        Assert.Equal(claves, primera.Elementos.Concat(segunda.Elementos).Select(p => p.Producto.ProductoKey));
        Assert.Equal(primera.Total, segunda.Total);
        var fuera = await ConsultarAsync<PaginaAnalitica<IndicadoresProducto>>("/productos?pagina=2147483647&tamanoPagina=100");
        Assert.Equal(primera.Total, fuera.Total);
        Assert.Empty(fuera.Elementos);

        var resenas = await SqlAsync("""
            SELECT TOP (6) o.OpinionKey FROM dw.FactOpinion o LEFT JOIN dw.DimFecha d ON d.FechaKey=o.FechaKey
            ORDER BY d.Fecha DESC, o.OpinionKey DESC;
            """, r => r.GetInt64(0));
        var opiniones1 = await ConsultarAsync<PaginaAnalitica<OpinionAnalitica>>("/opiniones?tamanoPagina=3");
        var opiniones2 = await ConsultarAsync<PaginaAnalitica<OpinionAnalitica>>("/opiniones?tamanoPagina=3&pagina=2");
        Assert.Equal(resenas, opiniones1.Elementos.Concat(opiniones2.Elementos).Select(o => o.OpinionKey));

        var social = await ConsultarAsync<List<IndicadoresFuente>>("/fuentes");
        var indicadores = social.Single(f => f.Fuente.Codigo == "REDES_SOCIALES").Indicadores;
        Assert.Equal(0, indicadores.ConPuntuacion);
        Assert.Null(indicadores.PuntuacionPromedio);
        Assert.Null(indicadores.SatisfaccionPorPuntuacion);
        Assert.NotNull(indicadores.PositividadPorSentimiento);
    }

    [SqlAnaliticaFact]
    public async Task Sin_coincidencias_devuelve_ceros_nulos_y_colecciones_vacias()
    {
        const string filtro = "?fuenteKey=2147483647";
        var resumen = await ConsultarAsync<ResumenAnalitico>("/resumen" + filtro);
        Assert.Equal(new ResumenAnalitico(new IndicadoresOpiniones(0, new(0, 0, 0, 0), 0, 0, null, null, null), 0, 0), resumen);
        Assert.Empty(await ConsultarAsync<List<IndicadoresFuente>>("/fuentes" + filtro));
        Assert.Empty(await ConsultarAsync<List<IndicadoresMes>>("/tendencias" + filtro));
        var opiniones = await ConsultarAsync<PaginaAnalitica<OpinionAnalitica>>("/opiniones" + filtro);
        Assert.Equal(0, opiniones.Total);
        Assert.Empty(opiniones.Elementos);
        var opciones = await ConsultarAsync<OpcionesFiltro>("/filtros" + filtro);
        Assert.Null(opciones.FechaInicial);
        Assert.Null(opciones.FechaFinal);
        Assert.Empty(opciones.Productos);
        Assert.Empty(opciones.Fuentes);
        Assert.Empty(opciones.Clasificaciones);
    }

    [Theory]
    [InlineData("/resumen?fechaInicial=2025-02-30", "fechaInicial")]
    [InlineData("/resumen?fechaInicial=2025-04-01&fechaFinal=2025-01-01", "fechaFinal")]
    [InlineData("/fuentes?fuenteKey=0", "fuenteKey")]
    [InlineData("/productos?productoKey=1&productoKey=2", "productoKey")]
    [InlineData("/productos?orden=1%3BSELECT", "orden")]
    [InlineData("/productos?direccion=inversa", "direccion")]
    [InlineData("/opiniones?tamanoPagina=101", "tamanoPagina")]
    [InlineData("/opiniones?pagina=-2", "pagina")]
    [InlineData("/sentimientos?sinClasificar=true&clasificacionKey=1", "sinClasificar")]
    public async Task Parametros_invalidos_devuelven_400_con_el_campo(string ruta, string campo)
    {
        using var respuesta = await api.Cliente.GetAsync(Base + ruta);
        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        Assert.Equal("application/problem+json", respuesta.Content.Headers.ContentType?.MediaType);
        var json = await respuesta.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("errors").TryGetProperty(campo, out _));
    }

    [Fact]
    public async Task Fallo_sql_devuelve_500_sin_detalles_internos()
    {
        const string cadena = "Server=tcp:127.0.0.1,1;Database=AnalisisOpinionesETL;Integrated Security=True;Connect Timeout=1;ConnectRetryCount=0";
        await using var sinSql = await SitioHttpLocal.IniciarApiAsync(cadena);
        using var respuesta = await sinSql.Cliente.GetAsync(Base + "/resumen");
        Assert.Equal(HttpStatusCode.InternalServerError, respuesta.StatusCode);
        Assert.Equal("application/problem+json", respuesta.Content.Headers.ContentType?.MediaType);
        var cuerpo = await respuesta.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SqlException", cuerpo);
        Assert.DoesNotContain("Integrated Security", cuerpo);
        Assert.DoesNotContain("127.0.0.1", cuerpo);

        using var solicitud = new HttpRequestMessage(HttpMethod.Get, Base + "/resumen");
        solicitud.Headers.Accept.ParseAdd("text/plain");
        using var respuestaTexto = await sinSql.Cliente.SendAsync(solicitud);
        Assert.Equal(HttpStatusCode.InternalServerError, respuestaTexto.StatusCode);
        var texto = await respuestaTexto.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SqlException", texto);
        Assert.DoesNotContain("Integrated Security", texto);
        Assert.DoesNotContain("127.0.0.1", texto);
    }

    private async Task<T> ConsultarAsync<T>(string ruta) where T : class =>
        (await api.Cliente.GetFromJsonAsync<T>(Base + ruta))!;

    private static async Task<Dictionary<string, IndicadoresOpiniones>> IndicadoresSqlAsync(
        string clave, string? agrupacion = null, string? condicion = null)
    {
        var filas = await SqlAsync($"""
            SELECT {clave}, COUNT_BIG(*), COUNT_BIG(o.PuntajeSatisfaccion), COUNT_BIG(o.ClasificacionKey),
                   COALESCE(SUM(o.PuntajeSatisfaccion), 0),
                   COUNT_BIG(CASE WHEN o.PuntajeSatisfaccion >= 4 THEN 1 END),
                   COUNT_BIG(CASE WHEN k.Nombre = N'Positiva' THEN 1 END),
                   COUNT_BIG(CASE WHEN k.Nombre = N'Negativa' THEN 1 END),
                   COUNT_BIG(CASE WHEN k.Nombre = N'Neutra' THEN 1 END)
            FROM dw.FactOpinion o
            LEFT JOIN dw.DimClasificacion k ON o.ClasificacionKey = k.ClasificacionKey
            LEFT JOIN dw.DimFecha d ON o.FechaKey = d.FechaKey
            {(condicion is null ? "" : $"WHERE {condicion}")}
            {(agrupacion is null ? "" : $"GROUP BY {agrupacion}")}
            """, r =>
            {
                var total = r.GetInt64(1);
                var puntuadas = r.GetInt64(2);
                var clasificadas = r.GetInt64(3);
                var positivas = r.GetInt64(6);
                return (Clave: r.GetString(0), Indicadores: new IndicadoresOpiniones(total,
                    new DistribucionSentimientos(positivas, r.GetInt64(7), r.GetInt64(8), total - clasificadas),
                    puntuadas, total - puntuadas, Cociente(r.GetDecimal(4), puntuadas, 3),
                    Cociente(100m * r.GetInt64(5), puntuadas, 2), Cociente(100m * positivas, clasificadas, 2)));
            });
        return filas.ToDictionary(f => f.Clave, f => f.Indicadores);
    }

    private static decimal? Cociente(decimal numerador, long denominador, int decimales) =>
        denominador == 0 ? null : Math.Round(numerador / denominador, decimales, MidpointRounding.AwayFromZero);

    private static async Task<List<T>> SqlAsync<T>(string sql, Func<SqlDataReader, T> mapear)
    {
        await using var conexion = new SqlConnection(Environment.GetEnvironmentVariable(ConexionPruebas));
        await conexion.OpenAsync();
        using var comando = new SqlCommand(sql, conexion);
        await using var lector = await comando.ExecuteReaderAsync();
        var filas = new List<T>();
        while (await lector.ReadAsync())
            filas.Add(mapear(lector));
        return filas;
    }

    private sealed class SqlAnaliticaFactAttribute : FactAttribute
    {
        public SqlAnaliticaFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConexionPruebas)))
                Skip = "Requiere ETL_SQL_PRUEBAS con el Data Warehouse cargado.";
        }
    }
}

public sealed class SitioHttpLocal : IAsyncLifetime, IAsyncDisposable
{
    private const string Api = "AnalisisOpiniones.Api";
    private const string ConexionSql = "ConnectionStrings__AnalisisOpinionesETL";
    private Process? _proceso;
    public HttpClient Cliente { get; } = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static Task<SitioHttpLocal> IniciarApiAsync(string cadena) =>
        IniciarAsync(Path.Combine("src", Api), Api, ConexionSql, cadena);

    public static Task<SitioHttpLocal> IniciarDashboardAsync(string origen) =>
        IniciarAsync("dashboard", "AnalisisOpiniones.Dashboard", "Analitica__UrlApi", origen);

    private static async Task<SitioHttpLocal> IniciarAsync(string carpeta, string proyecto, string ajuste, string valor)
    {
        var sitio = new SitioHttpLocal();
        await sitio.IniciarProcesoAsync(carpeta, proyecto, ajuste, valor);
        return sitio;
    }

    public Task InitializeAsync() => IniciarProcesoAsync(Path.Combine("src", Api), Api, ConexionSql,
        Environment.GetEnvironmentVariable(AnaliticaHttpTests.ConexionPruebas));
    public Task DisposeAsync() => CerrarAsync();
    ValueTask IAsyncDisposable.DisposeAsync() => new(CerrarAsync());

    private async Task IniciarProcesoAsync(string carpeta, string proyecto, string ajuste, string? valor)
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(raiz.FullName, "AnalisisOpinionesClientes.sln")))
            raiz = raiz.Parent ?? throw new InvalidOperationException("No se encontro la solucion de pruebas.");
        var configuracion = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var directorio = Path.Combine(raiz.FullName, carpeta);
        var bin = Path.Combine(directorio, "bin", configuracion, "net8.0");
        var opciones = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = directorio, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        };
        opciones.ArgumentList.Add(Path.Combine(bin, proyecto + ".dll"));
        opciones.ArgumentList.Add("--urls=http://127.0.0.1:0");
        opciones.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        opciones.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        if (valor is not null)
            opciones.Environment[ajuste] = valor;
        _proceso = Process.Start(opciones) ?? throw new InvalidOperationException("No se pudo iniciar la API.");

        try
        {
            _ = _proceso.StandardError.ReadToEndAsync();
            using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            const string anuncio = "Now listening on: ";
            while (await _proceso.StandardOutput.ReadLineAsync(limite.Token) is { } linea)
            {
                var inicio = linea.IndexOf(anuncio, StringComparison.Ordinal);
                if (inicio < 0)
                    continue;
                Cliente.BaseAddress = new Uri(linea[(inicio + anuncio.Length)..].Trim());
                _ = _proceso.StandardOutput.ReadToEndAsync();
                return;
            }
            throw new InvalidOperationException("El sitio termino antes de abrir su puerto local.");
        }
        catch
        {
            await CerrarAsync();
            throw;
        }
    }

    private async Task CerrarAsync()
    {
        Cliente.Dispose();
        if (_proceso is null)
            return;
        if (!_proceso.HasExited)
            _proceso.Kill(entireProcessTree: true);
        await _proceso.WaitForExitAsync();
        _proceso.Dispose();
        _proceso = null;
    }
}

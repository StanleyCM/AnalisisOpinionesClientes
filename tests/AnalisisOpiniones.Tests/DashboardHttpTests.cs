using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AnalisisOpiniones.Tests;

public sealed class DashboardHttpTests
{
    [Fact]
    public async Task Sirve_el_tablero_y_la_biblioteca_local_sin_depender_de_la_api()
    {
        await using var tablero = await SitioHttpLocal.IniciarDashboardAsync("http://127.0.0.1:1");
        using var respuesta = await tablero.Cliente.GetAsync("/");
        respuesta.EnsureSuccessStatusCode();
        var html = await respuesta.Content.ReadAsStringAsync();
        Assert.Contains("Análisis de Opiniones de Clientes", html);
        Assert.Contains("/css/styles.css", html);
        Assert.Contains("/js/dashboard.js", html);
        Assert.Contains("default-src 'self'", respuesta.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("Chart.js v4.5.1",
            await tablero.Cliente.GetStringAsync("/js/vendor/chart.umd.4.5.1.min.js"));
        Assert.Contains("MIT License", await tablero.Cliente.GetStringAsync("/js/vendor/chartjs.LICENSE.txt"));
    }

    [Fact]
    public async Task Conserva_los_parametros_y_solo_comunica_las_consultas_permitidas()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var api = builder.Build();
        api.MapGet("/api/v1/analitica/productos", (HttpRequest r) => Results.Json(new
        {
            fuente = r.Query["fuenteKey"].ToString(),
            desde = r.Query["fechaInicial"].ToString(),
            pagina = r.Query["pagina"].ToString()
        }));
        api.MapGet("/api/v1/analitica/resumen", () => Results.BadRequest());
        api.MapGet("/api/v1/analitica/fuentes", () => Results.Redirect("/api/v1/analitica/productos"));
        await api.StartAsync();

        await using var tablero = await SitioHttpLocal.IniciarDashboardAsync(api.Urls.Single());
        using var correcta = await tablero.Cliente.GetAsync("/datos/productos?fuenteKey=3&fechaInicial=2025-01-01&pagina=2");
        correcta.EnsureSuccessStatusCode();
        var contenido = await correcta.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("3", contenido.GetProperty("fuente").GetString());
        Assert.Equal("2025-01-01", contenido.GetProperty("desde").GetString());
        Assert.Equal("2", contenido.GetProperty("pagina").GetString());
        Assert.True(correcta.Headers.CacheControl?.NoStore);
        Assert.False(correcta.Headers.Contains("Access-Control-Allow-Origin"));

        using var rutaAjena = await tablero.Cliente.GetAsync("/datos/health");
        using var metodoAjeno = await tablero.Cliente.PostAsync("/datos/productos", null);
        using var invalida = await tablero.Cliente.GetAsync("/datos/resumen");
        using var redirigida = await tablero.Cliente.GetAsync("/datos/fuentes");
        Assert.Equal(HttpStatusCode.NotFound, rutaAjena.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, metodoAjeno.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalida.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, redirigida.StatusCode);
    }

    [Fact]
    public async Task Informa_fallo_de_conexion_sin_exponer_el_destino()
    {
        await using var tablero = await SitioHttpLocal.IniciarDashboardAsync("http://127.0.0.1:1");
        using var respuesta = await tablero.Cliente.GetAsync("/datos/resumen");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respuesta.StatusCode);
        Assert.Equal("application/problem+json", respuesta.Content.Headers.ContentType?.MediaType);
        var cuerpo = await respuesta.Content.ReadAsStringAsync();
        Assert.Contains("No se pudo conectar con la API analítica.", JsonDocument.Parse(cuerpo).RootElement.GetProperty("title").GetString());
        Assert.DoesNotContain("127.0.0.1", cuerpo);
        Assert.DoesNotContain("HttpRequestException", cuerpo);
    }
}

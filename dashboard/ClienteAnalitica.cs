namespace AnalisisOpiniones.Dashboard;

internal sealed class ClienteAnalitica(HttpClient http, ILogger<ClienteAnalitica> logger)
{
    public async Task ConsultarAsync(string recurso, HttpContext contexto, CancellationToken cancellationToken)
    {
        contexto.Response.Headers.CacheControl = "no-store";
        try
        {
            using var respuesta = await http.GetAsync(
                "api/v1/analitica/" + recurso + contexto.Request.QueryString.ToUriComponent(), cancellationToken);
            if (respuesta.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                await ErrorAsync(contexto, 400, "Los filtros o la paginación no son válidos.");
                return;
            }

            if (!respuesta.IsSuccessStatusCode || respuesta.Content.Headers.ContentType?.MediaType != "application/json")
            {
                logger.LogWarning("La API analitica devolvio {Estado} para {Recurso}.", (int)respuesta.StatusCode, recurso);
                await ErrorAsync(contexto, 502, "La API analítica no pudo completar la consulta.");
                return;
            }

            contexto.Response.ContentType = "application/json; charset=utf-8";
            await respuesta.Content.CopyToAsync(contexto.Response.Body, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("La API analitica agoto el tiempo de espera para {Recurso}.", recurso);
            await ErrorAsync(contexto, 504, "La API analítica tardó demasiado en responder.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "No se pudo consultar {Recurso} en la API analitica.", recurso);
            await ErrorAsync(contexto, 503, "No se pudo conectar con la API analítica.");
        }
    }

    private static Task ErrorAsync(HttpContext contexto, int estado, string titulo) =>
        Results.Problem(statusCode: estado, title: titulo).ExecuteAsync(contexto);
}

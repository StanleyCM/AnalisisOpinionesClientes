using AnalisisOpiniones.Dashboard;

var builder = WebApplication.CreateBuilder(args);
var configurada = builder.Configuration["Analitica:UrlApi"];
if (!Uri.TryCreate(configurada, UriKind.Absolute, out var servidor) ||
    servidor.Scheme is not ("http" or "https") || servidor.UserInfo.Length != 0 ||
    servidor.PathAndQuery != "/" || servidor.Fragment.Length != 0)
{
    throw new InvalidOperationException("Analitica:UrlApi debe indicar el origen HTTP o HTTPS de la API.");
}

builder.Services.AddHttpClient<ClienteAnalitica>(cliente =>
{
    cliente.BaseAddress = servidor;
    cliente.Timeout = TimeSpan.FromSeconds(12);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false
});
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.Use(async (contexto, siguiente) =>
{
    var encabezados = contexto.Response.Headers;
    encabezados.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    encabezados.XContentTypeOptions = "nosniff";
    await siguiente();
});
app.UseDefaultFiles();
app.UseStaticFiles();

var grupo = app.MapGroup("/datos");
foreach (var recurso in new[] { "resumen", "sentimientos", "fuentes", "tendencias", "productos", "opiniones", "filtros" })
{
    grupo.MapGet("/" + recurso, (HttpContext contexto, ClienteAnalitica cliente, CancellationToken ct) =>
        cliente.ConsultarAsync(recurso, contexto, ct));
}

await app.RunAsync();

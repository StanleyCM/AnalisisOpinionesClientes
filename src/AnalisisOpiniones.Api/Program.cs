using AnalisisOpiniones.Api;
using AnalisisOpiniones.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AgregarInfraestructura(builder.Configuration);
builder.Services.AgregarAnalitica(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    .AddCheck<ComprobacionSqlServer>("sql_server", timeout: TimeSpan.FromSeconds(5));

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapHealthChecks("/health");
app.MapAnalitica();
await app.RunAsync();

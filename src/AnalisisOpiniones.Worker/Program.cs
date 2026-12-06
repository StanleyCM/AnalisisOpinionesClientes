using System.Data.Common;
using AnalisisOpiniones.Application.Dimensiones;
using AnalisisOpiniones.Application.Extraccion;
using AnalisisOpiniones.Application.Hechos;
using AnalisisOpiniones.Infrastructure;
using AnalisisOpiniones.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

const string opcionDimensiones = "--cargar-dimensiones";
const string opcionHechos = "--cargar-facts";
const string opcionSocialLocal = "--extraer-social-local";
var cargarDimensiones = args.Contains(opcionDimensiones, StringComparer.OrdinalIgnoreCase);
var cargarHechos = args.Contains(opcionHechos, StringComparer.OrdinalIgnoreCase);
var extraerSocialLocal = args.Contains(opcionSocialLocal, StringComparer.OrdinalIgnoreCase);
var opciones = new[] { opcionDimensiones, opcionHechos, opcionSocialLocal };
if (new[] { cargarDimensiones, cargarHechos, extraerSocialLocal }.Count(activa => activa) > 1)
{
    Console.Error.WriteLine("Selecciona un modo de ejecucion por vez.");
    return 1;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args.Where(arg => !opciones.Contains(arg, StringComparer.OrdinalIgnoreCase)).ToArray(),
    ContentRootPath = AppContext.BaseDirectory
});

string? rutaSocial = null;
if (cargarHechos)
{
    builder.Services.AgregarCargaHechos(builder.Configuration);
}
else
{
    var carpetaCsv = builder.Configuration["Fuentes:Encuestas:CarpetaCsv"];
    if (string.IsNullOrWhiteSpace(carpetaCsv))
    {
        Console.Error.WriteLine("Falta la configuracion Fuentes:Encuestas:CarpetaCsv.");
        return 1;
    }

    var rutaCatalogos = Path.GetFullPath(carpetaCsv, BuscarRaizSolucion());
    if (cargarDimensiones)
    {
        builder.Services.AgregarCargaDimensiones(builder.Configuration, rutaCatalogos);
    }
    else
    {
        if (extraerSocialLocal)
            rutaSocial = Path.Combine(rutaCatalogos, "social_comments.csv");
        builder.Services.AgregarInfraestructura(builder.Configuration);
        builder.Services.AgregarExtraccion(builder.Configuration,
            extraerSocialLocal ? null : Path.Combine(rutaCatalogos, "surveys_part1.csv"));
        builder.Services.AddSingleton<EjecutarExtraccion>();
    }
}

using var host = builder.Build();
await host.StartAsync();
var logger = host.Services.GetRequiredService<ILoggerFactory>()
    .CreateLogger(cargarHechos ? "Hechos" : cargarDimensiones ? "Dimensiones" : "Extraccion");
var detener = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
try
{
    if (cargarHechos)
    {
        await host.Services.GetRequiredService<CargarHechos>().EjecutarAsync(detener);
        return 0;
    }

    if (cargarDimensiones)
    {
        await host.Services.GetRequiredService<CargarDimensiones>().EjecutarAsync(detener);
        return 0;
    }

    await using var servidorSocial = rutaSocial is null ? null : await FuenteSocialLocal.IniciarAsync(rutaSocial, detener);
    if (servidorSocial is not null)
    {
        var configuracionSocial = builder.Configuration.GetSection("Fuentes:ComentariosSociales");
        configuracionSocial["BaseUrl"] = servidorSocial.Urls.Single();
        configuracionSocial["Endpoint"] = FuenteSocialLocal.Endpoint;
        configuracionSocial["TokenBearer"] = null;
        logger.LogInformation("Extrayendo comentarios sociales mediante el servidor HTTP local.");
    }

    var casoDeUso = host.Services.GetRequiredService<EjecutarExtraccion>();
    var resultado = await casoDeUso.EjecutarAsync(detener);
    return resultado.Estado == "Completada" ? 0 : 1;
}
catch (OperationCanceledException) when (detener.IsCancellationRequested)
{
    logger.LogWarning(cargarHechos ? "Carga de hechos cancelada." : cargarDimensiones
        ? "Carga de dimensiones cancelada."
        : "Extraccion cancelada antes de registrar la ejecucion.");
    return 1;
}
catch (DbException exception)
{
    logger.LogError(cargarHechos
        ? "No se pudo completar la carga de hechos. Codigo {Codigo}, estado {Estado}."
        : cargarDimensiones
        ? "No se pudo cargar las dimensiones en SQL Server. Codigo {Codigo}, estado {Estado}."
        : "No se pudo registrar o cerrar la ejecucion en SQL Server. Codigo {Codigo}, estado {Estado}.",
        exception.ErrorCode, exception.SqlState);
    return 1;
}
catch (InvalidOperationException exception) when (cargarHechos)
{
    logger.LogError("No se completo la carga de hechos. {Detalle}", exception.Message);
    return 1;
}
catch (Exception exception) when (extraerSocialLocal &&
    exception is IOException or UnauthorizedAccessException or InvalidDataException or
        Microsoft.VisualBasic.FileIO.MalformedLineException or System.Text.DecoderFallbackException)
{
    logger.LogError("No se completo la extraccion social local. {Tipo}", exception.GetType().Name);
    return 1;
}
catch (Exception exception) when (cargarDimensiones &&
    exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
{
    logger.LogError("No se completaron las dimensiones. {Detalle}", exception.Message);
    return 1;
}
finally
{
    await host.StopAsync();
}

static string BuscarRaizSolucion()
{
    for (var directorio = new DirectoryInfo(AppContext.BaseDirectory);
         directorio is not null;
         directorio = directorio.Parent)
    {
        if (File.Exists(Path.Combine(directorio.FullName, "AnalisisOpinionesClientes.sln")))
        {
            return directorio.FullName;
        }
    }

    return AppContext.BaseDirectory;
}

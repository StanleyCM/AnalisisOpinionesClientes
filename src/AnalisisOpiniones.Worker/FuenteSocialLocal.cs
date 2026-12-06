using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.VisualBasic.FileIO;

namespace AnalisisOpiniones.Worker;

internal static class FuenteSocialLocal
{
    public const string Endpoint = "/comentarios";

    public static async Task<WebApplication> IniciarAsync(string ruta, CancellationToken cancellationToken)
    {
        var comentarios = LeerComentarios(ruta, cancellationToken);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(opciones =>
        {
            opciones.Configure(new ConfigurationBuilder().Build());
            opciones.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();
        app.MapGet(Endpoint, (int? pagina) =>
        {
            const int porPagina = 100;
            var actual = pagina ?? 1;
            var paginas = (comentarios.Count + porPagina - 1) / porPagina;
            if (actual < 1 || actual > paginas)
                return Results.NotFound();

            var siguiente = actual < paginas ? $"{Endpoint}?pagina={actual + 1}" : null;
            return Results.Json(new { items = comentarios.Skip((actual - 1) * porPagina).Take(porPagina), next = siguiente });
        });
        try
        {
            await app.StartAsync(cancellationToken);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private static List<Dictionary<string, string>> LeerComentarios(string ruta, CancellationToken cancellationToken)
    {
        using var csv = new TextFieldParser(ruta, new UTF8Encoding(false, true)) { TrimWhiteSpace = false };
        csv.SetDelimiters(",");
        var requeridos = new[] { "IdComment", "IdCliente", "IdProducto", "Fuente", "Fecha", "Comentario" };
        var encabezados = csv.ReadFields();
        if (encabezados is null || encabezados.Distinct(StringComparer.Ordinal).Count() != encabezados.Length ||
            requeridos.Except(encabezados, StringComparer.Ordinal).Any())
        {
            throw new InvalidDataException("Encabezados invalidos en el CSV de comentarios sociales.");
        }

        var comentarios = new List<Dictionary<string, string>>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!csv.EndOfData)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var linea = csv.LineNumber;
            var valores = csv.ReadFields()!;
            if (valores.Length != encabezados.Length)
                throw new InvalidDataException($"Numero de campos invalido en CSV social, fila {linea}.");

            var comentario = encabezados.Zip(valores)
                .ToDictionary(campo => campo.First, campo => campo.Second, StringComparer.Ordinal);
            var id = comentario["IdComment"].Trim();
            if (id.Length is 0 or > 100 || !ids.Add(id))
            {
                throw new InvalidDataException($"IdComment ausente, demasiado largo o duplicado en CSV social, fila {linea}.");
            }

            comentarios.Add(comentario);
        }

        if (comentarios.Count == 0)
            throw new InvalidDataException("El CSV de comentarios sociales esta vacio.");

        return comentarios;
    }
}

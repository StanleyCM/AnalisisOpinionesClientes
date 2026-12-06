using System.Globalization;
using AnalisisOpiniones.Application.Analitica;

namespace AnalisisOpiniones.Api;

internal static class EndpointsAnalitica
{
    private const int MaximoPagina = 100;
    private static readonly string[] Filtros =
        ["fechaInicial", "fechaFinal", "fuenteKey", "productoKey", "clasificacionKey", "sinClasificar"];

    public static void MapAnalitica(this IEndpointRouteBuilder app)
    {
        var grupo = app.MapGroup("/api/v1/analitica");
        grupo.MapGet("/resumen", (HttpRequest r, IConsultasAnaliticas consultas, CancellationToken ct) =>
            ConFiltros(r.Query, filtro => consultas.ResumenAsync(filtro, ct)));
        grupo.MapGet("/sentimientos", (HttpRequest r, IConsultasAnaliticas consultas, CancellationToken ct) =>
            ConFiltros(r.Query, filtro => consultas.SentimientosAsync(filtro, ct)));
        grupo.MapGet("/fuentes", (HttpRequest r, IConsultasAnaliticas consultas, CancellationToken ct) =>
            ConFiltros(r.Query, filtro => consultas.FuentesAsync(filtro, ct)));
        grupo.MapGet("/tendencias", (HttpRequest r, IConsultasAnaliticas consultas, CancellationToken ct) =>
            ConFiltros(r.Query, filtro => consultas.TendenciasAsync(filtro, ct)));
        grupo.MapGet("/filtros", (HttpRequest r, IConsultasAnaliticas consultas, CancellationToken ct) =>
            ConFiltros(r.Query, filtro => consultas.FiltrosAsync(filtro, ct)));
        grupo.MapGet("/productos", (HttpRequest r, IConsultasAnaliticas consultas, CancellationToken ct) =>
            ProductosAsync(r.Query, consultas, ct));
        grupo.MapGet("/opiniones", (HttpRequest r, IConsultasAnaliticas consultas, CancellationToken ct) =>
            OpinionesAsync(r.Query, consultas, ct));
    }

    private static async Task<IResult> ConFiltros<T>(IQueryCollection query, Func<FiltroAnalitico, Task<T>> consultar)
    {
        var errores = RevisarParametros(query);
        var filtro = LeerFiltro(query, errores);
        return errores.Count == 0 ? Results.Ok(await consultar(filtro)) : Results.ValidationProblem(errores);
    }

    private static async Task<IResult> OpinionesAsync(
        IQueryCollection query, IConsultasAnaliticas consultas, CancellationToken cancellationToken)
    {
        var errores = RevisarParametros(query, "pagina", "tamanoPagina");
        var filtro = LeerFiltro(query, errores);
        var pagina = LeerPagina(query, errores);
        return errores.Count == 0 ? Results.Ok(await consultas.OpinionesAsync(filtro, pagina, cancellationToken))
            : Results.ValidationProblem(errores);
    }

    private static async Task<IResult> ProductosAsync(
        IQueryCollection query, IConsultasAnaliticas consultas, CancellationToken cancellationToken)
    {
        var errores = RevisarParametros(query, "pagina", "tamanoPagina", "orden", "direccion");
        var filtro = LeerFiltro(query, errores);
        var pagina = LeerPagina(query, errores);
        var orden = query["orden"].ToString().ToLowerInvariant() switch
        {
            "opiniones" => OrdenProducto.Opiniones,
            "puntuacion" => OrdenProducto.Puntuacion,
            "satisfaccion" => OrdenProducto.Satisfaccion,
            "positividad" => OrdenProducto.Positividad,
            "producto" => OrdenProducto.Producto,
            _ => (OrdenProducto?)null
        };
        if (orden is null && query.ContainsKey("orden"))
            errores["orden"] = ["Usa opiniones, puntuacion, satisfaccion, positividad o producto."];

        var direccion = query["direccion"].ToString().ToLowerInvariant();
        if (direccion is not ("asc" or "desc") && query.ContainsKey("direccion"))
            errores["direccion"] = ["Usa asc o desc."];

        return errores.Count == 0
            ? Results.Ok(await consultas.ProductosAsync(filtro, pagina, orden ?? OrdenProducto.Opiniones,
                direccion != "asc", cancellationToken))
            : Results.ValidationProblem(errores);
    }

    private static Dictionary<string, string[]> RevisarParametros(IQueryCollection query, params string[] adicionales)
    {
        var permitidos = Filtros.Concat(adicionales).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var errores = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (nombre, valores) in query)
        {
            if (!permitidos.Contains(nombre))
                errores[nombre] = ["Parametro no admitido."];
            else if (valores.Count != 1)
                errores[nombre] = ["Indica un solo valor por parametro."];
        }
        return errores;
    }

    private static FiltroAnalitico LeerFiltro(IQueryCollection query, Dictionary<string, string[]> errores)
    {
        var inicial = Fecha("fechaInicial");
        var final = Fecha("fechaFinal");
        if (inicial > final)
            errores["fechaFinal"] = ["Debe ser igual o posterior a fechaInicial."];

        var fuente = Entero(query, errores, "fuenteKey");
        var producto = Entero(query, errores, "productoKey");
        var clasificacion = Entero(query, errores, "clasificacionKey");
        bool? sinClasificar = null;
        if (query.TryGetValue("sinClasificar", out var valor))
        {
            if (bool.TryParse(valor.ToString(), out var parsed))
                sinClasificar = parsed;
            else
                errores["sinClasificar"] = ["Usa true o false."];
        }
        if (sinClasificar == true && clasificacion.HasValue)
            errores["sinClasificar"] = ["Usa sinClasificar=true o clasificacionKey por separado."];

        return new FiltroAnalitico(inicial, final, fuente, producto, clasificacion, sinClasificar);

        DateOnly? Fecha(string nombre)
        {
            if (!query.TryGetValue(nombre, out var texto))
                return null;
            if (DateOnly.TryParseExact(texto.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var fecha))
                return fecha;

            errores[nombre] = ["Usa una fecha valida con formato AAAA-MM-DD."];
            return null;
        }
    }

    private static PaginacionAnalitica LeerPagina(IQueryCollection query, Dictionary<string, string[]> errores) =>
        new(Entero(query, errores, "pagina") ?? 1, Entero(query, errores, "tamanoPagina", MaximoPagina) ?? 20);

    private static int? Entero(IQueryCollection query, Dictionary<string, string[]> errores,
        string nombre, int maximo = int.MaxValue)
    {
        if (!query.TryGetValue(nombre, out var valor))
            return null;
        if (int.TryParse(valor.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var numero) &&
            numero > 0 && numero <= maximo)
            return numero;

        errores[nombre] = [$"Usa un numero entero entre 1 y {maximo}."];
        return null;
    }
}

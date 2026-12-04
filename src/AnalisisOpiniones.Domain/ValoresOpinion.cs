using System.Globalization;

namespace AnalisisOpiniones.Domain;

public static class ValoresOpinion
{
    public static string? NormalizarId(string? valor)
    {
        var id = valor?.Trim().ToUpperInvariant();
        return id is { Length: > 0 and <= 100 } ? id : null;
    }

    public static bool IntentarFecha(string? valor, out DateOnly fecha) =>
        DateOnly.TryParseExact(valor?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out fecha);
}

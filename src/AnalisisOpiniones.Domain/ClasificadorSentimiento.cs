using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AnalisisOpiniones.Domain;

public static partial class ClasificadorSentimiento
{
    private static readonly HashSet<string> Positivas =
    [
        "excelente", "perfecto", "perfecta", "recomendable", "recomiendo", "encanta",
        "superior", "contento", "contenta", "satisfecho", "satisfecha", "genial", "bueno", "buena", "funciona"
    ];

    private static readonly HashSet<string> Negativas =
    [
        "pesimo", "pesima", "malo", "mala", "insatisfecho", "insatisfecha", "decepcionado", "decepcionada",
        "danado", "danada", "tardio", "tardia", "rompio", "defectuoso", "defectuosa", "inutil"
    ];

    private static readonly (string[] Palabras, int Voto)[] Expresiones =
    [
        (["no", "volveria", "a", "comprar"], -1),
        (["no", "cumple"], -1),
        (["funciona", "mal"], -1),
        (["me", "gusto"], 1),
        (["gran", "relacion", "calidad", "precio"], 1),
        (["cumple", "su", "funcion"], 0),
        (["sin", "comentarios", "adicionales"], 0),
        (["nada", "excepcional"], 0),
        (["sin", "mayor", "novedad"], 0),
        (["es", "lo", "que", "esperaba"], 0),
        (["satisface", "lo", "basico"], 0),
        (["entrega", "correcta"], 0)
    ];

    public static string? ReconocerOriginal(string? valor) => Normalizar(valor?.Trim()) switch
    {
        "positiva" => "Positiva",
        "negativa" => "Negativa",
        "neutra" => "Neutra",
        _ => null
    };

    public static string? Clasificar(string? comentario)
    {
        if (string.IsNullOrWhiteSpace(comentario))
            return null;

        var tokens = PalabrasYLimites().Matches(Normalizar(comentario)).Select(m => m.Value).ToArray();
        var positivo = false;
        var negativo = false;
        var neutro = false;
        var ambiguo = false;
        var negacionHasta = -1;
        for (var i = 0; i < tokens.Length; i++)
        {
            var palabra = tokens[i];
            if (palabra is "." or "," or ";" or ":" or "!" or "?" or "pero" or "aunque" or "sino" or "y")
            {
                negacionHasta = -1;
                continue;
            }

            var voto = ObtenerVoto(tokens, ref i);
            if (voto is not null)
            {
                if (i <= negacionHasta)
                {
                    negativo |= voto == 1;
                    ambiguo |= voto != 1;
                }
                else
                {
                    positivo |= voto == 1;
                    negativo |= voto == -1;
                    neutro |= voto == 0;
                }
                continue;
            }

            if (palabra is "no" or "nunca" or "jamas" or "sin" or "ni")
            {
                if (palabra == "no" && i + 1 < tokens.Length && tokens[i + 1] is "solo" or "solamente")
                    continue;
                negacionHasta = i + 4;
            }
        }

        if (ambiguo || (positivo && negativo))
            return null;
        return positivo ? "Positiva" : negativo ? "Negativa" : neutro ? "Neutra" : null;
    }

    private static int? ObtenerVoto(string[] tokens, ref int indice)
    {
        foreach (var (palabras, voto) in Expresiones)
        {
            if (tokens.AsSpan(indice).StartsWith(palabras))
            {
                indice += palabras.Length - 1;
                return voto;
            }
        }

        var palabra = tokens[indice];
        if (Positivas.Contains(palabra))
            return 1;
        if (Negativas.Contains(palabra))
            return -1;
        return palabra == "ok" ? 0 : null;
    }

    private static string Normalizar(string? texto)
    {
        var normalizado = new StringBuilder();
        foreach (var caracter in (texto ?? "").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(caracter) != UnicodeCategory.NonSpacingMark)
                normalizado.Append(char.ToLowerInvariant(caracter));
        }

        return normalizado.ToString();
    }

    [GeneratedRegex(@"[\p{L}]+|[.,;:!?]")]
    private static partial Regex PalabrasYLimites();
}

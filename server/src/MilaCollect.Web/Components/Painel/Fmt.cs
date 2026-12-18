using System.Globalization;
using MilaCollect.Models;

namespace MilaCollect.Web.Components.Painel;

/// <summary>Números do painel em pt-BR (e valores para CSS com ponto decimal).</summary>
public static class Fmt
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    public static string Css(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Pct(double v) => v.ToString("0.#", PtBr) + "%";

    public static string Num(double? v) => v is double d ? Question.FormatNumber(Math.Round(d, 2)) : "—";

    public static string Inteiro(int v) => v.ToString("N0", PtBr);

    /// <summary>"3 de 10 responderam", ou só "10 responderam" quando todos viram a pergunta.</summary>
    public static string Respondidas(int respondidas, int exibidas) =>
        respondidas == exibidas ? $"{Inteiro(respondidas)} {(respondidas == 1 ? "resposta" : "respostas")}"
            : $"{Inteiro(respondidas)} de {Inteiro(exibidas)} responderam";

    public static string Duracao(int segundos) => MediaValue.Duration(segundos);
}

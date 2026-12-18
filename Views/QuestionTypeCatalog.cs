using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using IconSet = MilaCollect.Resources.Styles.Icons;

namespace MilaCollect.Views;

/// <summary>Tipos de pergunta oferecidos no editor: rótulo, grupo, ícone e descrição curta.</summary>
public static class QuestionTypeCatalog
{
    public record Entry(QuestionType Type, string Group, string Description, Func<Geometry> Icon);

    public static readonly IReadOnlyList<Entry> All = new List<Entry>
    {
        new(QuestionType.Text, "Texto", "Uma linha: nome, e-mail, telefone…", () => IconSet.ShortText),
        new(QuestionType.Paragraph, "Texto", "Resposta longa, em várias linhas", () => IconSet.Paragraph),

        new(QuestionType.Consent, "Consentimento", "Termo longo, \"Ler o termo completo\" e \"Li e concordo\"", () => IconSet.VerifiedUser),

        new(QuestionType.SingleChoice, "Escolha", "Uma opção entre várias", () => IconSet.RadioChecked),
        new(QuestionType.MultiChoice, "Escolha", "Marcar uma ou mais opções", () => IconSet.CheckBox),
        new(QuestionType.Dropdown, "Escolha", "Uma opção, escolhida numa lista", () => IconSet.Dropdown),
        new(QuestionType.YesNo, "Escolha", "Dois botões: Sim e Não", () => IconSet.Toggle),

        new(QuestionType.Likert, "Escala", "Pontos de 0 ou 1 até N, com rótulos nas pontas", () => IconSet.LinearScale),
        new(QuestionType.Rating, "Escala", "Estrelas, corações ou joinhas (3 a 10)", () => IconSet.Star),

        new(QuestionType.ChoiceGrid, "Grade", "Linhas com uma opção cada (mesmas colunas)", () => IconSet.Grid),
        new(QuestionType.CheckboxGrid, "Grade", "Linhas com uma ou mais opções cada", () => IconSet.Grid),

        new(QuestionType.Date, "Data e hora", "Dia, mês e ano", () => IconSet.Event),
        new(QuestionType.Time, "Data e hora", "Hora e minuto", () => IconSet.Schedule),

        new(QuestionType.Number, "Campo", "Valor numérico, com unidade e limites", () => IconSet.Number),

        new(QuestionType.Photo, "Mídia e localização", "Foto pela câmera (uma ou várias)", () => IconSet.Camera),
        new(QuestionType.Location, "Mídia e localização", "Coordenadas GPS, sem internet", () => IconSet.MyLocation),
        new(QuestionType.Audio, "Mídia e localização", "Gravação de voz pelo microfone", () => IconSet.Mic),
    };

    public static Entry? Find(QuestionType type) => All.FirstOrDefault(e => e.Type == type);

    public static Geometry IconFor(QuestionType type) => Find(type)?.Icon() ?? IconSet.ShortText;

    /// <summary>Folha com os tipos agrupados; devolve o tipo escolhido ou null.</summary>
    public static async Task<QuestionType?> ChooseAsync(QuestionType current)
    {
        var options = All.Select(e => new SheetOption(e.Type.ToString(), Question.TypeLabel(e.Type), e.Icon(), e.Description)
        {
            Group = e.Group,
            Selected = e.Type == current
        });
        var key = await Sheets.ChooseAsync("Tipo de resposta", options);
        return key != null && Enum.TryParse<QuestionType>(key, out var t) ? t : null;
    }
}

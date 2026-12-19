using System.Text.RegularExpressions;
using MilaCollect.Models;

namespace MilaCollect.Services;

public static partial class FormValidator
{
    [GeneratedRegex("^[a-z0-9_]+$")]
    private static partial Regex CodeRegex();

    public static bool IsValidCode(string? code) => !string.IsNullOrEmpty(code) && CodeRegex().IsMatch(code);

    /// <summary>Tamanho máximo do título (com espaços). Vale ao editar e publicar; pesquisas antigas com título
    /// maior continuam abrindo e sendo aplicadas, por isso não entra em <see cref="Validate"/>.</summary>
    public const int MaxTitleLength = 110;

    /// <summary>Motivo para não salvar/publicar por causa do título, ou null.</summary>
    public static string? TitleProblem(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "Dê um título à pesquisa."
        : title.Trim().Length > MaxTitleLength ? $"O título tem {title.Trim().Length} caracteres; o máximo é {MaxTitleLength}. Encurte o título."
        : null;

    /// <summary>Problemas que impedem aplicar a pesquisa. Lista vazia = pronta.</summary>
    public static List<string> Validate(FormDefinition form, Dictionary<Question, int>? perQuestion = null)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(form.Title))
            problems.Add("A pesquisa precisa de um título.");

        var questions = form.AllQuestions().ToList();
        if (questions.Count == 0)
        {
            problems.Add("Adicione pelo menos uma pergunta.");
            return problems;
        }

        var seen = new HashSet<string>();
        var earlier = new Dictionary<string, Question>();
        int n = 0;
        foreach (var q in questions)
        {
            n++;
            int before = problems.Count;
            var name = string.IsNullOrWhiteSpace(q.Id) ? $"Pergunta {n}" : q.Id;

            if (string.IsNullOrWhiteSpace(q.Text))
                problems.Add($"{name}: falta o texto da pergunta.");

            if (!IsValidCode(q.Id))
                problems.Add($"{name}: o código da variável deve ter só letras minúsculas, números e _.");
            else if (!seen.Add(q.Id))
                problems.Add($"{name}: código repetido em outra pergunta.");
            if (q.HasOther && IsValidCode(q.OtherKey) && !seen.Add(q.OtherKey))
                problems.Add($"{name}: a coluna do \"Outro\" ({q.OtherKey}) repete o código de outra pergunta.");

            if (q.HasOptions)
            {
                if (q.ChoiceOptions().Count < 2)
                    problems.Add(q.IsGrid ? $"{name}: a grade precisa de pelo menos 2 colunas." : $"{name}: perguntas de escolha precisam de pelo menos 2 opções.");
                if (q.HasOther && q.Options.Any(o => o.Value == q.EffectiveOtherValue))
                    problems.Add($"{name}: o código \"{q.EffectiveOtherValue}\" é usado por uma opção e pelo \"Outro\".");
                if (q.HasOther && !IsValidCode(q.OtherKey))
                    problems.Add($"{name}: o código da coluna do \"Outro\" é inválido.");
                if (q.Options.Any(o => string.IsNullOrWhiteSpace(o.Label)))
                    problems.Add($"{name}: há opção sem texto.");
                if (q.Options.Any(o => !IsValidCode(o.Value)))
                    problems.Add($"{name}: há opção com código inválido.");
                if (q.Options.Select(o => o.Value).Distinct().Count() != q.Options.Count)
                    problems.Add($"{name}: há opções com o mesmo código.");
            }

            if (q.IsChainedList)
            {
                if (!earlier.TryGetValue(q.ListParentId!, out var parentQ) || parentQ.Type != QuestionType.Dropdown)
                    problems.Add($"{name}: a lista deve depender de uma lista suspensa anterior.");
                else
                {
                    var parentValues = parentQ.Options.Select(o => o.Value).ToHashSet();
                    var orphans = q.Options.Count(o => string.IsNullOrEmpty(o.Parent) || !parentValues.Contains(o.Parent));
                    if (orphans > 0)
                        problems.Add($"{name}: {orphans} opção(ões) sem item correspondente na lista mãe ({parentQ.Id}).");
                }
            }

            if (q.Type == QuestionType.Consent && string.IsNullOrWhiteSpace(q.ConsentText))
                problems.Add($"{name}: falta o texto do termo de consentimento.");

            if (q.IsGrid)
            {
                var rows = q.GridRows();
                if (rows.Count < 1) problems.Add($"{name}: a grade precisa de pelo menos 1 linha.");
                if (rows.Any(o => string.IsNullOrWhiteSpace(o.Label))) problems.Add($"{name}: há linha sem texto.");
                if (rows.Any(o => !IsValidCode(o.Value))) problems.Add($"{name}: há linha com código inválido.");
                if (rows.Select(o => o.Value).Distinct().Count() != rows.Count) problems.Add($"{name}: há linhas com o mesmo código.");
            }

            if (q.Validation is { } v)
            {
                if (v.Min is double a && v.Max is double b && a > b) problems.Add($"{name}: o mínimo é maior que o máximo.");
                if (v.MinSelected is int c && v.MaxSelected is int d && c > d) problems.Add($"{name}: o mínimo de marcadas é maior que o máximo.");
                if (Question.ParseIsoDate(v.MinDate) is DateTime e && Question.ParseIsoDate(v.MaxDate) is DateTime f && e > f)
                    problems.Add($"{name}: a data mínima é depois da máxima.");
            }

            if (!string.IsNullOrEmpty(q.DependsOnQuestionId))
            {
                if (!earlier.TryGetValue(q.DependsOnQuestionId, out var source))
                    problems.Add($"{name}: a condição \"Mostrar apenas se\" deve usar uma pergunta anterior.");
                else
                {
                    var value = q.DependsOnEquals ?? q.DependsOnNotEquals;
                    var allowed = source.ValueOptions();
                    if (value != null && allowed.Count > 0 && allowed.All(o => o.Value != value))
                        problems.Add($"{name}: o valor da condição não existe mais em {source.Id}.");
                }
            }

            if (perQuestion != null && problems.Count > before) perQuestion[q] = problems.Count - before;
            if (!string.IsNullOrEmpty(q.Id)) earlier[q.Id] = q;
        }

        return problems;
    }

    /// <summary>
    /// Mudanças que alteram a estrutura dos dados já coletados (decisão 2):
    /// pergunta excluída ou com código trocado, tipo trocado, opção alterada ou excluída.
    /// Mudanças de texto, novas perguntas e novas opções são livres.
    /// </summary>
    public static List<string> StructuralChanges(FormDefinition before, FormDefinition after)
    {
        var changes = new List<string>();
        var newQuestions = after.AllQuestions().GroupBy(q => q.Id).ToDictionary(g => g.Key, g => g.First());

        foreach (var old in before.AllQuestions())
        {
            if (!newQuestions.TryGetValue(old.Id, out var current))
            {
                changes.Add($"Pergunta {old.Id} excluída ou com código alterado");
                continue;
            }
            if (current.Type != old.Type)
            {
                changes.Add($"Tipo de {old.Id} alterado");
                continue;
            }
            if (old.HasOptions)
            {
                var newValues = current.ChoiceOptions().Select(o => o.Value).ToHashSet();
                if (old.ChoiceOptions().Any(o => !newValues.Contains(o.Value)))
                    changes.Add($"Opções de {old.Id} alteradas ou excluídas");
                if (old.HasOther && current.HasOther && old.OtherKey != current.OtherKey)
                    changes.Add($"Coluna do \"Outro\" de {old.Id} alterada");
            }
            if (old.Type == QuestionType.Likert && (old.EffectiveLikertPoints != current.EffectiveLikertPoints
                                                    || old.EffectiveLikertStart != current.EffectiveLikertStart))
                changes.Add($"Escala de {old.Id} alterada");
            if (old.Type == QuestionType.Rating && old.EffectiveRatingMax != current.EffectiveRatingMax)
                changes.Add($"Classificação de {old.Id} alterada");
            if (old.IsGrid)
            {
                var newRows = current.GridRows().Select(o => o.Value).ToHashSet();
                if (old.GridRows().Any(o => !newRows.Contains(o.Value)))
                    changes.Add($"Linhas da grade {old.Id} alteradas ou excluídas");
            }
        }
        return changes;
    }
}

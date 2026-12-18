using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MilaCollect.Models;

// Novos tipos sempre no FIM do enum: os valores numéricos antigos não podem mudar.
public enum QuestionType
{
    SingleChoice,
    MultiChoice,
    Text,
    Number,
    Likert,
    Date,          // valor yyyy-MM-dd
    YesNo,         // valores "sim" / "nao"
    Paragraph,     // texto longo
    Dropdown,      // escolha única em lista
    Time,          // valor HH:mm
    Rating,        // classificação 1..RatingMax (estrelas, corações ou joinhas)
    ChoiceGrid,    // grade de múltipla escolha: valor "linha=coluna;linha2=coluna"
    CheckboxGrid,  // grade de caixas de seleção: valor "linha=col1,col2;linha2=col3"
    Photo,         // fotos (arquivos em media/)
    Audio,         // gravação de áudio
    Location,      // coordenadas GPS
    Consent        // termo de consentimento: "sim" / "nao" (+ data/hora em {id}__em)
}

public class QuestionOption
{
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";

    /// <summary>Lista encadeada: código da opção da lista mãe a que este item pertence (ex.: município → UF).</summary>
    public string? Parent { get; set; }
}

/// <summary>Regras de resposta (como a "Validação de resposta" do Google Forms). Campos vazios = sem regra.</summary>
public class QuestionValidation
{
    public const string FormatEmail = "email";
    public const string FormatPhone = "telefone";

    /// <summary>Resposta curta: "email" ou "telefone".</summary>
    public string? TextFormat { get; set; }

    /// <summary>Resposta curta e parágrafo: máximo de caracteres.</summary>
    public int? MaxLength { get; set; }

    /// <summary>Número: limites.</summary>
    public double? Min { get; set; }
    public double? Max { get; set; }

    /// <summary>Número: casas decimais permitidas (0 = só inteiros; vazio = livre).</summary>
    public int? Decimals { get; set; }

    /// <summary>Caixas de seleção: quantas marcar.</summary>
    public int? MinSelected { get; set; }
    public int? MaxSelected { get; set; }

    /// <summary>Data: limites (yyyy-MM-dd).</summary>
    public string? MinDate { get; set; }
    public string? MaxDate { get; set; }

    [JsonIgnore]
    public bool IsEmpty => TextFormat is null && MaxLength is null && Min is null && Max is null && Decimals is null
                           && MinSelected is null && MaxSelected is null && MinDate is null && MaxDate is null;
}

public partial class Question
{
    public const int DefaultLikertPoints = 5;
    public const string DefaultLikertMinLabel = "Discordo totalmente";
    public const string DefaultLikertMaxLabel = "Concordo totalmente";
    public const int DefaultRatingMax = 5;
    public const string RatingStar = "estrela";
    public const string RatingHeart = "coracao";
    public const string RatingThumb = "joinha";

    private static readonly CultureInfo PtBr = new("pt-BR");

    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public QuestionType Type { get; set; }
    public bool Required { get; set; }

    /// <summary>Opções (escolha, lista suspensa) ou colunas (grades).</summary>
    public List<QuestionOption> Options { get; set; } = new();

    /// <summary>Linhas das grades.</summary>
    public List<QuestionOption>? Rows { get; set; }

    public string? Note { get; set; }

    // Escala linear configurável (null = padrão): de LikertStart (0 ou 1) até LikertPoints.
    public int? LikertPoints { get; set; }
    public int? LikertStart { get; set; }
    public string? LikertMinLabel { get; set; }
    public string? LikertMaxLabel { get; set; }

    // Classificação.
    public int? RatingMax { get; set; }
    public string? RatingIcon { get; set; }

    /// <summary>Unidade mostrada ao lado do número (ex.: kg, ha, anos).</summary>
    public string? Unit { get; set; }

    public QuestionValidation? Validation { get; set; }

    // ----- Mídia e localização (Fase 4) -----

    /// <summary>Foto: permite escolher da galeria além da câmera.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowGallery { get; set; }

    /// <summary>Foto: quantas fotos no máximo (padrão 1).</summary>
    public int? MaxPhotos { get; set; }

    /// <summary>Localização: precisão desejada em metros (null = aceita qualquer).</summary>
    public int? DesiredAccuracyMeters { get; set; }

    /// <summary>Áudio (tipo ou gravação da resposta): duração máxima em minutos (padrão 5).</summary>
    public int? MaxAudioMinutes { get; set; }

    /// <summary>Qualquer pergunta: botão "Gravar áudio da resposta" (arquivo próprio, chave AudioKey).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecordAudio { get; set; }

    public const int DefaultMaxAudioMinutes = 5;

    // ----- Lista suspensa encadeada (ex.: Estado → Município) -----

    /// <summary>Lista suspensa que depende de outra lista suspensa anterior: só mostra as opções cujo Parent = resposta dela.</summary>
    public string? ListParentId { get; set; }

    [JsonIgnore] public bool IsChainedList => Type == QuestionType.Dropdown && !string.IsNullOrEmpty(ListParentId);

    /// <summary>A partir de quantas opções a lista suspensa ganha o campo "Pesquisar".</summary>
    public const int SearchThreshold = 15;

    /// <summary>Opções da lista suspensa conforme a resposta da lista mãe (todas, se não for encadeada).</summary>
    public List<QuestionOption> OptionsFor(IReadOnlyDictionary<string, string> answers)
    {
        if (!IsChainedList) return Options;
        answers.TryGetValue(ListParentId!, out var parent);
        if (string.IsNullOrEmpty(parent)) return new();
        return Options.Where(o => o.Parent == parent).ToList();
    }

    // ----- Termo de consentimento -----

    /// <summary>Texto completo do termo (formatação simples: # títulos, **negrito**, - listas).</summary>
    public string? ConsentText { get; set; }

    /// <summary>O marcador "Li e concordo" só libera depois de rolar o termo até o fim.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireFullRead { get; set; }

    /// <summary>Se não concordar: null/"encerrar" = encerra a entrevista (resposta "Recusou participar"); "continuar".</summary>
    public string? ConsentRefusal { get; set; }

    public const string RefusalContinue = "continuar";

    [JsonIgnore] public bool ContinueOnRefusal => ConsentRefusal == RefusalContinue;

    /// <summary>Chave da data/hora do aceite ou recusa (coluna {id}_em).</summary>
    [JsonIgnore] public string ConsentAtKey => $"{Id}__em";

    [JsonIgnore] public int EffectiveMaxPhotos => Math.Clamp(MaxPhotos ?? 1, 1, 10);
    [JsonIgnore] public int EffectiveMaxAudioMinutes => Math.Clamp(MaxAudioMinutes ?? DefaultMaxAudioMinutes, 1, 180);

    /// <summary>Chave da gravação de áudio da resposta (coluna {id}_audio).</summary>
    [JsonIgnore] public string AudioKey => $"{Id}__audio";

    /// <summary>A pergunta pode ter "Gravar áudio da resposta"? (não nos tipos de mídia).</summary>
    [JsonIgnore] public bool SupportsAnswerAudio => !IsCapture;

    [JsonIgnore] public bool HasAnswerAudio => RecordAudio && SupportsAnswerAudio;

    // Lógica de pulo: só mostra esta pergunta se DependsOnQuestionId tiver resposta e
    // - for igual a DependsOnEquals (quando informado), e/ou
    // - for diferente de DependsOnNotEquals (quando informado).
    // Em múltipla escolha, "igual" significa "marcou a opção".
    public string? DependsOnQuestionId { get; set; }
    public string? DependsOnEquals { get; set; }
    public string? DependsOnNotEquals { get; set; }

    /// <summary>Subitem de outra pergunta (ex.: "Outros, especificar"): não recebe número.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsFollowUp { get; set; }

    // ----- Opção "Outro" (escolha única ou caixas de seleção), como no Google Forms -----
    // Quem marca "Outro" digita o texto, gravado na resposta com a chave OtherKey (coluna própria na exportação).

    public const string DefaultOtherValue = "outro";
    public const string DefaultOtherLabel = "Outro";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowOther { get; set; }

    /// <summary>Rótulo da opção (padrão "Outro").</summary>
    public string? OtherLabel { get; set; }

    /// <summary>Código gravado quando marca "Outro" (padrão "outro").</summary>
    public string? OtherValue { get; set; }

    /// <summary>Chave/coluna do texto digitado em "Outro" (padrão {id}_outro).</summary>
    public string? OtherCode { get; set; }

    [JsonIgnore] public bool SupportsOther => Type is QuestionType.SingleChoice or QuestionType.MultiChoice;
    [JsonIgnore] public bool HasOther => AllowOther && SupportsOther;
    [JsonIgnore] public string EffectiveOtherLabel => string.IsNullOrWhiteSpace(OtherLabel) ? DefaultOtherLabel : OtherLabel!;
    [JsonIgnore] public string EffectiveOtherValue => string.IsNullOrWhiteSpace(OtherValue) ? DefaultOtherValue : OtherValue!;
    [JsonIgnore] public string OtherKey => string.IsNullOrWhiteSpace(OtherCode) ? $"{Id}_outro" : OtherCode!;

    /// <summary>Opções que aparecem para o entrevistador, incluindo "Outro" no fim.</summary>
    public List<QuestionOption> ChoiceOptions()
    {
        if (!HasOther) return Options;
        var list = new List<QuestionOption>(Options) { new() { Value = EffectiveOtherValue, Label = EffectiveOtherLabel } };
        return list;
    }

    [JsonIgnore] public int EffectiveLikertStart => LikertStart == 0 ? 0 : 1;
    [JsonIgnore] public int EffectiveLikertPoints => Math.Clamp(LikertPoints ?? DefaultLikertPoints, 2, 11);
    [JsonIgnore] public string EffectiveLikertMinLabel => string.IsNullOrWhiteSpace(LikertMinLabel) ? DefaultLikertMinLabel : LikertMinLabel!;
    [JsonIgnore] public string EffectiveLikertMaxLabel => string.IsNullOrWhiteSpace(LikertMaxLabel) ? DefaultLikertMaxLabel : LikertMaxLabel!;

    [JsonIgnore] public int EffectiveRatingMax => Math.Clamp(RatingMax ?? DefaultRatingMax, 3, 10);
    [JsonIgnore] public string EffectiveRatingIcon => RatingIcon is RatingHeart or RatingThumb ? RatingIcon : RatingStar;

    /// <summary>Nome do ícone da classificação no plural, para textos ("estrelas", "corações", "joinhas").</summary>
    [JsonIgnore] public string RatingIconPlural => EffectiveRatingIcon switch { RatingHeart => "corações", RatingThumb => "joinhas", _ => "estrelas" };

    /// <summary>Tipos com lista de opções no editor (nas grades, são as colunas).</summary>
    [JsonIgnore] public bool HasOptions => Type is QuestionType.SingleChoice or QuestionType.MultiChoice or QuestionType.Dropdown
                                                   or QuestionType.ChoiceGrid or QuestionType.CheckboxGrid;

    [JsonIgnore] public bool IsGrid => Type is QuestionType.ChoiceGrid or QuestionType.CheckboxGrid;

    /// <summary>Tipos de mídia/sensor (Fase 4): não servem de condição.</summary>
    [JsonIgnore] public bool IsCapture => Type is QuestionType.Photo or QuestionType.Audio or QuestionType.Location;

    /// <summary>Pode ser usada em "Mostrar apenas se…" de outra pergunta.</summary>
    [JsonIgnore] public bool CanBeConditionSource => !IsGrid && !IsCapture;

    /// <summary>Linhas da grade (nunca nulo).</summary>
    public List<QuestionOption> GridRows() => Rows ?? new();

    /// <summary>Valores possíveis da resposta (opções, Sim/Não, pontos da escala). Vazio para texto, número e data.</summary>
    public List<QuestionOption> ValueOptions()
    {
        switch (Type)
        {
            case QuestionType.SingleChoice:
            case QuestionType.MultiChoice:
                return ChoiceOptions();
            case QuestionType.Dropdown:
                return Options;
            case QuestionType.YesNo:
                return new() { new() { Value = "sim", Label = "Sim" }, new() { Value = "nao", Label = "Não" } };
            case QuestionType.Consent:
                return new() { new() { Value = "sim", Label = "Concordou" }, new() { Value = "nao", Label = "Não concordou" } };
            case QuestionType.Likert:
            {
                int start = EffectiveLikertStart, n = EffectiveLikertPoints;
                return Enumerable.Range(start, n - start + 1).Select(i => new QuestionOption
                {
                    Value = i.ToString(),
                    Label = i == start ? $"{i} ({EffectiveLikertMinLabel})" : i == n ? $"{n} ({EffectiveLikertMaxLabel})" : i.ToString()
                }).ToList();
            }
            case QuestionType.Rating:
                return Enumerable.Range(1, EffectiveRatingMax)
                    .Select(i => new QuestionOption { Value = i.ToString(), Label = i.ToString() }).ToList();
            default:
                return new();
        }
    }

    /// <summary>Converte um valor gravado no rótulo correspondente (para exibição e exportação).</summary>
    public string LabelFor(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        switch (Type)
        {
            case QuestionType.SingleChoice:
            case QuestionType.YesNo:
            case QuestionType.Consent:
            case QuestionType.Dropdown:
                return ValueOptions().FirstOrDefault(o => o.Value == value)?.Label ?? value;
            case QuestionType.MultiChoice:
                return string.Join("; ", value.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => ChoiceOptions().FirstOrDefault(o => o.Value == v)?.Label ?? v));
            case QuestionType.Date:
                return DateTime.TryParseExact(value, "yyyy-MM-dd", null, DateTimeStyles.None, out var d)
                    ? d.ToString("dd/MM/yyyy") : value;
            case QuestionType.Number:
                return string.IsNullOrWhiteSpace(Unit) ? value : $"{value} {Unit}";
            case QuestionType.Photo:
            {
                var n = MediaValue.Photos(value).Count;
                return n == 1 ? "1 foto" : $"{n} fotos";
            }
            case QuestionType.Audio:
                return MediaValue.ParseAudio(value) is { } a ? $"áudio de {MediaValue.Duration(a.Seconds)}" : value;
            case QuestionType.Location:
                return MediaValue.ParseLocation(value) is { } l ? l.Display : value;
            case QuestionType.ChoiceGrid:
            case QuestionType.CheckboxGrid:
            {
                var grid = ParseGrid(value);
                return string.Join("; ", GridRows().Where(r => grid.ContainsKey(r.Value)).Select(r =>
                    $"{r.Label}: " + string.Join(", ", grid[r.Value].Select(c => ColumnLabel(c)))));
            }
            default:
                return value;
        }
    }

    public string ColumnLabel(string value) => Options.FirstOrDefault(o => o.Value == value)?.Label ?? value;

    // ===================== Grades =====================

    /// <summary>"linha=col1,col2;linha2=col3" → linha → colunas.</summary>
    public static Dictionary<string, List<string>> ParseGrid(string? value)
    {
        var map = new Dictionary<string, List<string>>();
        if (string.IsNullOrEmpty(value)) return map;
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var cols = part[(eq + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (cols.Count > 0) map[part[..eq]] = cols;
        }
        return map;
    }

    public string FormatGrid(Dictionary<string, List<string>> map) =>
        string.Join(";", GridRows().Where(r => map.TryGetValue(r.Value, out var c) && c.Count > 0)
            .Select(r => $"{r.Value}=" + string.Join(",", map[r.Value])));

    // ===================== Resposta: preenchida e válida =====================

    /// <summary>Conta como respondida? (grade obrigatória: todas as linhas).</summary>
    public bool IsAnswered(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (IsGrid)
        {
            var grid = ParseGrid(value);
            return GridRows().All(r => grid.ContainsKey(r.Value));
        }
        return true;
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();

    /// <summary>Lê número com vírgula ou ponto.</summary>
    public static bool TryParseNumber(string? text, out double number) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number);

    public static string FormatNumber(double n) => n.ToString("0.##########", PtBr);

    /// <summary>Motivo pelo qual a resposta não atende às regras, ou null se está ok (resposta vazia = ok).</summary>
    public string? ValidateAnswer(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = Validation;

        switch (Type)
        {
            case QuestionType.Text:
            case QuestionType.Paragraph:
                if (v?.MaxLength is int max && value.Length > max)
                    return $"Use no máximo {max} caracteres (agora: {value.Length}).";
                if (Type == QuestionType.Text && v?.TextFormat == QuestionValidation.FormatEmail && !EmailRegex().IsMatch(value.Trim()))
                    return "Digite um e-mail válido (ex.: nome@exemplo.com).";
                if (Type == QuestionType.Text && v?.TextFormat == QuestionValidation.FormatPhone)
                {
                    var digits = value.Count(char.IsDigit);
                    if (digits < 8 || digits > 13 || value.Any(ch => !char.IsDigit(ch) && " ()+-.".IndexOf(ch) < 0))
                        return "Digite um telefone válido, com DDD (ex.: 69 99999-9999).";
                }
                return null;

            case QuestionType.Number:
                if (!TryParseNumber(value, out var n)) return "Digite só números (ex.: 7,5).";
                if (v?.Decimals is int dec)
                {
                    var text = value.Trim().Replace('.', ',');
                    var comma = text.IndexOf(',');
                    var places = comma < 0 ? 0 : text.Length - comma - 1;
                    if (places > dec)
                        return dec == 0 ? "Use só números inteiros." : dec == 1 ? "Use no máximo 1 casa decimal." : $"Use no máximo {dec} casas decimais.";
                }
                if (v?.Min is double min && n < min) return $"O valor mínimo é {FormatNumber(min)}.";
                if (v?.Max is double mx && n > mx) return $"O valor máximo é {FormatNumber(mx)}.";
                return null;

            case QuestionType.MultiChoice:
            {
                var count = value.Split(';', StringSplitOptions.RemoveEmptyEntries).Length;
                if (v?.MinSelected is int mn && count < mn) return $"Marque pelo menos {mn} opções.";
                if (v?.MaxSelected is int mxs && count > mxs) return $"Marque no máximo {mxs} opções.";
                return null;
            }

            case QuestionType.Date:
                if (!DateTime.TryParseExact(value, "yyyy-MM-dd", null, DateTimeStyles.None, out var d)) return "Data inválida.";
                if (ParseIsoDate(v?.MinDate) is DateTime dmin && d < dmin) return $"A data deve ser a partir de {dmin:dd/MM/yyyy}.";
                if (ParseIsoDate(v?.MaxDate) is DateTime dmax && d > dmax) return $"A data deve ser até {dmax:dd/MM/yyyy}.";
                return null;

            default:
                return null;
        }
    }

    public static DateTime? ParseIsoDate(string? s) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd", null, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Resumo das regras, para o dicionário e o editor ("" se não há).</summary>
    public string RulesSummary()
    {
        var parts = new List<string>();
        var v = Validation;
        if (v != null)
        {
            if (v.TextFormat == QuestionValidation.FormatEmail) parts.Add("e-mail");
            if (v.TextFormat == QuestionValidation.FormatPhone) parts.Add("telefone");
            if (v.MaxLength is int ml) parts.Add($"máx. {ml} caracteres");
            if (v.Min is double min) parts.Add($"mín. {FormatNumber(min)}");
            if (v.Max is double max) parts.Add($"máx. {FormatNumber(max)}");
            if (v.Decimals is int dec) parts.Add(dec == 0 ? "só inteiros" : dec == 1 ? "até 1 casa decimal" : $"até {dec} casas decimais");
            if (v.MinSelected is int mns) parts.Add($"marcar no mínimo {mns}");
            if (v.MaxSelected is int mxs) parts.Add($"marcar no máximo {mxs}");
            if (ParseIsoDate(v.MinDate) is DateTime a) parts.Add($"a partir de {a:dd/MM/yyyy}");
            if (ParseIsoDate(v.MaxDate) is DateTime b) parts.Add($"até {b:dd/MM/yyyy}");
        }
        if (Type == QuestionType.Photo)
        {
            parts.Add(EffectiveMaxPhotos == 1 ? "1 foto" : $"até {EffectiveMaxPhotos} fotos");
            if (AllowGallery) parts.Add("aceita galeria");
        }
        if (Type == QuestionType.Location && DesiredAccuracyMeters is int acc) parts.Add($"precisão desejada: {acc} m");
        if (Type == QuestionType.Audio || HasAnswerAudio) parts.Add($"áudio de até {EffectiveMaxAudioMinutes} min");
        if (Type == QuestionType.Number && !string.IsNullOrWhiteSpace(Unit)) parts.Add($"unidade: {Unit}");
        if (Type == QuestionType.Consent)
        {
            if (RequireFullRead) parts.Add("leitura até o fim");
            parts.Add(ContinueOnRefusal ? "se não concordar, continua" : "se não concordar, encerra a entrevista");
        }
        if (IsChainedList) parts.Add($"lista encadeada: depende de {ListParentId}");
        return string.Join("; ", parts);
    }

    /// <summary>Diz se esta pergunta deve aparecer, dadas as respostas atuais.</summary>
    public bool IsVisible(IReadOnlyDictionary<string, string> answers)
    {
        if (string.IsNullOrEmpty(DependsOnQuestionId)) return true;
        answers.TryGetValue(DependsOnQuestionId, out var value);
        if (string.IsNullOrEmpty(value)) return false;

        var values = value.Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (DependsOnEquals != null && !values.Contains(DependsOnEquals)) return false;
        if (DependsOnNotEquals != null && (value == DependsOnNotEquals || values.Contains(DependsOnNotEquals))) return false;
        return true;
    }

    public static string TypeLabel(QuestionType type) => type switch
    {
        QuestionType.SingleChoice => "Múltipla escolha",
        QuestionType.MultiChoice => "Caixas de seleção",
        QuestionType.Text => "Resposta curta",
        QuestionType.Paragraph => "Parágrafo",
        QuestionType.Number => "Número",
        QuestionType.Likert => "Escala linear",
        QuestionType.Date => "Data",
        QuestionType.Time => "Horário",
        QuestionType.YesNo => "Sim/Não",
        QuestionType.Dropdown => "Lista suspensa",
        QuestionType.Rating => "Classificação",
        QuestionType.ChoiceGrid => "Grade de múltipla escolha",
        QuestionType.CheckboxGrid => "Grade de caixas de seleção",
        QuestionType.Photo => "Foto",
        QuestionType.Audio => "Áudio",
        QuestionType.Location => "Localização GPS",
        QuestionType.Consent => "Termo de consentimento",
        _ => type.ToString()
    };
}

public class FormBlock
{
    public string Title { get; set; } = "";
    public List<Question> Questions { get; set; } = new();
}

public class FormDefinition
{
    /// <summary>2 = tipos novos (parágrafo, lista, horário, classificação, grades), validações e "Outro" embutido.</summary>
    public const int CurrentSchemaVersion = 2;

    public string Id { get; set; } = "";
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public int Version { get; set; } = 1;
    public string? Author { get; set; }
    public DateTime? CreatedAt { get; set; }

    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<FormBlock> Blocks { get; set; } = new();

    /// <summary>Mostra "1.", "2."... antes de cada pergunta (contínuo na pesquisa; subitens ficam sem número).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowNumbers { get; set; }

    /// <summary>Registra a localização GPS no início de cada entrevista (colunas loc_entrevista_*).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecordLocation { get; set; }

    /// <summary>Permite gravar a entrevista inteira (coluna audio_entrevista).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecordInterviewAudio { get; set; }

    /// <summary>Duração máxima da gravação da entrevista, em minutos (padrão 60).</summary>
    public int? InterviewAudioMaxMinutes { get; set; }

    public const int DefaultInterviewAudioMaxMinutes = 60;
    [JsonIgnore] public int EffectiveInterviewAudioMaxMinutes => Math.Clamp(InterviewAudioMaxMinutes ?? DefaultInterviewAudioMaxMinutes, 5, 600);

    /// <summary>Chaves especiais nas respostas (começam com "_": não são perguntas).</summary>
    public const string InterviewLocationKey = "_loc_entrevista";
    public const string InterviewAudioKey = "_audio_entrevista";

    /// <summary>Alguma pergunta ou opção da pesquisa grava arquivos (fotos/áudios)?</summary>
    [JsonIgnore] public bool HasMediaFiles => RecordInterviewAudio
        || AllQuestions().Any(q => q.Type is QuestionType.Photo or QuestionType.Audio || q.HasAnswerAudio);
    /// <summary>Todas as perguntas, na ordem do questionário.</summary>
    public IEnumerable<Question> AllQuestions() => Blocks.SelectMany(b => b.Questions);

    /// <summary>Número de cada pergunta (id → nº), contando só as que não são subitens.</summary>
    public Dictionary<string, int> QuestionNumbers()
    {
        var map = new Dictionary<string, int>();
        int n = 0;
        foreach (var q in AllQuestions())
            if (!q.IsFollowUp) map[q.Id] = ++n;
        return map;
    }

    /// <summary>Texto da pergunta com o número na frente, quando a numeração está ligada.</summary>
    public string NumberedText(Question q, Dictionary<string, int>? numbers = null)
    {
        if (!ShowNumbers) return q.Text;
        numbers ??= QuestionNumbers();
        return numbers.TryGetValue(q.Id, out var n) ? $"{n}. {q.Text}" : q.Text;
    }

    public FormDefinition Clone() => FormJson.Clone(this);
}

/// <summary>Formatos de gravação das respostas de mídia e localização.</summary>
/// <remarks>
/// Foto: "r12_q3_1.jpg;r12_q3_2.jpg" (nomes dos arquivos em media/{idResposta}/).
/// Áudio: "r12_q7.m4a|83" (arquivo|segundos).
/// Localização: "-11.123456|-61.123456|8.5|2026-12-12T09:30:00" (lat|lon|precisão m|data, ponto decimal).
/// </remarks>
public static class MediaValue
{
    public record AudioValue(string File, int Seconds);

    public record LocationValue(double Latitude, double Longitude, double? Accuracy, DateTime CapturedAt)
    {
        public string Lat => Latitude.ToString("0.000000", CultureInfo.InvariantCulture);
        public string Lon => Longitude.ToString("0.000000", CultureInfo.InvariantCulture);
        public string AccuracyText => Accuracy is double a ? a.ToString("0.#", CultureInfo.InvariantCulture) : "";
        public string Display => $"{Lat}, {Lon}" + (Accuracy is double a ? $" (±{Math.Round(a)} m)" : "");
    }

    public static List<string> Photos(string? value) =>
        (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static string FormatPhotos(IEnumerable<string> files) => string.Join(";", files);

    public static AudioValue? ParseAudio(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split('|');
        int.TryParse(parts.ElementAtOrDefault(1), out var secs);
        return new AudioValue(parts[0], secs);
    }

    public static string FormatAudio(string file, int seconds) => $"{file}|{seconds}";

    public static LocationValue? ParseLocation(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var p = value.Split('|');
        if (p.Length < 2) return null;
        var inv = CultureInfo.InvariantCulture;
        if (!double.TryParse(p[0], NumberStyles.Float, inv, out var lat) || !double.TryParse(p[1], NumberStyles.Float, inv, out var lon)) return null;
        double? acc = double.TryParse(p.ElementAtOrDefault(2), NumberStyles.Float, inv, out var a) ? a : null;
        var at = DateTime.TryParse(p.ElementAtOrDefault(3), inv, DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
        return new LocationValue(lat, lon, acc, at);
    }

    public static string FormatLocation(double lat, double lon, double? accuracy, DateTime at) =>
        string.Join("|", lat.ToString("0.0000000", CultureInfo.InvariantCulture), lon.ToString("0.0000000", CultureInfo.InvariantCulture),
            accuracy?.ToString("0.#", CultureInfo.InvariantCulture) ?? "", at.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));

    /// <summary>83 → "1:23"; 3723 → "1:02:03".</summary>
    public static string Duration(int seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>Arquivos referenciados por um conjunto de respostas (para limpar sobras).</summary>
    public static HashSet<string> ReferencedFiles(FormDefinition? form, IReadOnlyDictionary<string, string> answers)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in answers)
        {
            if (string.IsNullOrWhiteSpace(kv.Value)) continue;
            var q = form?.AllQuestions().FirstOrDefault(x => x.Id == kv.Key);
            if (q?.Type == QuestionType.Photo) { foreach (var f in Photos(kv.Value)) set.Add(f); continue; }
            if (q?.Type == QuestionType.Audio || kv.Key.EndsWith("__audio") || kv.Key == FormDefinition.InterviewAudioKey)
            {
                if (ParseAudio(kv.Value) is { } a) set.Add(a.File);
                continue;
            }
            // Sem a definição (pesquisa removida/alterada): qualquer valor que pareça arquivo.
            foreach (var part in kv.Value.Split(';', '|'))
                if (part.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || part.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase))
                    set.Add(part.Trim());
        }
        return set;
    }
}

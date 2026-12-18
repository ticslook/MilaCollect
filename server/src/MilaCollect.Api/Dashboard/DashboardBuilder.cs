using System.Globalization;
using MilaCollect.Models;

namespace MilaCollect.Api.Dashboard;

/// <summary>Filtros do painel: período (datas no fuso das pesquisas), aparelho e versão do questionário.</summary>
public sealed record DashboardFilter(DateOnly? From = null, DateOnly? To = null, string? Device = null, int? Version = null)
{
    public bool IsEmpty => From is null && To is null && string.IsNullOrEmpty(Device) && Version is null;
}

/// <summary>Uma resposta já lida do banco, no formato que o painel precisa.</summary>
public sealed record DashboardRow(
    Guid Uid,
    DateTime CreatedAtUtc,
    string Device,
    string Interviewer,
    int Version,
    bool Refused,
    IReadOnlyDictionary<string, string> Answers);

/// <summary>Barra de um gráfico: rótulo, contagem e porcentagem (0–100) sobre o denominador do cartão.</summary>
public sealed record DashboardBar(string Label, int Count, double Percent);

public sealed record DashboardText(string Text, DateTime At);

public sealed record DashboardPoint(double Latitude, double Longitude);

public sealed record DashboardMedia(Guid Uid, string File, DateTime At, int Seconds = 0);

public sealed record DashboardGridRow(string Label, int Answered, List<DashboardBar> Cells);

public enum DashboardCardKind { Choice, Multi, Numeric, Timeline, Text, Grid, Location, Photo, Audio }

/// <summary>Cartão de uma pergunta. Os campos usados dependem de <see cref="Kind"/>.</summary>
public sealed class DashboardCard
{
    public required Question Question { get; init; }
    public required string Title { get; init; }
    public required DashboardCardKind Kind { get; init; }
    /// <summary>Respostas em que a pergunta apareceu (condição atendida e existente na versão da resposta).</summary>
    public int Shown { get; set; }
    /// <summary>Respostas em que a pergunta foi respondida.</summary>
    public int Answered { get; set; }

    public List<DashboardBar> Bars { get; } = new();
    /// <summary>Lista grande (ex.: municípios): opções além das mostradas, somadas.</summary>
    public DashboardBar? Remaining { get; set; }
    /// <summary>"Outro": textos digitados (os mais recentes) e quantos foram ao todo.</summary>
    public List<DashboardText> OtherTexts { get; } = new();
    public int OtherCount { get; set; }

    public double? Mean { get; set; }
    public double? Median { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public string? Unit { get; set; }

    public List<DashboardText> Latest { get; } = new();
    public List<string> Columns { get; } = new();
    public List<DashboardGridRow> GridRows { get; } = new();
    public List<DashboardPoint> Points { get; } = new();
    public List<DashboardMedia> Media { get; } = new();
    /// <summary>Fotos: arquivos ao todo. Áudio: segundos ao todo.</summary>
    public int MediaTotal { get; set; }
}

public sealed record DashboardBlock(string Title, List<DashboardCard> Cards);

/// <summary>Tudo o que o painel mostra, já calculado.</summary>
public sealed class DashboardData
{
    public int Total { get; set; }
    public int Refused { get; set; }
    public int Today { get; set; }
    public List<DashboardBar> ByDevice { get; } = new();
    public List<DashboardBar> ByInterviewer { get; } = new();
    /// <summary>Respostas por dia (ou por mês, em períodos longos), em ordem.</summary>
    public List<DashboardBar> PerDay { get; } = new();
    public bool PerDayIsMonthly { get; set; }
    public List<DashboardBlock> Blocks { get; } = new();
    /// <summary>Local das entrevistas (quando a pesquisa grava a localização de cada entrevista).</summary>
    public DashboardCard? InterviewLocations { get; set; }
    /// <summary>Opções dos filtros (de todas as respostas, sem filtrar).</summary>
    public List<string> Devices { get; } = new();
    public List<int> Versions { get; } = new();
}

/// <summary>
/// Calcula o painel em memória a partir das respostas da pesquisa (uma leitura do banco por atualização).
/// Pensado para alguns milhares de respostas.
/// </summary>
public static class DashboardBuilder
{
    public const int LatestTexts = 10;
    public const int LatestPhotos = 8;
    public const int LatestAudios = 5;
    /// <summary>Listas com mais opções que isso mostram só as mais escolhidas.</summary>
    public const int MaxBars = 15;
    public const int TopBars = 12;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="def">Questionário atual (define os cartões, os blocos e a ordem).</param>
    /// <param name="versionQuestions">Ids das perguntas de cada versão publicada; resposta de versão sem a pergunta não conta.</param>
    /// <param name="uploaded">Arquivos de mídia já recebidos ("uid/arquivo"): só esses viram miniatura.</param>
    public static DashboardData Build(FormDefinition def, IReadOnlyDictionary<int, HashSet<string>>? versionQuestions,
        IEnumerable<DashboardRow> allRows, DashboardFilter filter, TimeZoneInfo zone, DateTime nowUtc,
        ISet<string>? uploaded = null)
    {
        var data = new DashboardData();
        var all = allRows.ToList();
        data.Devices.AddRange(all.Select(r => r.Device).Where(d => d != "").Distinct().OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase));
        data.Versions.AddRange(all.Select(r => Math.Max(1, r.Version)).Distinct().OrderBy(v => v));

        DateOnly Day(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));
        var rows = all.Where(r =>
                (filter.From is not DateOnly f || Day(r.CreatedAtUtc) >= f)
                && (filter.To is not DateOnly t || Day(r.CreatedAtUtc) <= t)
                && (string.IsNullOrEmpty(filter.Device) || r.Device == filter.Device)
                && (filter.Version is not int v || Math.Max(1, r.Version) == v))
            .OrderByDescending(r => r.CreatedAtUtc).ToList();

        var done = rows.Where(r => !r.Refused).ToList();
        data.Total = done.Count;
        data.Refused = rows.Count - done.Count;
        var today = Day(nowUtc);
        data.Today = done.Count(r => Day(r.CreatedAtUtc) == today);
        data.ByDevice.AddRange(Ranking(done.Select(r => r.Device == "" ? "(sem nome)" : r.Device), done.Count));
        data.ByInterviewer.AddRange(Ranking(done.Select(r => r.Interviewer), done.Count));
        BuildPerDay(data, done.Select(r => Day(r.CreatedAtUtc)).ToList(), filter, today);

        var numbers = def.QuestionNumbers();
        bool InVersion(DashboardRow r, Question q)
        {
            if (versionQuestions is null || versionQuestions.Count == 0) return true;
            var version = Math.Max(1, r.Version);
            var key = versionQuestions.Keys.Where(k => k <= version).DefaultIfEmpty(-1).Max();
            return key < 0 || !versionQuestions.TryGetValue(key, out var ids) || ids.Contains(q.Id);
        }

        foreach (var block in def.Blocks)
        {
            var cards = new List<DashboardCard>();
            foreach (var q in block.Questions)
            {
                var kind = KindOf(q);
                if (kind is null) continue;
                var shown = done.Where(r => InVersion(r, q) && q.IsVisible(r.Answers)).ToList();
                var card = new DashboardCard
                {
                    Question = q,
                    Title = def.ShowNumbers ? def.NumberedText(q, numbers) : q.Text,
                    Kind = kind.Value,
                    Shown = shown.Count
                };
                Fill(card, shown, zone, uploaded);
                cards.Add(card);
            }
            if (cards.Count > 0) data.Blocks.Add(new DashboardBlock(block.Title, cards));
        }

        if (def.RecordLocation)
        {
            var q = new Question { Id = FormDefinition.InterviewLocationKey, Text = "Local das entrevistas", Type = QuestionType.Location };
            var card = new DashboardCard { Question = q, Title = q.Text, Kind = DashboardCardKind.Location, Shown = done.Count };
            Fill(card, done, zone, uploaded);
            data.InterviewLocations = card;
        }
        return data;
    }

    /// <summary>Tipo de cartão de cada pergunta; null = sem gráfico (termo de consentimento).</summary>
    public static DashboardCardKind? KindOf(Question q) => q.Type switch
    {
        QuestionType.SingleChoice or QuestionType.YesNo or QuestionType.Dropdown => DashboardCardKind.Choice,
        QuestionType.MultiChoice => DashboardCardKind.Multi,
        QuestionType.Number or QuestionType.Likert or QuestionType.Rating => DashboardCardKind.Numeric,
        QuestionType.Date or QuestionType.Time => DashboardCardKind.Timeline,
        QuestionType.Text or QuestionType.Paragraph => DashboardCardKind.Text,
        QuestionType.ChoiceGrid or QuestionType.CheckboxGrid => DashboardCardKind.Grid,
        QuestionType.Location => DashboardCardKind.Location,
        QuestionType.Photo => DashboardCardKind.Photo,
        QuestionType.Audio => DashboardCardKind.Audio,
        _ => null
    };

    private static string? Value(DashboardRow r, string key) =>
        r.Answers.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    private static void Fill(DashboardCard card, List<DashboardRow> shown, TimeZoneInfo zone, ISet<string>? uploaded)
    {
        var q = card.Question;
        // Respondida = valor preenchido (grade: ao menos uma linha, mesmo que a pergunta peça todas).
        var answered = shown.Select(r => (Row: r, Value: Value(r, q.Id))).Where(x => x.Value is not null)
            .Select(x => (x.Row, Value: x.Value!)).ToList();
        card.Answered = answered.Count;
        DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

        switch (card.Kind)
        {
            case DashboardCardKind.Choice:
            case DashboardCardKind.Multi:
            {
                var counts = new Dictionary<string, int>();
                foreach (var (_, value) in answered)
                {
                    var values = card.Kind == DashboardCardKind.Multi
                        ? value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct()
                        : new[] { value };
                    foreach (var v in values) counts[v] = counts.GetValueOrDefault(v) + 1;
                }
                var options = q.ValueOptions();
                var known = new HashSet<string>(options.Select(o => o.Value));
                var bars = options.Select(o => new DashboardBar(o.Label, counts.GetValueOrDefault(o.Value), Pct(counts.GetValueOrDefault(o.Value), answered.Count)))
                    .Concat(counts.Where(c => !known.Contains(c.Key)).Select(c => new DashboardBar(c.Key, c.Value, Pct(c.Value, answered.Count))))
                    .ToList();
                if (bars.Count > MaxBars)
                {
                    var ranked = bars.Where(b => b.Count > 0).OrderByDescending(b => b.Count).ThenBy(b => b.Label, StringComparer.CurrentCulture).ToList();
                    card.Bars.AddRange(ranked.Take(TopBars));
                    var rest = ranked.Skip(TopBars).ToList();
                    if (rest.Count > 0)
                    {
                        // Escolha única: a soma é de respostas. Múltipla: de marcações (uma pessoa pode estar em várias).
                        var sum = rest.Sum(b => b.Count);
                        card.Remaining = new DashboardBar($"Outras {rest.Count} opções", sum, Pct(sum, answered.Count));
                    }
                }
                else card.Bars.AddRange(bars);

                if (q.HasOther)
                {
                    var texts = shown.Select(r => (r, Text: Value(r, q.OtherKey))).Where(x => x.Text is not null).ToList();
                    card.OtherCount = texts.Count;
                    card.OtherTexts.AddRange(texts.Take(LatestTexts).Select(x => new DashboardText(x.Text!, Local(x.r.CreatedAtUtc))));
                }
                break;
            }
            case DashboardCardKind.Numeric:
            {
                var nums = answered.Select(a => Question.TryParseNumber(a.Value, out var n) ? (double?)n : null)
                    .Where(n => n is not null).Select(n => n!.Value).OrderBy(n => n).ToList();
                card.Answered = nums.Count;
                card.Unit = string.IsNullOrWhiteSpace(q.Unit) ? null : q.Unit;
                if (nums.Count > 0)
                {
                    card.Mean = nums.Average();
                    card.Min = nums[0];
                    card.Max = nums[^1];
                    card.Median = nums.Count % 2 == 1 ? nums[nums.Count / 2] : (nums[nums.Count / 2 - 1] + nums[nums.Count / 2]) / 2;
                }
                card.Bars.AddRange(q.Type is QuestionType.Likert or QuestionType.Rating
                    // Só o número em cada coluna; os rótulos das pontas vão na legenda do cartão.
                    ? q.ValueOptions().Select(o => (Label: o.Value, Count: nums.Count(n => n.ToString(Inv) == o.Value)))
                        .Select(x => new DashboardBar(x.Label, x.Count, Pct(x.Count, nums.Count)))
                    : Histogram(nums));
                break;
            }
            case DashboardCardKind.Timeline:
            {
                if (q.Type == QuestionType.Time)
                {
                    var hours = answered.Select(a => TimeOnly.TryParseExact(a.Value, "HH:mm", Inv, DateTimeStyles.None, out var t) ? (int?)t.Hour : null)
                        .Where(h => h is not null).Select(h => h!.Value).ToList();
                    card.Answered = hours.Count;
                    if (hours.Count > 0)
                        for (int h = hours.Min(); h <= hours.Max(); h++)
                        {
                            var c = hours.Count(x => x == h);
                            card.Bars.Add(new DashboardBar($"{h:00}h", c, Pct(c, hours.Count)));
                        }
                }
                else
                {
                    var dates = answered.Select(a => DateOnly.TryParseExact(a.Value, "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d) ? (DateOnly?)d : null)
                        .Where(d => d is not null).Select(d => d!.Value).ToList();
                    card.Answered = dates.Count;
                    card.Bars.AddRange(DateBuckets(dates, out _));
                }
                break;
            }
            case DashboardCardKind.Text:
                card.Latest.AddRange(answered.Take(LatestTexts).Select(a => new DashboardText(a.Value, Local(a.Row.CreatedAtUtc))));
                break;
            case DashboardCardKind.Grid:
            {
                card.Columns.AddRange(q.Options.Select(o => o.Label));
                var parsed = answered.Select(a => Question.ParseGrid(a.Value)).Where(g => g.Count > 0).ToList();
                card.Answered = parsed.Count;
                foreach (var row in q.GridRows())
                {
                    var inRow = parsed.Where(g => g.ContainsKey(row.Value)).ToList();
                    var cells = q.Options.Select(o =>
                    {
                        var c = inRow.Count(g => g[row.Value].Contains(o.Value));
                        return new DashboardBar(o.Label, c, Pct(c, inRow.Count));
                    }).ToList();
                    card.GridRows.Add(new DashboardGridRow(row.Label, inRow.Count, cells));
                }
                break;
            }
            case DashboardCardKind.Location:
            {
                var points = answered.Select(a => MediaValue.ParseLocation(a.Value)).Where(l => l is not null
                    && l.Latitude is >= -90 and <= 90 && l.Longitude is >= -180 and <= 180 && !(l.Latitude == 0 && l.Longitude == 0)).ToList();
                card.Answered = points.Count;
                card.Points.AddRange(points.Select(l => new DashboardPoint(l!.Latitude, l.Longitude)));
                break;
            }
            case DashboardCardKind.Photo:
            {
                var withPhotos = answered.Select(a => (a.Row, Files: MediaValue.Photos(a.Value))).Where(x => x.Files.Count > 0).ToList();
                card.Answered = withPhotos.Count;
                card.MediaTotal = withPhotos.Sum(x => x.Files.Count);
                card.Media.AddRange(withPhotos.SelectMany(x => x.Files.Select(f => new DashboardMedia(x.Row.Uid, f, Local(x.Row.CreatedAtUtc))))
                    .Where(m => uploaded is null || uploaded.Contains($"{m.Uid}/{m.File}")).Take(LatestPhotos));
                break;
            }
            case DashboardCardKind.Audio:
            {
                var audios = answered.Select(a => (a.Row, Audio: MediaValue.ParseAudio(a.Value))).Where(x => x.Audio is not null).ToList();
                card.Answered = audios.Count;
                card.MediaTotal = audios.Sum(x => x.Audio!.Seconds);
                card.Media.AddRange(audios.Select(x => new DashboardMedia(x.Row.Uid, x.Audio!.File, Local(x.Row.CreatedAtUtc), x.Audio.Seconds))
                    .Where(m => uploaded is null || uploaded.Contains($"{m.Uid}/{m.File}")).Take(LatestAudios));
                break;
            }
        }
    }

    public static double Pct(int count, int total) => total <= 0 ? 0 : Math.Round(100.0 * count / total, 1);

    private static IEnumerable<DashboardBar> Ranking(IEnumerable<string> labels, int total) =>
        labels.GroupBy(l => l).Select(g => new DashboardBar(g.Key, g.Count(), Pct(g.Count(), total)))
            .OrderByDescending(b => b.Count).ThenBy(b => b.Label, StringComparer.CurrentCulture);

    /// <summary>Valores inteiros e poucos (até 12): uma barra por valor. Senão, até 8 faixas de mesma largura.</summary>
    public static List<DashboardBar> Histogram(List<double> sorted)
    {
        var bars = new List<DashboardBar>();
        if (sorted.Count == 0) return bars;
        var distinct = sorted.Distinct().ToList();
        if (distinct.Count <= 12 && distinct.All(v => v == Math.Floor(v)))
        {
            foreach (var v in distinct)
            {
                var c = sorted.Count(x => x == v);
                bars.Add(new DashboardBar(Question.FormatNumber(v), c, Pct(c, sorted.Count)));
            }
            return bars;
        }
        double min = sorted[0], max = sorted[^1];
        int bins = Math.Min(8, distinct.Count);
        var width = (max - min) / bins;
        if (width <= 0) width = 1;
        var integers = sorted.All(v => v == Math.Floor(v));
        for (int i = 0; i < bins; i++)
        {
            double lo = min + i * width, hi = i == bins - 1 ? max : min + (i + 1) * width;
            var c = sorted.Count(x => x >= lo && (i == bins - 1 ? x <= hi : x < hi));
            var label = integers
                ? $"{Question.FormatNumber(Math.Ceiling(lo))}–{Question.FormatNumber(i == bins - 1 ? hi : Math.Ceiling(hi) - 1)}"
                : $"{Question.FormatNumber(Math.Round(lo, 2))}–{Question.FormatNumber(Math.Round(hi, 2))}";
            bars.Add(new DashboardBar(label, c, Pct(c, sorted.Count)));
        }
        return bars;
    }

    /// <summary>Datas em barras: por dia (até 62 dias de intervalo) ou por mês.</summary>
    public static List<DashboardBar> DateBuckets(List<DateOnly> dates, out bool monthly)
    {
        monthly = false;
        var bars = new List<DashboardBar>();
        if (dates.Count == 0) return bars;
        DateOnly first = dates.Min(), last = dates.Max();
        if (last.DayNumber - first.DayNumber <= 62)
        {
            for (var d = first; d <= last; d = d.AddDays(1))
            {
                var c = dates.Count(x => x == d);
                bars.Add(new DashboardBar(d.ToString("dd/MM", Inv), c, Pct(c, dates.Count)));
            }
            return bars;
        }
        monthly = true;
        for (var m = new DateOnly(first.Year, first.Month, 1); m <= last; m = m.AddMonths(1))
        {
            var c = dates.Count(x => x.Year == m.Year && x.Month == m.Month);
            bars.Add(new DashboardBar(m.ToString("MM/yyyy", Inv), c, Pct(c, dates.Count)));
        }
        return bars;
    }

    private static void BuildPerDay(DashboardData data, List<DateOnly> days, DashboardFilter filter, DateOnly today)
    {
        if (days.Count == 0) return;
        // Sem filtro de fim: o gráfico vai até hoje (mostra os dias parados também).
        var all = new List<DateOnly>(days);
        var end = filter.To ?? (today > days.Max() ? today : days.Max());
        var start = filter.From ?? days.Min();
        if (end.DayNumber - start.DayNumber > 62)
        {
            for (var m = new DateOnly(start.Year, start.Month, 1); m <= end; m = m.AddMonths(1))
            {
                var c = all.Count(x => x.Year == m.Year && x.Month == m.Month);
                data.PerDay.Add(new DashboardBar(m.ToString("MM/yyyy", Inv), c, Pct(c, all.Count)));
            }
            data.PerDayIsMonthly = true;
            return;
        }
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            var c = all.Count(x => x == d);
            data.PerDay.Add(new DashboardBar(d.ToString("dd/MM", Inv), c, Pct(c, all.Count)));
        }
    }

}

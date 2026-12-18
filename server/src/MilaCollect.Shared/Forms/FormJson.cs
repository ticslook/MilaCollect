using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MilaCollect.Models;

/// <summary>Serialização JSON dos questionários (banco local e arquivo .milacollect).</summary>
public static class FormJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        // Tipos gravados como texto no formato do enum ("SingleChoice", "Likert"...); números também são aceitos.
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static FormDefinition Clone(FormDefinition form) => Deserialize<FormDefinition>(Serialize(form))!;

    public static Question Clone(Question q) => Deserialize<Question>(Serialize(q))!;

    public static FormBlock Clone(FormBlock b) => Deserialize<FormBlock>(Serialize(b))!;
}

/// <summary>Gera códigos e nomes de arquivo a partir de textos (sem acentos, minúsculas).</summary>
public static class Slug
{
    public static string Make(string? text, int maxLength = 40, char separator = '_', int maxWords = int.MaxValue)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            var lower = char.ToLowerInvariant(c);
            sb.Append(lower is >= 'a' and <= 'z' or >= '0' and <= '9' ? lower : ' ');
        }

        // Junta palavras inteiras enquanto couberem (não corta no meio da palavra).
        var result = new StringBuilder();
        foreach (var word in sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(maxWords))
        {
            var extra = (result.Length > 0 ? 1 : 0) + word.Length;
            if (result.Length + extra > maxLength)
            {
                // Uma única palavra maior que o limite: aí não tem jeito, corta.
                if (result.Length == 0) result.Append(word[..maxLength]);
                break;
            }
            if (result.Length > 0) result.Append(separator);
            result.Append(word);
        }
        return result.ToString();
    }

    /// <summary>Mantém só [a-z0-9_] (código de variável).</summary>
    /// <summary>Texto sem acentos e em minúsculas, para buscas e comparações.</summary>
    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var d = s.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var ch in d)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    public static string SanitizeCode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9' or '_') sb.Append(lower);
            else if (lower is ' ' or '-') sb.Append('_');
        }
        return sb.ToString();
    }

    /// <summary>Devolve <paramref name="baseCode"/> ou baseCode_2, _3... até não colidir.</summary>
    public static string Unique(string baseCode, ICollection<string> existing)
    {
        if (!existing.Contains(baseCode)) return baseCode;
        for (int i = 2; ; i++)
        {
            var candidate = $"{baseCode}_{i}";
            if (!existing.Contains(candidate)) return candidate;
        }
    }
}

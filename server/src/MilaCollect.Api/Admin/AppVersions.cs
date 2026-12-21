using System.Text.RegularExpressions;
using MilaCollect.Api.Data;

namespace MilaCollect.Api.Admin;

/// <summary>
/// Qual versão do app fala com o servidor. A partir da 1.5.5 o app manda "MilaCollect/1.5.5 (Android 14)" no
/// User-Agent. Antes disso só dá para estimar: o login antigo (sem PKCE) é da 1.1–1.2, o endereço
/// milacollect.ticslook.com é da 1.1 e o login novo sem User-Agent é da 1.3 até a 1.5.4.
/// </summary>
public static partial class AppVersions
{
    public const string LoginAntigo = "1.1–1.2";
    public const string EnderecoAntigo = "1.1";
    public const string SemVersaoLoginNovo = "1.3–1.5.4";
    public const string SemVersao = "até 1.5.4";

    [GeneratedRegex(@"MilaCollect/(\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex UserAgentRegex();

    /// <summary>Versão informada pelo próprio app (User-Agent) ou, no endereço antigo, "1.1". Nulo se não dá para saber.</summary>
    public static string? FromRequest(HttpContext http)
    {
        var m = UserAgentRegex().Match(http.Request.Headers.UserAgent.ToString());
        if (m.Success) return m.Groups[1].Value;
        return http.Request.Host.Host.Contains("ticslook", StringComparison.OrdinalIgnoreCase) ? EnderecoAntigo : null;
    }

    /// <summary>
    /// Guarda a versão na conta (o chamador salva). <paramref name="semVersao"/> é o rótulo quando o app não informa;
    /// com <paramref name="substituir"/> falso, ele só entra se a conta ainda não tem versão (não apaga um dado melhor).
    /// </summary>
    public static void Record(User user, HttpContext http, string semVersao, bool substituir)
    {
        var v = FromRequest(http);
        if (v is not null) user.AppVersion = v;
        else if (substituir || user.AppVersion is null) user.AppVersion = semVersao;
        user.AppSeenAt = DateTime.UtcNow;
    }

    /// <summary>Versão antiga que ainda depende do login antigo ou do endereço antigo (1.1 a 1.4).</summary>
    public static bool IsOld(string? v)
    {
        if (string.IsNullOrEmpty(v)) return false;
        if (v is LoginAntigo or EnderecoAntigo) return true;
        return Version.TryParse(v, out var ver) && ver < new Version(1, 5);
    }

    /// <summary>Para ordenar (mais nova primeiro): versões exatas pelo número, estimativas no fim.</summary>
    public static Version SortKey(string? v) => v switch
    {
        null or "" => new Version(0, 0),
        SemVersao or SemVersaoLoginNovo => new Version(1, 5, 4, 0),
        LoginAntigo => new Version(1, 2),
        _ => Version.TryParse(v, out var ver) ? ver : new Version(0, 1)
    };
}

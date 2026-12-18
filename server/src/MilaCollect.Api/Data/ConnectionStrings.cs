using Npgsql;

namespace MilaCollect.Api.Data;

public static class ConnectionStrings
{
    /// <summary>
    /// Aceita o formato do Neon (postgresql://usuario:senha@host/banco?sslmode=require) ou o formato
    /// chave=valor do Npgsql, e garante SSL obrigatório. Devolve null se não houver connection string.
    /// </summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = raw.Trim();

        NpgsqlConnectionStringBuilder csb;
        if (raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(raw);
            var userInfo = uri.UserInfo.Split(':', 2);
            csb = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
                Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
                Username = Uri.UnescapeDataString(userInfo[0]),
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null
            };
            // Parâmetros da URL como channel_binding são ignorados; o SSL é imposto abaixo.
        }
        else
        {
            csb = new NpgsqlConnectionStringBuilder(raw);
        }

        if (csb.SslMode is SslMode.Disable or SslMode.Allow or SslMode.Prefer)
            csb.SslMode = SslMode.Require;
        // Sem Kerberos: a imagem chiseled não tem libgssapi_krb5 e o Neon usa senha + TLS
        // (evita "Cannot load library libgssapi_krb5.so.2" no log a cada conexão nova).
        csb.GssEncryptionMode = GssEncryptionMode.Disable;
        // Neon dorme quando fica parado: dá um pouco mais de tempo para acordar.
        if (csb.Timeout < 30) csb.Timeout = 30;
        return csb.ConnectionString;
    }
}

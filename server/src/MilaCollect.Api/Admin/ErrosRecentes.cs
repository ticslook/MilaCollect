using System.Collections.Concurrent;

namespace MilaCollect.Api.Admin;

/// <summary>
/// Os últimos 100 erros do servidor, só em memória (somem quando o Render reinicia ou dorme).
/// É um provedor de log: tudo que for registrado como Error ou Critical entra aqui também.
/// </summary>
public sealed class ErrosRecentes : ILoggerProvider
{
    public const int Max = 100;

    public sealed record Erro(DateTime Em, string Categoria, string Mensagem, string? Excecao);

    private readonly ConcurrentQueue<Erro> _fila = new();

    public IReadOnlyList<Erro> Listar() => _fila.Reverse().ToList();

    public void Add(Erro erro)
    {
        _fila.Enqueue(erro);
        while (_fila.Count > Max && _fila.TryDequeue(out _)) { }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose() { }

    private sealed class Logger(ErrosRecentes dono, string categoria) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string mensagem;
            try { mensagem = formatter(state, exception); } catch { mensagem = state?.ToString() ?? ""; }
            var excecao = exception is null ? null : $"{exception.GetType().Name}: {exception.Message}";
            dono.Add(new Erro(DateTime.UtcNow, categoria, Cortar(mensagem, 600), excecao is null ? null : Cortar(excecao, 600)));
        }

        private static string Cortar(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }
}

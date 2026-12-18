namespace MilaCollect.Api;

/// <summary>
/// Execução só da API (desenvolvimento). Em produção quem roda é o MilaCollect.Web, que inclui a API em /api.
/// (Main explícito, sem top-level statements, para não conflitar com o Program do site.)
/// </summary>
internal static class ApiProgram
{
    private static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.AddMilaCollectApi();

        var app = builder.Build();
        app.UseMilaCollectForwardedHeaders();
        app.UseMilaCollectApi();
        app.MapMilaCollectApi();
        app.MapGet("/", () => Results.Redirect("/api/health"));

        await app.MigrateDatabaseAsync();
        await app.RunAsync();
    }
}

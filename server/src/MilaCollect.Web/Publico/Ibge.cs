using System.Text.Json;

namespace MilaCollect.Web.Publico;

/// <summary>
/// Estados e municípios do IBGE para o editor do site (cópia de Resources/Raw/lists/ibge_municipios.json do app;
/// a mesma lista, com os mesmos códigos: UF com 2 dígitos, município com 7).
/// </summary>
public static class Ibge
{
    public sealed record Uf(string Code, string Sigla, string Name);
    public sealed record Municipio(string Code, string Name, string UfCode);

    private static readonly Lazy<(List<Uf> Ufs, List<Municipio> Municipios)> Data = new(Load);

    public static List<Uf> Ufs => Data.Value.Ufs;
    public static List<Municipio> Municipios => Data.Value.Municipios;

    private static (List<Uf>, List<Municipio>) Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Dados", "ibge_municipios.json");
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var ufs = doc.RootElement.GetProperty("ufs").EnumerateArray()
            .Select(a => new Uf(a[0].GetInt32().ToString(), a[1].GetString()!, a[2].GetString()!)).ToList();
        var mun = doc.RootElement.GetProperty("municipios").EnumerateArray()
            .Select(a => new Municipio(a[0].GetInt32().ToString(), a[1].GetString()!, a[2].GetInt32().ToString())).ToList();
        return (ufs, mun);
    }
}

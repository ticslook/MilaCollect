namespace MilaCollect.Services;

/// <summary>
/// Identidade deste aparelho: um id estável (gerado na primeira vez e guardado nas Preferences) e um nome
/// amigável (padrão: fabricante e modelo; pode ser trocado em Menu → Configurações). Vai em cada resposta
/// (coluna "aparelho" da planilha) e no arquivo de transferência (.milabackup).
/// </summary>
public static class DeviceIdentity
{
    private const string IdKey = "device_id";
    private const string NameKey = "device_name";

    public static string Id
    {
        get
        {
            var id = Preferences.Default.Get(IdKey, "");
            if (string.IsNullOrEmpty(id))
            {
                id = Guid.NewGuid().ToString("N");
                Preferences.Default.Set(IdKey, id);
            }
            return id;
        }
    }

    public static string DefaultName
    {
        get
        {
            try
            {
                var maker = DeviceInfo.Current.Manufacturer?.Trim() ?? "";
                var model = DeviceInfo.Current.Model?.Trim() ?? "";
                if (model.StartsWith(maker, StringComparison.OrdinalIgnoreCase)) maker = "";
                var name = $"{Capitalize(maker)} {model}".Trim();
                return name.Length > 0 ? name : "Aparelho";
            }
            catch
            {
                return "Aparelho";
            }
        }
    }

    public static string Name
    {
        get
        {
            var name = Preferences.Default.Get(NameKey, "");
            return string.IsNullOrWhiteSpace(name) ? DefaultName : name;
        }
        set => Preferences.Default.Set(NameKey, value?.Trim() ?? "");
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

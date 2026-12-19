using SQLite;

namespace MilaCollect.Models;

public enum FormOrigin
{
    Embedded,   // vem junto com o app (a pesquisa de exemplo)
    Local,      // criada neste aparelho
    Imported,   // importada de arquivo .milacollect
    Downloaded  // baixada do servidor (futuro)
}

/// <summary>Pesquisa guardada no aparelho. A definição completa fica em DefinitionJson.</summary>
public class LocalForm
{
    [PrimaryKey]
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string DefinitionJson { get; set; } = "{}";
    public int Version { get; set; } = 1;
    public FormOrigin Origin { get; set; }
    public string? AuthorName { get; set; }
    public bool IsEditable { get; set; }

    // Para a futura publicação no servidor.
    public string? ServerId { get; set; }
    public int? PublishedVersion { get; set; }
    public string? Visibility { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool IsArchived { get; set; }

    [Ignore]
    public string OriginLabel => Origin switch
    {
        FormOrigin.Embedded => "Embutida",
        FormOrigin.Local => "Criada aqui",
        FormOrigin.Imported => "Importada",
        FormOrigin.Downloaded => "Baixada",
        _ => ""
    };
}

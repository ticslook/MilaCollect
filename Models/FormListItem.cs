namespace MilaCollect.Models;

/// <summary>Dados para o cartão de pesquisa (Início e aba Pesquisas).</summary>
public class FormListItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string OriginLabel { get; set; } = "";
    public string MetaLabel { get; set; } = "";
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    /// <summary>Versão nova publicada no servidor (ver FormUpdates).</summary>
    public bool HasUpdate { get; set; }

    public static FormListItem From(LocalForm form, int responseCount) => new()
    {
        Id = form.Id,
        Title = string.IsNullOrWhiteSpace(form.Title) ? "Sem título" : form.Title,
        Description = form.Description,
        OriginLabel = form.OriginLabel,
        HasUpdate = Services.FormUpdates.AvailableVersion(form.Id) is not null,
        MetaLabel = $"Versão {form.Version}  ·  " + (responseCount switch
        {
            0 => "nenhuma resposta",
            1 => "1 resposta",
            _ => $"{responseCount} respostas"
        })
    };
}

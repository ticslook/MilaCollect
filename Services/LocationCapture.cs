using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Views;

namespace MilaCollect.Services;

/// <summary>Captura de coordenadas pelo GPS (funciona sem internet).</summary>
public static class LocationCapture
{
    /// <summary>
    /// Obtém a posição. Se a precisão for pior que a desejada, pergunta "Tentar de novo" ou "Usar assim".
    /// Devolve o valor no formato de MediaValue.FormatLocation, ou null se cancelou/falhou.
    /// </summary>
    public static async Task<string?> CaptureAsync(int? desiredMeters, bool quiet = false)
    {
        if (!await DevicePermissions.LocationAsync()) return null;

        while (true)
        {
            Location? loc;
            try
            {
                loc = await Geolocation.Default.GetLocationAsync(
                    new GeolocationRequest(GeolocationAccuracy.Best, TimeSpan.FromSeconds(30)));
            }
            catch (FeatureNotEnabledException)
            {
                await Sheets.AlertAsync("Localização desligada",
                    "Ative a localização (GPS) do aparelho nas configurações rápidas e tente de novo.", icon: Icons.MyLocation);
                return null;
            }
            catch (Exception ex)
            {
                await Sheets.AlertAsync("Erro na localização", ex.Message, icon: Icons.Warning);
                return null;
            }

            if (loc is null)
            {
                if (quiet) return null;
                var again = await Sheets.ConfirmAsync("Localização não encontrada",
                    "O GPS ainda não encontrou sua posição. Vá para um lugar aberto, longe de telhados e árvores, e tente de novo.",
                    "Tentar de novo", "Cancelar", icon: Icons.MyLocation);
                if (again) continue;
                return null;
            }

            if (desiredMeters is int desired && loc.Accuracy is double acc && acc > desired && !quiet)
            {
                var choice = await Sheets.ChooseAsync("Precisão abaixo do desejado", new[]
                {
                    new SheetOption("retry", "Tentar de novo", Icons.Refresh, "Em lugar aberto o GPS melhora em alguns segundos"),
                    new SheetOption("use", "Usar assim", Icons.Check, $"Gravar com precisão de {Math.Round(acc)} m"),
                }, $"Precisão atual: {Math.Round(acc)} m. Desejado: até {desired} m.");
                if (choice == "retry") continue;
                if (choice != "use") return null;
            }

            var at = loc.Timestamp == default ? DateTime.Now : loc.Timestamp.ToLocalTime().DateTime;
            return MediaValue.FormatLocation(loc.Latitude, loc.Longitude, loc.Accuracy, at);
        }
    }
}

using MilaCollect.Models;

namespace MilaCollect.Views;

public partial class FormListPage : ContentPage
{
    public FormListPage()
    {
        InitializeComponent();

        var auth = MilaCollect.Services.AuthService.Instance;
        SaudacaoLabel.Text = auth.IsSignedIn ? $"Olá, {auth.CurrentUserLabel}!" : "Olá!";

    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await MilaCollect.Services.FormRepository.Instance.EnsureLoadedAsync();
        FormsCollectionView.ItemsSource = MilaCollect.Services.FormRepository.Instance.GetAll();
    }

    private async void OnFormTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not string formId) return;
        await Shell.Current.GoToAsync($"{nameof(Views.FormIntroPage)}?formId={formId}");
    }
}
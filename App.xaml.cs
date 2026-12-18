using MilaCollect.Services;

namespace MilaCollect
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            UserAppTheme = AppTheme.Light; // o visual foi desenhado só para o tema claro
            _ = AuthService.Instance.RestoreAsync();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell());
        }
    }
}

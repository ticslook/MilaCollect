using MilaCollect.Views;

namespace MilaCollect;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute(nameof(FormListPage), typeof(FormListPage));
        Routing.RegisterRoute(nameof(FormIntroPage), typeof(FormIntroPage));
        Routing.RegisterRoute(nameof(FormRunnerPage), typeof(FormRunnerPage));
        Routing.RegisterRoute(nameof(ResponsesListPage), typeof(ResponsesListPage));
        Routing.RegisterRoute(nameof(ExportPage), typeof(ExportPage));
        Routing.RegisterRoute(nameof(ImportPreviewPage), typeof(ImportPreviewPage));
        Routing.RegisterRoute(nameof(BackupImportPage), typeof(BackupImportPage));
        Routing.RegisterRoute(nameof(FormEditorPage), typeof(FormEditorPage));
        Routing.RegisterRoute(nameof(QuestionEditorPage), typeof(QuestionEditorPage));
    }
}
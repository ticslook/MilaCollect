namespace MilaCollect.Views;

public static class Layouts
{
    /// <summary>Largura máxima do conteúdo em tablets; em celular usa a tela toda.</summary>
    public const double MaxContentWidth = 760;

    /// <summary>Centraliza o conteúdo do layout ajustando o padding lateral (tablets).</summary>
    public static void CenterContent(Layout layout, double minPadding)
    {
        if (layout.Width <= 0) return;
        var side = Math.Max(minPadding, (layout.Width - MaxContentWidth) / 2);
        if (Math.Abs(layout.Padding.Left - side) < 0.5) return;
        layout.Padding = new Thickness(side, layout.Padding.Top, side, layout.Padding.Bottom);
    }
}

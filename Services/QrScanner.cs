using ZXing;
using ZXing.Common;

namespace MilaCollect.Services;

/// <summary>
/// Leitura de QR Code (convite de equipe) a partir de uma foto: a câmera do aparelho ou uma imagem da galeria
/// (ex.: o print do QR que chegou pelo WhatsApp). Decodifica no próprio app (ZXing.Net), sem internet.
/// </summary>
public static class QrScanner
{
    /// <summary>Texto do QR Code da foto, ou null se não achou nenhum.</summary>
    public static Task<string?> ReadAsync(string imagePath) => Task.Run(() => Read(imagePath));

    private static string? Read(string path)
    {
#if ANDROID
        // Reduz para ~1600 px no maior lado: QR de convite é grande e a leitura fica rápida.
        var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        Android.Graphics.BitmapFactory.DecodeFile(path, bounds);
        int sample = 1;
        while (Math.Max(bounds.OutWidth, bounds.OutHeight) / (sample * 2) >= 1000) sample *= 2;
        using var bitmap = Android.Graphics.BitmapFactory.DecodeFile(path, new Android.Graphics.BitmapFactory.Options { InSampleSize = sample });
        if (bitmap is null) return null;
        int w = bitmap.Width, h = bitmap.Height;
        var pixels = new int[w * h];
        bitmap.GetPixels(pixels, 0, w, 0, 0, w, h);
        var bytes = new byte[pixels.Length * 4];
        Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length); // ARGB em little-endian = B, G, R, A
        var source = new RGBLuminanceSource(bytes, w, h, RGBLuminanceSource.BitmapFormat.BGRA32);
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PossibleFormats = new[] { BarcodeFormat.QR_CODE }
            }
        };
        var text = reader.Decode(source)?.Text;
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
#else
        return null;
#endif
    }
}

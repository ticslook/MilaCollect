using MilaCollect.Models;
#if ANDROID
using Android.Graphics;
using Android.Media;
#endif

namespace MilaCollect.Services;

/// <summary>
/// Arquivos de mídia das respostas: AppDataDirectory/media/{idResposta}/ (fotos .jpg e áudios .m4a).
/// O modo teste do editor usa media/teste/, apagada ao sair.
/// </summary>
public static class MediaService
{
    public const string PreviewFolder = "teste";
    public const int PhotoMaxSide = 1600;
    public const int PhotoQuality = 85;

    public static string Root => System.IO.Path.Combine(FileSystem.AppDataDirectory, "media");

    public static string FolderName(int? responseId) => responseId is int id && id > 0 ? id.ToString() : PreviewFolder;

    public static string Folder(int? responseId)
    {
        var dir = System.IO.Path.Combine(Root, FolderName(responseId));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string PathFor(int? responseId, string file) => System.IO.Path.Combine(Folder(responseId), file);

    /// <summary>Prefixo dos arquivos: r12 (ou "teste").</summary>
    public static string Prefix(int? responseId) => responseId is int id && id > 0 ? $"r{id}" : "teste";

    /// <summary>Primeiro nome livre: base.ext, base_2.ext... (ou base_1, base_2... se numbered).</summary>
    public static string NextFreeName(int? responseId, string baseName, string ext, bool numbered)
    {
        var dir = Folder(responseId);
        for (int n = 1; ; n++)
        {
            var name = numbered ? $"{baseName}_{n}{ext}" : n == 1 ? $"{baseName}{ext}" : $"{baseName}_{n}{ext}";
            if (!File.Exists(System.IO.Path.Combine(dir, name))) return name;
        }
    }

    /// <summary>Grava a foto reduzida (lado maior até 1600 px, JPEG), já girada conforme o EXIF.</summary>
    public static async Task SavePhotoAsync(FileResult source, string destination)
    {
        var tmp = System.IO.Path.Combine(FileSystem.CacheDirectory, "foto_" + Guid.NewGuid().ToString("N") + ".jpg");
        await using (var input = await source.OpenReadAsync())
        await using (var output = File.Create(tmp))
            await input.CopyToAsync(output);

        try
        {
            ResizeJpeg(tmp, destination);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static void ResizeJpeg(string src, string dst)
    {
#if ANDROID
        var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeFile(src, bounds);
        int sample = 1;
        while (Math.Max(bounds.OutWidth, bounds.OutHeight) / (sample * 2) >= PhotoMaxSide) sample *= 2;

        using var bmp = BitmapFactory.DecodeFile(src, new BitmapFactory.Options { InSampleSize = sample });
        if (bmp is null) { File.Copy(src, dst, true); return; }

        float scale = Math.Min(1f, PhotoMaxSide / (float)Math.Max(bmp.Width, bmp.Height));
        int rotation = 0;
        try
        {
            var exif = new ExifInterface(src);
            rotation = exif.GetAttributeInt(ExifInterface.TagOrientation, 1) switch { 6 => 90, 3 => 180, 8 => 270, _ => 0 };
        }
        catch { }

        using var matrix = new Matrix();
        matrix.PostScale(scale, scale);
        if (rotation != 0) matrix.PostRotate(rotation);
        using var final = Bitmap.CreateBitmap(bmp, 0, 0, bmp.Width, bmp.Height, matrix, true);
        using var fs = File.Create(dst);
        final.Compress(Bitmap.CompressFormat.Jpeg!, PhotoQuality, fs);
#else
        File.Copy(src, dst, true);
#endif
    }

    public static void DeleteFile(int? responseId, string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return;
        try { File.Delete(System.IO.Path.Combine(Root, FolderName(responseId), file)); } catch { }
    }

    /// <summary>Apaga os arquivos da pasta da resposta que as respostas gravadas não usam mais.</summary>
    public static void CleanupUnreferenced(int? responseId, FormDefinition? form, IReadOnlyDictionary<string, string> answers, params string[] keep)
    {
        var dir = System.IO.Path.Combine(Root, FolderName(responseId));
        if (!Directory.Exists(dir)) return;
        var used = MediaValue.ReferencedFiles(form, answers);
        foreach (var k in keep) used.Add(k);
        foreach (var f in Directory.GetFiles(dir))
        {
            var name = System.IO.Path.GetFileName(f);
            if (!used.Contains(name)) { try { File.Delete(f); } catch { } }
        }
        try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
    }

    public static void DeleteForResponse(int responseId)
    {
        try
        {
            var dir = System.IO.Path.Combine(Root, responseId.ToString());
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
    }

    public static void DeletePreview()
    {
        try
        {
            var dir = System.IO.Path.Combine(Root, PreviewFolder);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
    }

    /// <summary>Espaço usado por fotos e áudios (bytes) e quantidade de arquivos.</summary>
    public static (long Bytes, int Photos, int Audios) Usage()
    {
        long bytes = 0; int photos = 0, audios = 0;
        if (!Directory.Exists(Root)) return (0, 0, 0);
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            try { bytes += new FileInfo(f).Length; } catch { }
            if (f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) photos++;
            else if (f.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)) audios++;
        }
        return (bytes, photos, audios);
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{Math.Max(1, bytes / 1024)} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"
    };
}

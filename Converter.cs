using ImageMagick;

public static class Converter
{
    public static bool IsHeic(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif";

    // format: "png", "jpg" or "tiff". Returns the path written. Never overwrites a file.
    public static string Convert(string source, string? outputDir, string format)
    {
        // Force the HEIC decoder, so a different file type renamed to .heic is rejected
        // instead of being handed to whichever decoder matches its contents.
        var settings = new MagickReadSettings { Format = MagickFormat.Heic };
        using var image = new MagickImage(source, settings);

        // The decoder has already rotated the pixels, so stop viewers rotating them again.
        image.Orientation = Orientation.TopLeft;
        var exif = image.GetExifProfile();
        if (exif != null)
        {
            exif.SetValue(ExifTag.Orientation, (ushort)1);
            image.SetProfile(exif);
        }

        if (format == "jpg") { image.Format = MagickFormat.Jpeg; image.Quality = 95; }
        else if (format == "tiff") { image.Format = MagickFormat.Tiff; image.Settings.Compression = CompressionMethod.Zip; }
        else image.Format = MagickFormat.Png;

        var dir = outputDir ?? Path.GetDirectoryName(Path.GetFullPath(source))!;
        Directory.CreateDirectory(dir);
        var name = Path.GetFileNameWithoutExtension(source);
        var target = Path.Combine(dir, $"{name}.{format}");
        for (int i = 2; File.Exists(target); i++)
            target = Path.Combine(dir, $"{name} ({i}).{format}");

        var temp = target + ".part";
        try { image.Write(temp, image.Format); File.Move(temp, target); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return target;
    }
}

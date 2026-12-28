using ImageMagick;

public static class Converter
{
    // Names being written right now, so parallel conversions never pick the same one.
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase);
    public static bool IsHeic(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif";

    // format: "png", "jpg" or "tiff".
    // level: for PNG, ImageMagick's compression setting (45 is fast, 75 is smaller);
    // for JPG, the quality; for TIFF, 0 means no compression. Returns the path written. Never overwrites a file.
    public static string Convert(string source, string? outputDir, string format, int? level = null)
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

        if (format == "jpg") { image.Format = MagickFormat.Jpeg; image.Quality = (uint)(level ?? 95); }
        else if (format == "tiff")
        {
            image.Format = MagickFormat.Tiff;
            image.Settings.Compression = level == 0 ? CompressionMethod.NoCompression : CompressionMethod.Zip;
        }
        else { image.Format = MagickFormat.Png; image.Quality = (uint)(level ?? 45); }

        var dir = outputDir ?? Path.GetDirectoryName(Path.GetFullPath(source))!;
        Directory.CreateDirectory(dir);
        var name = Path.GetFileNameWithoutExtension(source);
        var target = Path.GetFullPath(Path.Combine(dir, $"{name}.{format}"));
        lock (Reserved)
        {
            for (int i = 2; File.Exists(target) || Reserved.Contains(target); i++)
                target = Path.GetFullPath(Path.Combine(dir, $"{name} ({i}).{format}"));
            Reserved.Add(target);
        }

        var temp = target + ".part";
        try { image.Write(temp, image.Format); File.Move(temp, target); }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            lock (Reserved) Reserved.Remove(target);
        }
        return target;
    }
}

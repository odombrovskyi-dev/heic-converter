using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Writes Google Takeout JSON metadata (date, location, description) into photos and videos.
// Existing metadata inside a file is never replaced. Writing is done by ExifTool.
public class GoogleMetadata
{
    record Sidecar(string Stem, string Number, string Title, int NameLength, long Taken, double Lat, double Lon, string Description);
    public record Change(string File, List<string> Tags, string What);

    static readonly string[] VideoTypes = { ".mp4", ".mov", ".m4v" };
    static readonly string[] MediaTypes = { ".jpg", ".jpeg", ".heic", ".heif", ".png", ".gif", ".tif", ".tiff", ".webp", ".dng", ".mp4", ".mov", ".m4v" };
    static readonly UTF8Encoding Utf8 = new(false);

    readonly string exifTool;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<Sidecar>> folders = new();

    public GoogleMetadata(string exifTool) => this.exifTool = exifTool;

    // Cancelling this also ends an ExifTool process that is still running.
    public CancellationToken Cancel { get; set; }

    // A hung ExifTool is ended after this long, so a job can never wait for it forever.
    public TimeSpan TimeLimit { get; set; } = TimeSpan.FromMinutes(5);

    public static bool IsMedia(string path) => MediaTypes.Contains(Path.GetExtension(path).ToLowerInvariant());

    // Looks next to the app, on the PATH and in the usual install folders.
    public static string? FindExifTool()
    {
        var name = OperatingSystem.IsWindows() ? "exiftool.exe" : "exiftool";
        var dirs = new List<string> { AppContext.BaseDirectory, Path.GetDirectoryName(Environment.ProcessPath) ?? "" };
        // The user and machine PATH are read fresh, because a PATH changed by an installer
        // is often missing from the one this app inherited when it was started.
        foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH", scope) ?? "").Split(Path.PathSeparator));
        if (OperatingSystem.IsWindows())
        {
            string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            dirs.Add(Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs", "ExifTool"));
            dirs.Add(Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "ExifTool"));
            dirs.Add(Path.Combine(Folder(Environment.SpecialFolder.ProgramFilesX86), "ExifTool"));
            dirs.Add(Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"));
        }
        return dirs.Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0)
            .Select(d => Path.Combine(d, name)).FirstOrDefault(System.IO.File.Exists);
    }

    static List<Sidecar> Load(string dir)
    {
        var list = new List<Sidecar>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(file, Utf8));
                var root = doc.RootElement;
                if (!root.TryGetProperty("photoTakenTime", out var time)) continue;
                var taken = long.Parse(time.GetProperty("timestamp").GetString()!, CultureInfo.InvariantCulture);
                double lat = 0, lon = 0;
                if (root.TryGetProperty("geoData", out var geo))
                {
                    lat = geo.GetProperty("latitude").GetDouble();
                    lon = geo.GetProperty("longitude").GetDouble();
                }
                var stem = Path.GetFileNameWithoutExtension(file);
                var number = "";
                var m = Regex.Match(stem, @"^(.*)(\(\d+\))$");
                if (m.Success) { stem = m.Groups[1].Value; number = m.Groups[2].Value; }
                // Remove ".supplemental-metadata", including shortened forms.
                var dot = stem.LastIndexOf('.');
                if (dot > 0)
                {
                    var tail = stem[(dot + 1)..];
                    var shortened = tail.Length > 0 && "supplemental-metadata".StartsWith(tail, StringComparison.OrdinalIgnoreCase) && stem[..dot].Contains('.');
                    if (shortened || tail.StartsWith("suppl", StringComparison.OrdinalIgnoreCase)) stem = stem[..dot];
                }
                list.Add(new Sidecar(stem, number,
                    root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    Path.GetFileName(file).Length, taken, lat, lon,
                    root.TryGetProperty("description", out var d) ? d.GetString() ?? "" : ""));
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException) { }
        }
        return list;
    }

    Sidecar? Find(string media)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(media))!;
        var list = folders.GetOrAdd(dir, Load);
        var ext = Path.GetExtension(media);
        var baseName = Path.GetFileNameWithoutExtension(media);
        var number = "";
        var m = Regex.Match(baseName, @"^(.*)(\(\d+\))$");
        if (m.Success) { baseName = m.Groups[1].Value; number = m.Groups[2].Value; }
        var names = new List<string> { baseName + ext };
        var edited = Regex.Match(baseName, "^(.*)-edit(ed|e)?$", RegexOptions.IgnoreCase);
        if (edited.Success) names.Add(edited.Groups[1].Value + ext);

        var same = list.Where(s => s.Number == number).ToList();
        const StringComparison ic = StringComparison.OrdinalIgnoreCase;
        foreach (var name in names)
        {
            var hit = same.Where(s => s.Stem.Equals(name, ic)).ToList();
            if (hit.Count == 0) hit = same.Where(s => s.Title.Equals(name, ic)).ToList();
            // Long names get cut off (about 46 characters before ".json").
            if (hit.Count == 0) hit = same.Where(s => s.NameLength >= 45 && name.StartsWith(s.Stem, ic)).ToList();
            // The video part of a Live Photo shares the photo's sidecar.
            if (hit.Count == 0 && VideoTypes.Contains(ext.ToLowerInvariant()))
                hit = same.Where(s => Path.GetFileNameWithoutExtension(s.Stem).Equals(baseName, ic)).ToList();
            if (hit.Count == 1) return hit[0];
        }
        return null;
    }

    (int Code, string Out, string Error) Run(IEnumerable<string> args)
    {
        Cancel.ThrowIfCancellationRequested();
        var argFile = Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllLines(argFile, args, Utf8);
            var start = new ProcessStartInfo(exifTool)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8,
            };
            foreach (var a in new[] { "-charset", "filename=utf8", "-@", argFile }) start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            limit.CancelAfter(TimeLimit);
            using var stop = limit.Token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Cancel.ThrowIfCancellationRequested();
            if (limit.IsCancellationRequested) throw new IOException("ExifTool did not finish in time and was ended.");
            return (process.ExitCode, output, error.Result);
        }
        finally { System.IO.File.Delete(argFile); }
    }

    // Works out what to add to "target", using the JSON file that belongs to "source".
    // Returns null when there is no matching JSON file.
    public Change? Plan(string target, string? source = null)
    {
        var side = Find(source ?? target);
        if (side == null) return null;

        var read = Run(new[] { "-json", "-n", "-q", "-api", "QuickTimeUTC", "-DateTimeOriginal", "-QuickTime:CreateDate",
                               "-GPSLatitude", "-Description", "-ImageDescription", target });
        if (read.Out.Trim().Length == 0) throw new IOException("ExifTool could not read the file. " + read.Error.Trim());
        using var doc = JsonDocument.Parse(read.Out);
        var have = doc.RootElement[0];
        bool Has(string tag) => have.TryGetProperty(tag, out var v) && v.ToString().Length > 0 && !v.ToString().StartsWith("0000");

        var video = VideoTypes.Contains(Path.GetExtension(target).ToLowerInvariant());
        var inv = CultureInfo.InvariantCulture;
        var taken = DateTimeOffset.FromUnixTimeSeconds(side.Taken).ToLocalTime();
        var local = taken.ToString("yyyy':'MM':'dd HH':'mm':'ss", inv);
        var offset = taken.ToString("zzz", inv);
        var tags = new List<string>();
        var what = new List<string>();

        if (video)
        {
            if (!Has("CreateDate")) { tags.Add($"-QuickTime:CreateDate={local}{offset}"); what.Add("date"); }
        }
        else if (!Has("DateTimeOriginal"))
        {
            tags.AddRange(new[] { $"-DateTimeOriginal={local}", $"-CreateDate={local}", $"-OffsetTimeOriginal={offset}" });
            what.Add("date");
        }

        if ((side.Lat != 0 || side.Lon != 0) && !Has("GPSLatitude"))
        {
            var lat = side.Lat.ToString(inv);
            var lon = side.Lon.ToString(inv);
            if (video) tags.Add($"-Keys:GPSCoordinates={lat}, {lon}");
            else tags.AddRange(new[] { $"-GPSLatitude={lat}", $"-GPSLatitudeRef={lat}", $"-GPSLongitude={lon}", $"-GPSLongitudeRef={lon}" });
            what.Add("location");
        }

        if (side.Description.Length > 0 && !Has("Description") && !Has("ImageDescription"))
        {
            var text = side.Description.Replace("&", "&amp;").Replace("\r", "").Replace("\n", "&#xa;");
            if (video) tags.Add($"-Keys:Description={text}");
            else tags.AddRange(new[] { $"-XMP-dc:Description={text}", $"-EXIF:ImageDescription={text}" });
            what.Add("description");
        }

        // The file's own date is set as well, for programs that sort by it.
        tags.Add($"-FileModifyDate={local}{offset}");
        if (OperatingSystem.IsWindows()) tags.Add($"-FileCreateDate={local}{offset}");
        what.Add("file date");
        return new Change(target, tags, string.Join(", ", what));
    }

    // With keepBackup, ExifTool keeps the original as "<name>_original".
    public void Apply(Change change, bool keepBackup)
    {
        var args = new List<string> { "-E", "-m", "-api", "QuickTimeUTC" };
        if (!keepBackup) args.Add("-overwrite_original");
        args.AddRange(change.Tags);
        args.Add(change.File);
        var leftover = change.File + "_exiftool_tmp";
        var hadLeftover = System.IO.File.Exists(leftover);
        (int Code, string Out, string Error) result;
        try { result = Run(args); }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            // A half-written temporary file would block the next run.
            if (!hadLeftover) System.IO.File.Delete(leftover);
            throw;
        }
        if (result.Code != 0) throw new IOException(result.Error.Trim());
    }
}

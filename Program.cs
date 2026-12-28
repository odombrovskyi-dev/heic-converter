using System.Drawing;
using System.Windows.Forms;

public class MainForm : Form
{
    // The compression choices for each format, in the order of the format list. The first is the default.
    static readonly (string Name, int Level)[][] Levels =
    {
        new[] { ("Fast compression", 45), ("Smaller files (slower)", 75) },
        new[] { ("Quality 95 (best)", 95), ("Quality 90", 90), ("Quality 80 (smallest)", 80) },
        new[] { ("Compressed", 1), ("Uncompressed (fastest, large)", 0) },
    };
    readonly ComboBox compression = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    readonly ListBox list = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true, SelectionMode = SelectionMode.MultiExtended };
    readonly ComboBox format = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 12 };
    readonly Label status = new() { Dock = DockStyle.Bottom, Height = 28, TextAlign = ContentAlignment.MiddleLeft, Text = "Drop HEIC photos or folders into the window." };
    readonly Button addFiles = new() { Text = "Add photos...", AutoSize = true };
    readonly Button addFolder = new() { Text = "Add folder...", AutoSize = true };
    readonly Button clear = new() { Text = "Clear", AutoSize = true };
    readonly Button convert = new() { Text = "Convert", Dock = DockStyle.Bottom, Height = 40 };
    readonly TextBox outputBox = new() { Dock = DockStyle.Fill, PlaceholderText = "Same folder as each original" };
    readonly Button browse = new() { Text = "Browse...", AutoSize = true };
    readonly Button google = new() { Text = "Add Google metadata to folder...", AutoSize = true };
    readonly CheckBox useJson = new() { Text = "Look for Google metadata (JSON) files and add them during conversion", AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(3, 4, 0, 4) };
    bool busy, closeWhenDone;
    CancellationTokenSource cancel = new();

    MainForm()
    {
        Text = "HEIC Converter";
        // The window and taskbar use the icon built into the .exe.
        if (Environment.ProcessPath is { } exe) Icon = Icon.ExtractAssociatedIcon(exe);
        ClientSize = new Size(640, 440);
        MinimumSize = new Size(560, 360);
        Padding = new Padding(10);
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AllowDrop = true;

        format.Items.AddRange(new object[] { "PNG (lossless)", "JPG (smaller)", "TIFF (lossless)" });
        format.SelectedIndexChanged += (_, _) =>
        {
            compression.Items.Clear();
            compression.Items.AddRange(Levels[format.SelectedIndex].Select(l => (object)l.Name).ToArray());
            compression.SelectedIndex = 0;
        };
        format.SelectedIndex = 0;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        top.Controls.AddRange(new Control[] { addFiles, addFolder, clear, google });
        var options = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        options.Controls.Add(format);
        options.Controls.Add(compression);

        var output = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3 };
        output.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        output.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        output.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outputBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        outputBox.Dock = DockStyle.None;
        output.Controls.Add(new Label { Text = "Output folder:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        output.Controls.Add(outputBox, 1, 0);
        output.Controls.Add(browse, 2, 0);

        Controls.Add(list);
        Controls.Add(top);
        Controls.Add(output);
        Controls.Add(options);
        Controls.Add(useJson);
        Controls.Add(progress);
        Controls.Add(status);
        Controls.Add(convert);

        addFiles.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Multiselect = true, Filter = "HEIC photos|*.heic;*.heif" };
            if (d.ShowDialog(this) == DialogResult.OK) Add(d.FileNames);
        };
        addFolder.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog();
            if (d.ShowDialog(this) == DialogResult.OK) Add(new[] { d.SelectedPath });
        };
        clear.Click += (_, _) => { list.Items.Clear(); progress.Value = 0; status.Text = "List cleared."; };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { Description = "Where should the converted photos go?", UseDescriptionForTitle = true };
            if (Directory.Exists(outputBox.Text.Trim())) d.InitialDirectory = outputBox.Text.Trim();
            if (d.ShowDialog(this) == DialogResult.OK) outputBox.Text = d.SelectedPath;
        };
        google.Click += async (_, _) => await UpdateFolder();
        // The same button stops a running job.
        convert.Click += async (_, _) => { if (busy) Stop(); else await ConvertAll(); };
        DragEnter += (_, e) => e.Effect = !busy && e.Data!.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (!busy && e.Data!.GetData(DataFormats.FileDrop) is string[] p) Add(p); };
        list.KeyDown += (_, e) =>
        {
            if (busy || e.KeyCode != Keys.Delete) return;
            foreach (var item in list.SelectedItems.Cast<object>().ToList()) list.Items.Remove(item);
        };
        // Closing while busy stops the job first, then closes, so no half-written files are left.
        FormClosing += (_, e) => { if (busy) { e.Cancel = true; closeWhenDone = true; Stop(); } };
    }

    void Add(IEnumerable<string> paths)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var path in paths)
        {
            var files = Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", options) : new[] { path };
            foreach (var file in files)
                if (Converter.IsHeic(file) && !list.Items.Contains(file)) list.Items.Add(file);
        }
        status.Text = $"{list.Items.Count} photo(s) ready.";
    }

    async Task ConvertAll()
    {
        var files = list.Items.Cast<string>().ToList();
        if (files.Count == 0) { status.Text = "Add some HEIC photos first."; return; }

        // An empty box means: save next to each original.
        string? outputDir = null;
        var typed = outputBox.Text.Trim().Trim('"');
        if (typed.Length > 0)
        {
            try
            {
                if (!Path.IsPathFullyQualified(typed)) throw new ArgumentException("Enter a full path, such as C:\\Photos\\Converted.");
                outputDir = Directory.CreateDirectory(typed).FullName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Can't use that output folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        GoogleMetadata? metadata = null;
        if (useJson.Checked && (metadata = CreateMetadata()) == null) return;

        var type = new[] { "png", "jpg", "tiff" }[format.SelectedIndex];
        var level = Levels[format.SelectedIndex][compression.SelectedIndex].Level;
        SetBusy(true);
        var converted = 0;
        progress.Maximum = files.Count;
        progress.Value = 0;
        var failed = new List<string>();
        var notes = new List<string>();
        // A few photos at once. Capped, because each large photo needs a lot of memory.
        var workers = Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
        using var slots = new SemaphoreSlim(workers);
        var running = new List<Task>();
        status.Text = $"Converting {files.Count} photo(s), up to {workers} at once...";

        // Runs on the window's thread between the awaits, so the list and counters are safe to change.
        async Task ConvertOne(string file)
        {
            try
            {
                var target = await Task.Run(() => Converter.Convert(file, outputDir, type, level));
                list.Items.Remove(file);
                converted++;
                if (metadata != null)
                {
                    try
                    {
                        var found = await Task.Run(() =>
                        {
                            var change = metadata.Plan(target, file);
                            if (change != null) metadata.Apply(change, keepBackup: false);
                            return change != null;
                        });
                        if (!found) notes.Add($"{Path.GetFileName(file)}: no matching JSON file");
                    }
                    catch (Exception ex) { notes.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
                }
            }
            catch (Exception ex) { failed.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
            finally
            {
                progress.Value++;
                if (!cancel.IsCancellationRequested) status.Text = $"Finished {progress.Value} of {files.Count}";
                slots.Release();
            }
        }

        foreach (var file in files)
        {
            await slots.WaitAsync();
            if (cancel.IsCancellationRequested) { slots.Release(); break; }
            running.Add(ConvertOne(file));
        }
        await Task.WhenAll(running);
        SetBusy(false);
        status.Text = $"{(cancel.IsCancellationRequested ? "Stopped" : "Done")}: {converted} converted, {failed.Count} failed.";
        if (closeWhenDone) return;
        if (notes.Count > 0)
            MessageBox.Show(this, string.Join("\n", notes.Take(10)), $"Converted, but {notes.Count} without Google details", MessageBoxButtons.OK, MessageBoxIcon.Information);
        if (failed.Count > 0)
            MessageBox.Show(this, string.Join("\n\n", failed.Take(10)), "Some photos could not be converted", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    GoogleMetadata? CreateMetadata()
    {
        var tool = GoogleMetadata.FindExifTool();
        if (tool != null) return new GoogleMetadata(tool);
        MessageBox.Show(this, "This needs ExifTool. Install it from exiftool.org, or run this in PowerShell and then restart the app:\n\nwinget install -e --id OliverBetz.ExifTool", "ExifTool not found", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return null;
    }

    // Updates photos and videos in place. Shows what would change and asks first.
    async Task UpdateFolder()
    {
        var metadata = CreateMetadata();
        if (metadata == null) return;
        using var d = new FolderBrowserDialog { Description = "Choose your unzipped Google export", UseDescriptionForTitle = true };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var folder = d.SelectedPath;

        SetBusy(true);
        metadata.Cancel = cancel.Token;
        var updated = 0;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            var files = await Task.Run(() => Directory.EnumerateFiles(folder, "*", options).TakeWhile(_ => !cancel.IsCancellationRequested).Where(GoogleMetadata.IsMedia).ToList());
            var changes = new List<GoogleMetadata.Change>();
            var problems = new List<string>();
            progress.Maximum = Math.Max(files.Count, 1);
            progress.Value = 0;
            foreach (var file in files)
            {
                cancel.Token.ThrowIfCancellationRequested();
                status.Text = $"Checking {progress.Value + 1} of {files.Count}: {Path.GetFileName(file)}";
                try
                {
                    var change = await Task.Run(() => metadata.Plan(file));
                    if (change != null) changes.Add(change);
                    else problems.Add($"No matching JSON file: {file}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { problems.Add($"{file}: {ex.Message}"); }
                progress.Value++;
            }

            cancel.Token.ThrowIfCancellationRequested();
            var question = $"{changes.Count} file(s) can be updated, {problems.Count} will be skipped.\n\nEach original is kept next to it as name_original. Continue?";
            if (changes.Count > 0 && MessageBox.Show(this, question, "Add Google metadata", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                progress.Maximum = changes.Count;
                progress.Value = 0;
                foreach (var change in changes)
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    status.Text = $"Updating {progress.Value + 1} of {changes.Count}: {Path.GetFileName(change.File)}";
                    try { await Task.Run(() => metadata.Apply(change, keepBackup: true)); updated++; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { problems.Add($"{change.File}: {ex.Message}"); }
                    progress.Value++;
                }
            }

            status.Text = $"Updated {updated} file(s), skipped {problems.Count}.";
            if (problems.Count > 0)
            {
                var log = Path.Combine(folder, "metadata-problems.txt");
                File.WriteAllLines(log, problems);
                status.Text += " See metadata-problems.txt in that folder.";
            }
        }
        catch (OperationCanceledException) { status.Text = $"Stopped: {updated} file(s) updated."; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not finish", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { SetBusy(false); }
    }

    void Stop()
    {
        cancel.Cancel();
        convert.Enabled = false;
        convert.Text = "Stopping...";
    }

    void SetBusy(bool value)
    {
        busy = value;
        if (value) { cancel.Dispose(); cancel = new CancellationTokenSource(); }
        convert.Text = value ? "Stop" : "Convert";
        convert.Enabled = true;
        foreach (var c in new Control[] { addFiles, addFolder, clear, format, compression, outputBox, browse, google, useJson }) c.Enabled = !value;
        if (!value && closeWhenDone) BeginInvoke(Close);
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        var form = new MainForm();
        // Files dragged onto the .exe icon arrive as arguments.
        form.Add(args);
        Application.Run(form);
    }
}

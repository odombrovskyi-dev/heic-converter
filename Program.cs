using System.Drawing;
using System.Windows.Forms;

public class MainForm : Form
{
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
    bool busy;

    MainForm()
    {
        Text = "HEIC Converter";
        ClientSize = new Size(640, 440);
        MinimumSize = new Size(560, 360);
        Padding = new Padding(10);
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AllowDrop = true;

        format.Items.AddRange(new object[] { "PNG (lossless)", "JPG (smaller, quality 95)", "TIFF (lossless)" });
        format.SelectedIndex = 0;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        top.Controls.AddRange(new Control[] { addFiles, addFolder, clear });
        var options = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        options.Controls.Add(format);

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
        convert.Click += async (_, _) => await ConvertAll();
        DragEnter += (_, e) => e.Effect = !busy && e.Data!.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (!busy && e.Data!.GetData(DataFormats.FileDrop) is string[] p) Add(p); };
        list.KeyDown += (_, e) =>
        {
            if (busy || e.KeyCode != Keys.Delete) return;
            foreach (var item in list.SelectedItems.Cast<object>().ToList()) list.Items.Remove(item);
        };
        FormClosing += (_, e) => { if (busy) { e.Cancel = true; status.Text = "Please wait for the conversion to finish."; } };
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

        var type = new[] { "png", "jpg", "tiff" }[format.SelectedIndex];
        SetBusy(true);
        progress.Maximum = files.Count;
        progress.Value = 0;
        var failed = new List<string>();
        foreach (var file in files)
        {
            status.Text = $"Converting {progress.Value + 1} of {files.Count}: {Path.GetFileName(file)}";
            try { await Task.Run(() => Converter.Convert(file, outputDir, type)); list.Items.Remove(file); }
            catch (Exception ex) { failed.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
            progress.Value++;
        }
        SetBusy(false);
        status.Text = $"Done: {files.Count - failed.Count} converted, {failed.Count} failed.";
        if (failed.Count > 0)
            MessageBox.Show(this, string.Join("\n\n", failed.Take(10)), "Some photos could not be converted", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void SetBusy(bool value)
    {
        busy = value;
        foreach (var c in new Control[] { addFiles, addFolder, clear, convert, format, outputBox, browse }) c.Enabled = !value;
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

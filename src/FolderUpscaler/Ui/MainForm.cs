using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FolderUpscaler.Core;
using FolderUpscaler.Core.Backends;
using FolderUpscaler.Settings;
using FolderUpscaler.Ui.Controls;

namespace FolderUpscaler.Ui;

internal sealed class MainForm : Form
{
    private const int MaxLogLines = 2000;
    private const string WorkersToolTip =
        "Auto uses multiple files/tiles in parallel (GPU=3, CPU=2). " +
        "1-64 workers are allowed; higher values use more RAM. GPU inference uses up to 4 DirectML sessions.";
    private const string ModelToolTip =
        "Real-ESRGAN x4plus is the embedded ONNX model: fast and faithful. " +
        "Kandinsky ImageSR 2.0 runs in a local Python sidecar: generative and slower, and needs " +
        @"sidecar\bootstrap.ps1 once.";
    private const string CreativityToolTip =
        "Kandinsky only. Higher values allow more invented detail; lower values stay closer to " +
        "the source image. Range 0 to 8.";

    private static readonly WorkerChoice[] WorkerChoices = CreateWorkerChoices();
    private static readonly BackendChoice[] BackendChoices =
    {
        new("Real-ESRGAN x4plus — fast, faithful", BackendKind.Esrgan),
        new("Kandinsky ImageSR 2.0 — generative, slower", BackendKind.Kandinsky),
    };

    private readonly AppSettings _settings;
    private readonly UiFonts _fonts = new();
    private readonly ToolTip _toolTip = new();
    private readonly Icon _formIcon;
    private readonly Image _headerImage;
    private readonly System.Windows.Forms.Timer _elapsedTimer;
    private readonly Stopwatch _runWatch = new();
    private readonly List<SegmentButton> _scaleButtons = new();

    private InputField _inputField = null!;
    private InputField _outputField = null!;
    private InputField _fileNamePattern = null!;
    private InputField _fileNameReplacement = null!;
    private Label _fileNameHint = null!;
    private RoundedButton _browseInput = null!;
    private RoundedButton _browseOutput = null!;
    private RoundedButton _startButton = null!;
    private RoundedButton _cancelButton = null!;
    private RoundedButton _openOutputButton = null!;
    private CheckBox _skipExisting = null!;
    private CheckBox _useGpu = null!;
    private CheckBox _downscaleToOriginal = null!;
    private Label _scaleLabel = null!;
    private ComboBox _modelCombo = null!;
    private NumericUpDown _creativityNumeric = null!;
    private Label _optionsHint = null!;
    private ComboBox _workersCombo = null!;
    private RoundedProgressBar _progressBar = null!;
    private Label _percentLabel = null!;
    private Label _currentFileLabel = null!;
    private Label _countsLabel = null!;
    private Label _statusLabel = null!;
    private Pill _modelPill = null!;
    private Pill _devicePill = null!;
    private RichTextBox _log = null!;

    private FolderUpscalerEngine? _engine;
    private CancellationTokenSource? _runCts;
    private Task? _activeRun;
    private bool _isRunning;
    private bool _allowClose;
    private bool _closePromptActive;
    private bool _suppressAutoSuggestion;
    private bool _updatingOutput;
    private bool _uiReady;
    private string? _autoOutput;
    private int _processedCount;
    private int _skippedCount;
    private int _failedCount;
    private int _activeCount;
    private int _logLineCount;
    private double _lastOverallFraction;

    public MainForm()
    {
        _settings = AppSettings.Load();
        _formIcon = AppInfo.LoadIcon(64);
        using (Icon headerIcon = AppInfo.LoadIcon(32))
        {
            _headerImage = headerIcon.ToBitmap();
        }

        _elapsedTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _elapsedTimer.Tick += ElapsedTimerOnTick;

        InitializeWindow();
        BuildUi();
        ApplySettings();
        InstallTooltips();

        FormClosing += MainFormOnFormClosing;
        FormClosed += (_, _) =>
        {
            _elapsedTimer.Stop();
            if (!_isRunning)
            {
                _engine?.Dispose();
                _engine = null;
            }
        };
        Shown += MainFormOnShown;

        AppendLogLine(
            $"{AppInfo.Title} {AppInfo.Version} ready. Choose a folder, then start.",
            Theme.LogAccent);
        _uiReady = true;
        LogBackendPrivacyNotice();
    }

    /// <summary>
    /// Logs the truthful local-processing notice for the selected backend. Real-ESRGAN never
    /// leaves the process; Kandinsky talks to a loopback sidecar, so the older "no network calls"
    /// wording would be misleading there.
    /// </summary>
    private void LogBackendPrivacyNotice()
    {
        AppendLogLine(
            SelectedBackend == BackendKind.Kandinsky
                ? "Inference runs in a local sidecar on this PC. No uploads, no telemetry."
                : "Model runs locally. No uploads, no network calls, no telemetry.",
            Theme.LogMuted);
    }

    private void InitializeWindow()
    {
        SuspendLayout();

        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        Font = _fonts.Body;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Text = AppInfo.Title;
        Size = new Size(1000, 1016);
        MinimumSize = new Size(880, 884);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = _formIcon;
        DoubleBuffered = true;
        KeyPreview = true;

        ResumeLayout(performLayout: false);
    }

    private void BuildUi()
    {
        SuspendLayout();

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(18, 16, 18, 12),
            Margin = Padding.Empty,
        };

        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // header
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 158F)); // folders
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 146F)); // options
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 118F)); // file names
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F)); // actions
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 128F)); // progress
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F)); // log
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F)); // footer

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildFoldersCard(), 0, 1);
        root.Controls.Add(BuildOptionsCard(), 0, 2);
        root.Controls.Add(BuildFileNamesCard(), 0, 3);
        root.Controls.Add(BuildActions(), 0, 4);
        root.Controls.Add(BuildProgressCard(), 0, 5);
        root.Controls.Add(BuildLogCard(), 0, 6);
        root.Controls.Add(BuildFooter(), 0, 7);

        Controls.Add(root);
        AcceptButton = _startButton;
        CancelButton = _cancelButton;

        ResumeLayout(performLayout: true);
    }

    private Control BuildHeader()
    {
        var header = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 12),
        };

        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var iconBox = new PictureBox
        {
            Image = _headerImage,
            Size = new Size(46, 46),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 3, 12, 0),
            TabStop = false,
            AccessibleRole = AccessibleRole.Graphic,
            AccessibleName = $"{AppInfo.Title} logo",
        };

        var textStack = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
        };

        var title = new Label
        {
            AutoSize = true,
            Font = _fonts.Title,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Text = AppInfo.Title,
            Margin = Padding.Empty,
        };

        var subtitle = new Label
        {
            AutoSize = true,
            Font = _fonts.Subtitle,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = AppInfo.Subtitle,
            Margin = new Padding(0, 2, 0, 0),
        };

        textStack.Controls.Add(title, 0, 0);
        textStack.Controls.Add(subtitle, 0, 1);

        var version = new Label
        {
            AutoSize = true,
            Font = _fonts.Small,
            ForeColor = Theme.Faint,
            BackColor = Color.Transparent,
            Text = $"{AppInfo.VersionLabel}  ·  x64",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Margin = new Padding(12, 7, 2, 0),
        };

        header.Controls.Add(iconBox, 0, 0);
        header.Controls.Add(textStack, 1, 0);
        header.Controls.Add(version, 2, 0);
        return header;
    }

    private Control BuildFoldersCard()
    {
        RoundedPanel card = CreateCard(148);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 3,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));

        Label title = CreateCardTitle("Folders");
        grid.Controls.Add(title, 0, 0);
        grid.SetColumnSpan(title, 3);

        Label inputLabel = CreateFieldLabel("Input folder");
        _inputField = new InputField
        {
            Dock = DockStyle.Fill,
            Font = _fonts.Body,
            Margin = new Padding(0, 2, 10, 2),
            PlaceholderText = @"C:\Photos",
            AccessibleName = "Input folder path",
        };
        _inputField.InnerTextBox.AccessibleDescription =
            "Folder containing images to upscale. You can also drag a folder here.";

        _browseInput = CreateSecondaryButton("Browse...", 84, 34);
        _browseInput.Margin = new Padding(0, 3, 0, 3);
        _browseInput.AccessibleName = "Browse for input folder";

        Label outputLabel = CreateFieldLabel("Output folder");
        _outputField = new InputField
        {
            Dock = DockStyle.Fill,
            Font = _fonts.Body,
            Margin = new Padding(0, 2, 10, 2),
            PlaceholderText = @"C:\Photos_upscaled",
            AccessibleName = "Output folder path",
        };
        _outputField.InnerTextBox.AccessibleDescription =
            "Folder that receives upscaled images. You can also drag a folder here.";

        _browseOutput = CreateSecondaryButton("Browse...", 84, 34);
        _browseOutput.Margin = new Padding(0, 3, 0, 3);
        _browseOutput.AccessibleName = "Browse for output folder";

        var hint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 18,
            Font = _fonts.Small,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = "Subfolders are mirrored; extensions and formats are preserved. Use File names to adjust output names.",
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = new Padding(0, 4, 0, 0),
        };

        grid.Controls.Add(inputLabel, 0, 1);
        grid.Controls.Add(_inputField, 1, 1);
        grid.Controls.Add(_browseInput, 2, 1);
        grid.Controls.Add(outputLabel, 0, 2);
        grid.Controls.Add(_outputField, 1, 2);
        grid.Controls.Add(_browseOutput, 2, 2);
        grid.Controls.Add(hint, 0, 3);
        grid.SetColumnSpan(hint, 3);

        card.Controls.Add(grid);

        _inputField.TextChanged += (_, _) => InputTextChanged();
        _outputField.TextChanged += (_, _) => OutputTextChanged();
        _inputField.FolderDropped += _ => _inputField.InnerTextBox.Focus();
        _outputField.FolderDropped += _ => _outputField.InnerTextBox.Focus();
        _browseInput.Click += (_, _) => BrowseForInput();
        _browseOutput.Click += (_, _) => BrowseForOutput();

        return card;
    }

    private Control BuildOptionsCard()
    {
        RoundedPanel card = CreateCard(136);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 18F));

        Label title = CreateCardTitle("Options");
        grid.Controls.Add(title, 0, 0);

        var upperRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        upperRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        upperRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        upperRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        upperRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var scaleLine = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            BackColor = Theme.Card,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        _scaleLabel = new Label
        {
            AutoSize = true,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Text = "Scale",
            Margin = new Padding(0, 9, 8, 0),
        };

        scaleLine.Controls.Add(_scaleLabel);
        foreach (int scale in new[] { 2, 3, 4 })
        {
            var segment = new SegmentButton
            {
                Text = $"{scale}x",
                Tag = scale,
                Font = _fonts.SmallMedium,
                Margin = new Padding(0, 2, 6, 0),
                AccessibleName = $"{scale}x upscale",
            };
            _scaleButtons.Add(segment);
            scaleLine.Controls.Add(segment);
        }

        var backendRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = Theme.Card,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(16, 0, 0, 0),
            Padding = Padding.Empty,
        };

        var modelLabel = new Label
        {
            AutoSize = true,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Text = "Model",
            Margin = new Padding(0, 9, 8, 0),
        };

        _modelCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Theme.Card,
            Width = 330,
            Margin = new Padding(0, 5, 0, 0),
            AccessibleName = "Super-resolution model",
            AccessibleDescription = ModelToolTip,
        };

        foreach (BackendChoice choice in BackendChoices)
        {
            _modelCombo.Items.Add(choice);
        }

        _modelCombo.SelectedIndex = 0;

        var workers = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Card,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(18, 0, 0, 0),
            Padding = Padding.Empty,
        };

        var workersLabel = new Label
        {
            AutoSize = true,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Text = "Workers",
            Margin = new Padding(0, 9, 8, 0),
        };

        _workersCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Theme.Card,
            Width = 64,
            Margin = new Padding(0, 6, 0, 0),
            AccessibleName = "Workers",
            AccessibleDescription = WorkersToolTip,
        };

        foreach (WorkerChoice choice in WorkerChoices)
        {
            _workersCombo.Items.Add(choice);
        }

        _workersCombo.SelectedIndex = 0;

        backendRow.Controls.Add(modelLabel);
        backendRow.Controls.Add(_modelCombo);
        backendRow.Controls.Add(workersLabel);
        backendRow.Controls.Add(_workersCombo);

        upperRow.Controls.Add(scaleLine, 0, 0);
        upperRow.Controls.Add(
            new Panel { BackColor = Theme.Card, Margin = Padding.Empty },
            1,
            0);
        upperRow.Controls.Add(backendRow, 2, 0);
        grid.Controls.Add(upperRow, 0, 1);

        var lowerRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        lowerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        lowerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        lowerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        lowerRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var optionsLine = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            BackColor = Theme.Card,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        _skipExisting = new CheckBox
        {
            AutoSize = true,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Theme.Card,
            Text = "Skip files that already exist",
            Checked = true,
            Margin = new Padding(0, 8, 22, 0),
            AccessibleName = "Skip files that already exist",
        };

        _useGpu = new CheckBox
        {
            AutoSize = true,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Theme.Card,
            Text = "Use GPU (DirectML)",
            Checked = true,
            Margin = new Padding(0, 8, 22, 0),
            AccessibleName = "Use GPU with DirectML",
        };

        _downscaleToOriginal = new CheckBox
        {
            AutoSize = true,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Theme.Card,
            Text = "Downscale to Original Resolution",
            Checked = false,
            Margin = new Padding(0, 8, 0, 0),
            AccessibleName = "Downscale to Original Resolution",
            AccessibleDescription =
                "Runs the native 4x model, then downscales the output back to the source image's " +
                "original width and height. The Scale selection is ignored.",
        };
        _downscaleToOriginal.CheckedChanged += (_, _) =>
        {
            UpdateScaleAvailability();
            UpdateBackendControls();
        };

        optionsLine.Controls.Add(_skipExisting);
        optionsLine.Controls.Add(_useGpu);
        optionsLine.Controls.Add(_downscaleToOriginal);

        var creativity = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = Theme.Card,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(16, 0, 0, 0),
            Padding = Padding.Empty,
        };

        var creativityLabel = new Label
        {
            AutoSize = true,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Text = "Creativity (0–8)",
            Margin = new Padding(0, 9, 8, 0),
        };

        _creativityNumeric = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 8,
            Value = 4,
            Width = 52,
            Font = _fonts.Body,
            ForeColor = Theme.Text,
            BackColor = Theme.Card,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = HorizontalAlignment.Center,
            Margin = new Padding(0, 5, 0, 0),
            AccessibleName = "Kandinsky creativity (0 to 8)",
            AccessibleDescription = CreativityToolTip,
        };

        creativity.Controls.Add(creativityLabel);
        creativity.Controls.Add(_creativityNumeric);

        lowerRow.Controls.Add(optionsLine, 0, 0);
        lowerRow.Controls.Add(
            new Panel { BackColor = Theme.Card, Margin = Padding.Empty },
            1,
            0);
        lowerRow.Controls.Add(creativity, 2, 0);
        grid.Controls.Add(lowerRow, 0, 2);

        _optionsHint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = _fonts.Small,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = string.Empty,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = new Padding(0, 2, 0, 0),
        };
        grid.Controls.Add(_optionsHint, 0, 3);

        card.Controls.Add(grid);

        _modelCombo.SelectedIndexChanged += (_, _) => ModelSelectionChanged();
        UpdateScaleAvailability();
        UpdateBackendControls();
        return card;
    }

    private Control BuildFileNamesCard()
    {
        RoundedPanel card = CreateCard(108);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 4,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));

        Label title = CreateCardTitle("File names");
        grid.Controls.Add(title, 0, 0);
        grid.SetColumnSpan(title, 4);

        Label findLabel = CreateFieldLabel("Find (regex)");
        _fileNamePattern = new InputField
        {
            Dock = DockStyle.Fill,
            Font = _fonts.Body,
            Margin = new Padding(0, 2, 18, 2),
            PlaceholderText = @"^Item\s+",
            AllowFolderDrop = false,
            AccessibleName = "File name find pattern",
        };
        _fileNamePattern.InnerTextBox.AccessibleDescription =
            "Optional .NET regular expression matched against each output file name " +
            "without its extension. The extension is preserved.";

        Label replaceLabel = CreateFieldLabel("Replace with");
        _fileNameReplacement = new InputField
        {
            Dock = DockStyle.Fill,
            Font = _fonts.Body,
            Margin = new Padding(0, 2, 0, 2),
            PlaceholderText = "(leave empty to delete the match)",
            AllowFolderDrop = false,
            AccessibleName = "File name replacement",
        };
        _fileNameReplacement.InnerTextBox.AccessibleDescription =
            "Replacement text for the file name pattern. Leave it empty to delete the " +
            "matched text. Supports .NET substitutions such as $1 and ${name}.";

        _fileNameHint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 18,
            Font = _fonts.Small,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = "Optional. Applies to the file name without its extension; extensions are preserved.",
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = new Padding(0, 2, 0, 0),
        };

        grid.Controls.Add(findLabel, 0, 1);
        grid.Controls.Add(_fileNamePattern, 1, 1);
        grid.Controls.Add(replaceLabel, 2, 1);
        grid.Controls.Add(_fileNameReplacement, 3, 1);
        grid.Controls.Add(_fileNameHint, 0, 2);
        grid.SetColumnSpan(_fileNameHint, 4);

        card.Controls.Add(grid);

        _fileNamePattern.TextChanged += (_, _) => UpdateFileNamePreview();
        _fileNameReplacement.TextChanged += (_, _) => UpdateFileNamePreview();

        return card;
    }

    private void UpdateFileNamePreview()
    {
        const string sample = "Item 0x12345.png";
        string pattern = _fileNamePattern.Text;
        if (pattern.Length == 0)
        {
            SetFileNameHint(
                "Optional. Applies to the file name without its extension; extensions are preserved.",
                Theme.Muted);
            return;
        }

        Regex regex;
        try
        {
            regex = new Regex(
                pattern,
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException exception)
        {
            SetFileNameHint($"Invalid pattern: {exception.Message}", Theme.Error);
            return;
        }

        string result;
        try
        {
            result = regex.Replace(
                Path.GetFileNameWithoutExtension(sample),
                _fileNameReplacement.Text);
        }
        catch (RegexMatchTimeoutException)
        {
            SetFileNameHint(
                "Invalid pattern: matching took too long; simplify the pattern.",
                Theme.Error);
            return;
        }

        if (result.Length == 0)
        {
            SetFileNameHint(
                "The replacement removes the entire file name; keep at least one character.",
                Theme.Error);
            return;
        }

        int invalidIndex = result.IndexOfAny(Path.GetInvalidFileNameChars());
        if (invalidIndex >= 0)
        {
            char invalid = result[invalidIndex];
            SetFileNameHint(
                $"The replacement produces '{invalid}', which is not allowed in file names.",
                Theme.Error);
            return;
        }

        SetFileNameHint(
            $"Example: {sample} -> {result}{Path.GetExtension(sample)}",
            Theme.Accent);
    }

    private void SetFileNameHint(string text, Color color)
    {
        _fileNameHint.Text = text;
        _fileNameHint.ForeColor = color;
        _toolTip.SetToolTip(_fileNameHint, text);
    }

    private Control BuildActions()
    {
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 4,
            RowCount = 1,
            Height = 46,
            Margin = new Padding(0, 0, 0, 10),
            Padding = Padding.Empty,
        };

        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184F));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112F));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 172F));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _startButton = new RoundedButton
        {
            Text = "Start upscaling",
            Primary = true,
            SurroundColor = Theme.Background,
            Font = _fonts.Button,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 1, 10, 1),
            AccessibleName = "Start upscaling",
        };

        _cancelButton = new RoundedButton
        {
            Text = "Cancel",
            Primary = false,
            SurroundColor = Theme.Background,
            Font = _fonts.Button,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 1, 10, 1),
            Enabled = false,
            AccessibleName = "Cancel the current upscale",
        };

        _openOutputButton = new RoundedButton
        {
            Text = "Open output folder",
            Primary = false,
            SurroundColor = Theme.Background,
            Font = _fonts.Button,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 1, 0, 1),
            Enabled = false,
            AccessibleName = "Open output folder",
        };

        actions.Controls.Add(_startButton, 0, 0);
        actions.Controls.Add(_cancelButton, 1, 0);
        actions.Controls.Add(new Panel { BackColor = Theme.Background, Margin = Padding.Empty }, 2, 0);
        actions.Controls.Add(_openOutputButton, 3, 0);

        _startButton.Click += (_, _) => StartClicked();
        _cancelButton.Click += (_, _) => RequestCancel();
        _openOutputButton.Click += (_, _) => OpenOutputFolder();
        return actions;
    }

    private Control BuildProgressCard()
    {
        RoundedPanel card = CreateCard(118);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Label title = CreateCardTitle("Progress");
        _percentLabel = new Label
        {
            AutoSize = true,
            Font = _fonts.Percent,
            ForeColor = Theme.Accent,
            BackColor = Color.Transparent,
            Text = "0%",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Margin = new Padding(8, 0, 0, 0),
            AccessibleName = "Overall progress percentage",
        };
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(_percentLabel, 1, 0);
        grid.Controls.Add(header, 0, 0);

        var fileRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250F));
        fileRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _currentFileLabel = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 18,
            Font = _fonts.Small,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = "No file in progress",
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = Padding.Empty,
            AccessibleName = "Current file",
        };

        _statusLabel = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 18,
            Font = _fonts.SmallMedium,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = "Ready",
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true,
            Margin = new Padding(12, 0, 0, 0),
            AccessibleName = "Status",
        };

        fileRow.Controls.Add(_currentFileLabel, 0, 0);
        fileRow.Controls.Add(_statusLabel, 1, 0);
        grid.Controls.Add(fileRow, 0, 1);

        _progressBar = new RoundedProgressBar
        {
            Dock = DockStyle.Fill,
            Height = 10,
            Margin = new Padding(0, 7, 0, 7),
            AccessibleName = "Overall upscale progress",
        };
        grid.Controls.Add(_progressBar, 0, 2);

        _countsLabel = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 18,
            Font = _fonts.Small,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = "Processed 0    Skipped 0    Failed 0    Active 0    Elapsed 00:00",
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = Padding.Empty,
        };
        grid.Controls.Add(_countsLabel, 0, 3);

        card.Controls.Add(grid);
        return card;
    }

    private Control BuildLogCard()
    {
        RoundedPanel card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.MinimumSize = new Size(0, 150);
        card.Margin = new Padding(0, 0, 0, 8);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Card,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Label title = CreateCardTitle("Log");
        header.Controls.Add(title, 0, 0);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Theme.Card,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        var copyButton = CreateSecondaryButton("Copy", 58, 24);
        copyButton.Font = _fonts.SmallButton;
        copyButton.Margin = new Padding(0, 0, 6, 0);
        copyButton.AccessibleName = "Copy log to clipboard";
        copyButton.Click += (_, _) => CopyLog();

        var clearButton = CreateSecondaryButton("Clear", 58, 24);
        clearButton.Font = _fonts.SmallButton;
        clearButton.Margin = Padding.Empty;
        clearButton.AccessibleName = "Clear log";
        clearButton.Click += (_, _) => ClearLog();

        buttons.Controls.Add(copyButton);
        buttons.Controls.Add(clearButton);
        header.Controls.Add(buttons, 1, 0);
        grid.Controls.Add(header, 0, 0);

        var logHost = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = Theme.LogBackground,
            BorderColor = Theme.LogBackground,
            Radius = 9,
            Padding = new Padding(10, 8, 10, 8),
            BackColor = Theme.Card,
            Margin = new Padding(0, 5, 0, 0),
        };

        _log = new RichTextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.LogBackground,
            ForeColor = Theme.LogText,
            Font = _fonts.Mono,
            ReadOnly = true,
            DetectUrls = false,
            HideSelection = false,
            WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            ShortcutsEnabled = true,
            Margin = Padding.Empty,
            AccessibleName = "Upscaling log",
        };

        logHost.Controls.Add(_log);
        grid.Controls.Add(logHost, 0, 1);
        card.Controls.Add(grid);
        return card;
    }

    private Control BuildFooter()
    {
        var footer = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var badges = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Theme.Background,
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        _modelPill = new Pill
        {
            Font = _fonts.Badge,
            Text = $"{AppInfo.BackendDisplayName(BackendKind.Esrgan)}  ·  On-device",
            FillColor = Theme.AccentSoft,
            BorderColor = Color.FromArgb(0xC7, 0xD2, 0xFE),
            TextColor = Color.FromArgb(0x37, 0x30, 0xA3),
            Margin = new Padding(0, 2, 8, 0),
            AccessibleName = $"Model: {AppInfo.BackendDisplayName(BackendKind.Esrgan)}, on-device",
        };

        _devicePill = new Pill
        {
            Font = _fonts.Badge,
            Text = "Model not loaded",
            FillColor = Color.FromArgb(0xF8, 0xFA, 0xFC),
            BorderColor = Theme.Border,
            TextColor = Theme.Muted,
            Margin = new Padding(0, 2, 0, 0),
            AccessibleName = "Execution mode",
        };

        badges.Controls.Add(_modelPill);
        badges.Controls.Add(_devicePill);

        var aboutLink = new LinkLabel
        {
            AutoSize = true,
            Font = _fonts.Small,
            LinkColor = Theme.Accent,
            ActiveLinkColor = Theme.AccentDark,
            VisitedLinkColor = Theme.Accent,
            LinkBehavior = LinkBehavior.HoverUnderline,
            Text = "About && licenses",
            Anchor = AnchorStyles.Right,
            Margin = new Padding(12, 7, 2, 0),
            TabStop = true,
            AccessibleName = "About and licenses",
        };
        aboutLink.LinkClicked += (_, _) => ShowAbout();
        aboutLink.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode is Keys.Enter or Keys.Space)
            {
                eventArgs.SuppressKeyPress = true;
                ShowAbout();
            }
        };

        footer.Controls.Add(badges, 0, 0);
        footer.Controls.Add(aboutLink, 1, 0);
        return footer;
    }

    private void ApplySettings()
    {
        _suppressAutoSuggestion = true;

        _inputField.Text = _settings.InputFolder ?? string.Empty;
        _outputField.Text = _settings.OutputFolder ?? string.Empty;
        _fileNamePattern.Text = _settings.FileNamePattern ?? string.Empty;
        _fileNameReplacement.Text = _settings.FileNameReplacement ?? string.Empty;
        _skipExisting.Checked = _settings.SkipExisting;
        _useGpu.Checked = _settings.UseGpu;
        _downscaleToOriginal.Checked = _settings.DownscaleToOriginal;
        SelectWorkers(_settings.Workers);
        _creativityNumeric.Value = Math.Clamp(_settings.Creativity, 0, 8);
        SelectBackend(_settings.Backend);

        SegmentButton? selected = _scaleButtons.FirstOrDefault(
            button => button.Tag is int scale && scale == _settings.Scale);
        selected ??= _scaleButtons.FirstOrDefault(button => button.Tag is 4);
        if (selected is not null)
        {
            selected.Checked = true;
        }

        _suppressAutoSuggestion = false;
        _autoOutput = null;
        UpdateFileNamePreview();
        UpdateScaleAvailability();
        UpdateBackendControls();
        UpdateModelPill();

        if (string.IsNullOrWhiteSpace(_outputField.Text) &&
            !string.IsNullOrWhiteSpace(_inputField.Text))
        {
            UpdateSuggestedOutput();
        }

        RestoreWindowBounds();
        UpdateOpenOutputState();
    }

    private void RestoreWindowBounds()
    {
        int width = _settings.WindowWidth;
        int height = _settings.WindowHeight;
        if (width >= MinimumSize.Width && height >= MinimumSize.Height)
        {
            Size = new Size(width, height);
        }

        if (_settings.WindowX != int.MinValue && _settings.WindowY != int.MinValue)
        {
            var saved = new Rectangle(
                _settings.WindowX,
                _settings.WindowY,
                Width,
                Height);

            bool visible = Screen.AllScreens.Any(
                screen => screen.WorkingArea.IntersectsWith(saved));
            if (visible)
            {
                StartPosition = FormStartPosition.Manual;
                Location = saved.Location;
            }
        }

        if (_settings.Maximized)
        {
            WindowState = FormWindowState.Maximized;
        }
    }

    private void InstallTooltips()
    {
        _toolTip.AutoPopDelay = 15000;
        _toolTip.InitialDelay = 500;
        _toolTip.ReshowDelay = 100;
        _toolTip.ShowAlways = true;

        _toolTip.SetToolTip(_inputField, "Type a path or drag a folder here. Subfolders are included.");
        _toolTip.SetToolTip(_outputField, "Type a path or drag a folder here. It is created if needed.");
        _toolTip.SetToolTip(
            _fileNamePattern,
            "Optional .NET regular expression applied to each output file's base name " +
            @"(the part before the extension). Example: ^Item\s+ turns " +
            "'Item 0x12345.png' into '0x12345.png'. Extensions are preserved.");
        _toolTip.SetToolTip(
            _fileNameReplacement,
            "Replacement text for the matched part of the file name. Leave empty to delete " +
            "the match. Supports .NET substitutions such as $1 and ${name}.");
        _toolTip.SetToolTip(_browseInput, "Choose the folder containing images to upscale.");
        _toolTip.SetToolTip(_browseOutput, "Choose where upscaled images are written.");
        _toolTip.SetToolTip(_startButton, "Start the batch. The model loads on the first run.");
        _toolTip.SetToolTip(_cancelButton, "Stop after the current tile. Files already saved are kept.");
        _toolTip.SetToolTip(_openOutputButton, "Open the output folder in Explorer.");
        _toolTip.SetToolTip(_skipExisting, "Leave files untouched when the destination already has that name.");
        _toolTip.SetToolTip(
            _downscaleToOriginal,
            "Run the native 4x model, then downscale each result back to the image's original " +
            "width and height. This produces a clearer version at the original resolution. " +
            "The Scale selection is ignored while this is checked.");
        _toolTip.SetToolTip(_workersCombo, WorkersToolTip);
        _toolTip.SetToolTip(_modelCombo, ModelToolTip);
        _toolTip.SetToolTip(_creativityNumeric, CreativityToolTip);
        _toolTip.SetToolTip(_log, "Timestamped engine output. Select text and press Ctrl+C to copy.");
        UpdateScaleTooltips();
    }

    private void MainFormOnShown(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_inputField.Text))
        {
            _inputField.InnerTextBox.Focus();
        }
        else
        {
            _startButton.Focus();
        }
    }

    private async void StartClicked()
    {
        if (_isRunning || _closePromptActive)
        {
            return;
        }

        if (!TryBuildRequest(out BatchRequest? request, out Control? focus, out string? error))
        {
            ShowValidationError(error!, focus);
            return;
        }

        SaveSettingsFromForm();

        var cancellation = new CancellationTokenSource();
        _runCts = cancellation;
        _runWatch.Restart();
        _elapsedTimer.Start();
        ResetProgressForRun();
        SetRunningState(true);
        string workersLabel = request!.Workers == 0
            ? "Auto"
            : request.Workers.ToString(CultureInfo.InvariantCulture);
        string workersNoun = request.Workers == 1 ? "worker" : "workers";
        string outputDescription = request.DownscaleToOriginal
            ? "original-resolution (native 4x -> 1x)"
            : $"{request.Scale}x";
        string backendDescription = request.Backend == BackendKind.Kandinsky
            ? $"{AppInfo.BackendDisplayName(request.Backend)} via the local Python sidecar " +
              $"(creativity {request.Creativity})."
            : $"{AppInfo.BackendDisplayName(request.Backend)} on " +
              (request.UseGpu ? "GPU (DirectML, CPU fallback)." : "CPU.");
        AppendLogLine(
            $"Starting {outputDescription} batch with {workersLabel} {workersNoun} using " +
            backendDescription,
            Theme.LogAccent);

        Task run = RunBatchAsync(request, cancellation);
        _activeRun = run;
        try
        {
            await run;
        }
        catch (Exception exception)
        {
            HandleRunFailure(exception);
        }
    }

    private async Task RunBatchAsync(BatchRequest request, CancellationTokenSource cancellation)
    {
        BatchResult? result = null;
        Exception? error = null;
        bool cancelledByException = false;

        try
        {
            _engine ??= new FolderUpscalerEngine();
            var progress = new Progress<BatchProgress>(OnProgress);
            var log = new Progress<string>(OnEngineLog);
            result = await _engine.UpscaleFolderAsync(request, progress, log, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            cancelledByException = true;
        }
        catch (Exception exception)
        {
            error = exception;
        }
        finally
        {
            _runWatch.Stop();
            _elapsedTimer.Stop();
            CompleteRun(request, result, error, cancelledByException);
            cancellation.Dispose();
            if (ReferenceEquals(_runCts, cancellation))
            {
                _runCts = null;
            }

            _activeRun = null;
        }
    }

    private void OnProgress(BatchProgress progress)
    {
        if (IsDisposed || !_isRunning)
        {
            return;
        }

        _processedCount = progress.CompletedFiles;
        _skippedCount = progress.SkippedFiles;
        _failedCount = progress.FailedFiles;
        _activeCount = progress.ActiveFiles;
        _lastOverallFraction = progress.OverallFraction;

        _progressBar.Value = progress.OverallFraction;
        _percentLabel.Text = $"{Math.Round(progress.OverallFraction * 100d):0}%";
        UpdateCountsLabel(progress.Elapsed);

        if (!string.IsNullOrWhiteSpace(progress.CurrentFile))
        {
            _currentFileLabel.Text = progress.ActiveFiles > 1
                ? progress.CurrentFile
                : $"Current: {progress.CurrentFile}";
            bool cancelling = _runCts?.IsCancellationRequested ?? false;
            if (!cancelling &&
                (_statusLabel.Text.StartsWith("Starting", StringComparison.Ordinal) ||
                 _statusLabel.Text.StartsWith("Loading", StringComparison.Ordinal)))
            {
                SetStatus("Upscaling...", Theme.Accent);
            }
        }
        else if (progress.TotalFiles > 0 &&
                 _statusLabel.Text.StartsWith("Starting", StringComparison.Ordinal))
        {
            _currentFileLabel.Text = "Scanning input folder...";
        }
    }

    private void OnEngineLog(string message)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        AppendLogLine(message, ClassifyLogLine(message));

        if (!_isRunning)
        {
            return;
        }

        if (message.StartsWith("GPU requested, but DirectML is unavailable", StringComparison.OrdinalIgnoreCase))
        {
            SetDevicePill(
                "CPU (GPU unavailable)",
                Theme.WarningSoft,
                Color.FromArgb(0xB4, 0x53, 0x09),
                Color.FromArgb(0xFD, 0xE6, 0x8A));
        }

        if (message.Contains("ready on", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Using cached", StringComparison.OrdinalIgnoreCase))
        {
            if (message.Contains("Kandinsky", StringComparison.OrdinalIgnoreCase))
            {
                string mode = ReadBackendMode(message) ?? "CPU";
                if (mode.Contains("CUDA", StringComparison.OrdinalIgnoreCase))
                {
                    SetDevicePill(
                        mode,
                        Theme.SuccessSoft,
                        Color.FromArgb(0x04, 0x78, 0x57),
                        Color.FromArgb(0xA7, 0xF3, 0xD0));
                }
                else
                {
                    SetDevicePill(
                        "CPU",
                        Color.FromArgb(0xF8, 0xFA, 0xFC),
                        Theme.Muted,
                        Theme.Border);
                }
            }
            else if (message.Contains("on GPU", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("GPU (DirectML", StringComparison.OrdinalIgnoreCase))
            {
                SetDevicePill(
                    "GPU · DirectML",
                    Theme.SuccessSoft,
                    Color.FromArgb(0x04, 0x78, 0x57),
                    Color.FromArgb(0xA7, 0xF3, 0xD0));
            }
            else if (message.Contains("on CPU", StringComparison.OrdinalIgnoreCase))
            {
                SetDevicePill(
                    "CPU",
                    Color.FromArgb(0xF8, 0xFA, 0xFC),
                    Theme.Muted,
                    Theme.Border);
            }

            if (_statusLabel.Text.StartsWith("Starting", StringComparison.Ordinal) ||
                _statusLabel.Text.StartsWith("Loading", StringComparison.Ordinal))
            {
                SetStatus("Upscaling...", Theme.Accent);
            }
        }

        if (message.StartsWith("Nothing to do", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("Nothing to do", Theme.Muted);
        }
    }

    private static string? ReadBackendMode(string message)
    {
        foreach (string marker in new[] { "ready on ", "backend on " })
        {
            int start = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                continue;
            }

            start += marker.Length;
            int end = message.IndexOf(" at ", start, StringComparison.OrdinalIgnoreCase);
            if (end < 0)
            {
                end = message.IndexOf(" (", start, StringComparison.OrdinalIgnoreCase);
            }

            if (end < 0)
            {
                end = message.Length;
            }

            string mode = message[start..end].Trim().TrimEnd('.');
            return mode.Length == 0 ? null : mode;
        }

        return null;
    }

    private void CompleteRun(
        BatchRequest request,
        BatchResult? result,
        Exception? error,
        bool cancelledByException)
    {
        if (IsDisposed)
        {
            return;
        }

        SetRunningState(false);

        if (cancelledByException)
        {
            _activeCount = 0;
            UpdateCountsLabel(_runWatch.Elapsed);
            _lastOverallFraction = Math.Clamp(_lastOverallFraction, 0d, 1d);
            SetStatus("Cancelled", Theme.Warning);
            _currentFileLabel.Text = "Stopped";
            AppendLogLine("Cancelled. Files already saved are complete.", Theme.LogWarning);
            return;
        }

        if (error is not null)
        {
            HandleRunFailure(error);
            return;
        }

        if (result is null)
        {
            return;
        }

        _processedCount = result.ProcessedFiles;
        _skippedCount = result.SkippedFiles;
        _failedCount = result.FailedFiles;
        _activeCount = 0;
        UpdateCountsLabel(result.Elapsed);

        bool hadWork = result.ProcessedFiles + result.FailedFiles > 0;
        bool isKandinsky = result.Backend == BackendKind.Kandinsky;
        bool gpuFallback = !isKandinsky && request.UseGpu && hadWork && !result.UsedGpu;

        if (result.UsedGpu)
        {
            if (isKandinsky)
            {
                // The detailed "CUDA · <GPU>" label comes from the engine log; BatchResult only
                // says whether the GPU was used, so keep the richer text when we already have it.
                string text = _devicePill.Text.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase)
                    ? _devicePill.Text
                    : "CUDA";
                SetDevicePill(
                    text,
                    Theme.SuccessSoft,
                    Color.FromArgb(0x04, 0x78, 0x57),
                    Color.FromArgb(0xA7, 0xF3, 0xD0));
            }
            else
            {
                SetDevicePill(
                    "GPU · DirectML",
                    Theme.SuccessSoft,
                    Color.FromArgb(0x04, 0x78, 0x57),
                    Color.FromArgb(0xA7, 0xF3, 0xD0));
            }
        }
        else if (gpuFallback)
        {
            SetDevicePill(
                "CPU (GPU unavailable)",
                Theme.WarningSoft,
                Color.FromArgb(0xB4, 0x53, 0x09),
                Color.FromArgb(0xFD, 0xE6, 0x8A));
        }
        else if (hadWork)
        {
            SetDevicePill("CPU", Color.FromArgb(0xF8, 0xFA, 0xFC), Theme.Muted, Theme.Border);
        }
        else
        {
            SetDevicePill(
                "Model not loaded",
                Color.FromArgb(0xF8, 0xFA, 0xFC),
                Theme.Muted,
                Theme.Border);
        }

        if (result.Cancelled)
        {
            _progressBar.Value = _lastOverallFraction;
            _percentLabel.Text = $"{Math.Round(_lastOverallFraction * 100d):0}%";
            SetStatus("Cancelled", Theme.Warning);
            _currentFileLabel.Text = "Stopped; saved files are complete";
            AppendLogLine("Cancelled. Files already saved are complete.", Theme.LogWarning);
        }
        else if (result.TotalFiles == 0)
        {
            _progressBar.Value = 0d;
            _percentLabel.Text = "0%";
            SetStatus("No supported images found", Theme.Muted);
            _currentFileLabel.Text = "Nothing to do";
        }
        else if (result.FailedFiles > 0)
        {
            _progressBar.Value = 1d;
            _percentLabel.Text = "100%";
            SetStatus(
                $"Finished with {result.FailedFiles} failed file{(result.FailedFiles == 1 ? string.Empty : "s")}",
                Theme.Warning);
            _currentFileLabel.Text = "Completed with errors - see FAILED lines above";
            AppendLogLine(
                $"{result.FailedFiles} file(s) failed. Successful outputs were kept.",
                Theme.LogWarning);
        }
        else if (result.ProcessedFiles == 0 && result.SkippedFiles > 0)
        {
            _progressBar.Value = 1d;
            _percentLabel.Text = "100%";
            SetStatus("Nothing to do - destinations already exist", Theme.Muted);
            _currentFileLabel.Text = "All destination files already exist";
        }
        else
        {
            _progressBar.Value = 1d;
            _percentLabel.Text = "100%";
            SetStatus("Completed successfully", Theme.Success);
            _currentFileLabel.Text = result.WorkersUsed > 0
                ? $"Finished ({(result.UsedGpu ? (isKandinsky ? "CUDA" : "GPU") : "CPU")}, " +
                  $"{FormatWorkerCount(result.WorkersUsed)})"
                : "Finished";
        }

        if (gpuFallback)
        {
            AppendLogLine(
                "This run used CPU because DirectML was unavailable. The reason is logged above.",
                Theme.LogWarning);
        }

        UpdateOpenOutputState();
    }

    private void HandleRunFailure(Exception exception)
    {
        if (IsDisposed)
        {
            return;
        }

        SetRunningState(false);
        SetStatus("Run failed", Theme.Error);
        _currentFileLabel.Text = "The run stopped before completing";

        Exception root = exception.GetBaseException();
        string message = string.IsNullOrWhiteSpace(root.Message)
            ? root.GetType().Name
            : root.Message.Trim();
        AppendLogLine($"ERROR {message}", Theme.LogError);

        string? hint = null;
        if (message.Contains("python", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("sidecar", StringComparison.OrdinalIgnoreCase))
        {
            hint = @"Run sidecar\bootstrap.ps1 once; after that the app starts the Kandinsky " +
                   "sidecar automatically.";
            AppendLogLine($"Hint: {hint}", Theme.LogWarning);
        }

        try
        {
            MessageBox.Show(
                this,
                $"The upscale could not be completed.\n\n{message}\n\n" +
                (hint is null ? string.Empty : $"{hint}\n\n") +
                "Details were added to the log.",
                AppInfo.Title,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Never let the failure dialog throw.
        }
    }

    private bool TryBuildRequest(
        out BatchRequest? request,
        out Control? focus,
        out string? error)
    {
        request = null;
        focus = null;
        error = null;

        string inputText = _inputField.Text.Trim();
        string outputText = _outputField.Text.Trim();

        if (inputText.Length == 0)
        {
            error = "Choose an input folder.";
            focus = _inputField.InnerTextBox;
            return false;
        }

        if (inputText.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            error = "The input folder path contains invalid characters.";
            focus = _inputField.InnerTextBox;
            return false;
        }

        string inputPath;
        try
        {
            inputPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inputText));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "The input folder path is invalid.";
            focus = _inputField.InnerTextBox;
            return false;
        }

        if (!Directory.Exists(inputPath))
        {
            error = "Input folder does not exist.";
            focus = _inputField.InnerTextBox;
            return false;
        }

        if (outputText.Length == 0)
        {
            error = "Choose an output folder.";
            focus = _outputField.InnerTextBox;
            return false;
        }

        if (outputText.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            error = "The output folder path contains invalid characters.";
            focus = _outputField.InnerTextBox;
            return false;
        }

        string outputPath;
        try
        {
            outputPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputText));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "The output folder path is invalid.";
            focus = _outputField.InnerTextBox;
            return false;
        }

        if (File.Exists(outputPath))
        {
            error = "The output path points to an existing file, not a folder.";
            focus = _outputField.InnerTextBox;
            return false;
        }

        if (string.Equals(inputPath, outputPath, StringComparison.OrdinalIgnoreCase))
        {
            error = "Output folder must be different from the input folder.";
            focus = _outputField.InnerTextBox;
            return false;
        }

        try
        {
            Directory.CreateDirectory(outputPath);
        }
        catch (Exception exception)
        {
            error = $"Could not create the output folder: {exception.Message}";
            focus = _outputField.InnerTextBox;
            return false;
        }

        string fileNamePattern = _fileNamePattern.Text;
        string fileNameReplacement = _fileNameReplacement.Text;
        if (fileNamePattern.Length > 0)
        {
            try
            {
                _ = new Regex(
                    fileNamePattern,
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException exception)
            {
                error =
                    $"The file name pattern is not a valid regular expression: {exception.Message}";
                focus = _fileNamePattern.InnerTextBox;
                return false;
            }
        }

        int scale = _scaleButtons
            .Where(button => button.Checked)
            .Select(button => button.Tag is int value ? value : 4)
            .FirstOrDefault(4);

        _suppressAutoSuggestion = true;
        _inputField.Text = inputPath;
        _outputField.Text = outputPath;
        _suppressAutoSuggestion = false;
        _autoOutput = null;
        UpdateOpenOutputState();

        request = new BatchRequest
        {
            InputFolder = inputPath,
            OutputFolder = outputPath,
            Scale = scale,
            UseGpu = _useGpu.Checked,
            SkipExisting = _skipExisting.Checked,
            Workers = SelectedWorkers,
            DownscaleToOriginal = _downscaleToOriginal.Checked,
            FileNamePattern = fileNamePattern,
            FileNameReplacement = fileNameReplacement,
            Backend = SelectedBackend,
            Creativity = (int)_creativityNumeric.Value,
        };
        return true;
    }

    private void ShowValidationError(string message, Control? focus)
    {
        SetStatus(message, Theme.Error);
        AppendLogLine($"Cannot start: {message}", Theme.LogError);
        focus?.Focus();
    }

    private void RequestCancel()
    {
        if (_runCts is not { IsCancellationRequested: false } cancellation)
        {
            return;
        }

        cancellation.Cancel();
        _cancelButton.Enabled = false;
        _cancelButton.Text = "Cancelling...";
        SetStatus("Cancelling...", Theme.Warning);
        _currentFileLabel.Text = "Stopping after the current tile...";
        AppendLogLine("Cancellation requested.", Theme.LogWarning);
    }

    private void UpdateScaleAvailability()
    {
        bool enabled = !_isRunning && !_downscaleToOriginal.Checked;
        _scaleLabel.ForeColor = enabled ? Theme.Text : Theme.Faint;

        foreach (SegmentButton button in _scaleButtons)
        {
            button.Enabled = enabled;
        }
    }

    private void SetRunningState(bool running)
    {
        _isRunning = running;

        _inputField.Enabled = !running;
        _outputField.Enabled = !running;
        _fileNamePattern.Enabled = !running;
        _fileNameReplacement.Enabled = !running;
        _browseInput.Enabled = !running;
        _browseOutput.Enabled = !running;
        _skipExisting.Enabled = !running;
        _useGpu.Enabled = !running;
        _downscaleToOriginal.Enabled = !running;
        _workersCombo.Enabled = !running;
        _modelCombo.Enabled = !running;
        UpdateScaleAvailability();
        UpdateBackendControls();

        _startButton.Enabled = !running;
        _startButton.Text = running ? "Upscaling..." : "Start upscaling";
        _cancelButton.Enabled = running;
        _cancelButton.Text = "Cancel";
        UseWaitCursor = running;
        UpdateOpenOutputState();
    }

    private void ResetProgressForRun()
    {
        _processedCount = 0;
        _skippedCount = 0;
        _failedCount = 0;
        _activeCount = 0;
        _lastOverallFraction = 0d;
        _progressBar.Value = 0d;
        _percentLabel.Text = "0%";
        _currentFileLabel.Text = "Scanning input folder...";
        UpdateCountsLabel(TimeSpan.Zero);
        SetStatus("Starting - loading model on first run...", Theme.Accent);
        SetDevicePill(
            "Loading model...",
            Color.FromArgb(0xF8, 0xFA, 0xFC),
            Theme.Muted,
            Theme.Border);
    }

    private void UpdateCountsLabel(TimeSpan elapsed)
    {
        _countsLabel.Text =
            $"Processed {_processedCount}    Skipped {_skippedCount}    " +
            $"Failed {_failedCount}    Active {_activeCount}    Elapsed {FormatElapsed(elapsed)}";
    }

    private int SelectedWorkers =>
        _workersCombo.SelectedItem is WorkerChoice choice ? choice.Tag : 0;

    private BackendKind SelectedBackend =>
        _modelCombo.SelectedItem is BackendChoice choice ? choice.Tag : BackendKind.Esrgan;

    private void SelectWorkers(int workers)
    {
        foreach (object item in _workersCombo.Items)
        {
            if (item is WorkerChoice choice && choice.Tag == workers)
            {
                _workersCombo.SelectedItem = choice;
                return;
            }
        }

        _workersCombo.SelectedIndex = 0;
    }

    private void SelectBackend(BackendKind backend)
    {
        foreach (object item in _modelCombo.Items)
        {
            if (item is BackendChoice choice && choice.Tag == backend)
            {
                _modelCombo.SelectedItem = choice;
                return;
            }
        }

        _modelCombo.SelectedIndex = 0;
    }

    private void ModelSelectionChanged()
    {
        UpdateBackendControls();
        UpdateModelPill();
        UpdateScaleTooltips();

        // Skip the initial selection made while the form is still being built; the constructor
        // logs the notice once the log panel and title line exist.
        if (_uiReady)
        {
            LogBackendPrivacyNotice();
        }
    }

    private void UpdateBackendControls()
    {
        bool kandinsky = SelectedBackend == BackendKind.Kandinsky;
        _creativityNumeric.Enabled = !_isRunning && kandinsky;

        string downscaleNote = _downscaleToOriginal.Checked
            ? "Downscale to original ignores Scale. "
            : string.Empty;
        _optionsHint.Text = downscaleNote + (kandinsky
            ? "Kandinsky runs in a local Python sidecar (CUDA) and loads its model on first use. " +
              "3x is native 4x, then Lanczos."
            : "Real-ESRGAN runs embedded on DirectML (CPU fallback). 3x is native 4x, then Lanczos.");

        _useGpu.Text = kandinsky ? "Prefer GPU (CUDA)" : "Use GPU (DirectML)";
        _useGpu.AccessibleName = kandinsky ? "Prefer GPU with CUDA" : "Use GPU with DirectML";
        _toolTip.SetToolTip(
            _useGpu,
            kandinsky
                ? "Kandinsky always runs on CUDA in its local sidecar: it requires a CUDA GPU and " +
                  "has no CPU fallback. This checkbox only affects Real-ESRGAN."
                : "Use the GPU via DirectML. Automatically falls back to CPU.");
    }

    private void UpdateModelPill()
    {
        BackendKind backend = SelectedBackend;
        string name = AppInfo.BackendDisplayName(backend);
        string suffix = backend == BackendKind.Kandinsky
            ? "On-device · local sidecar"
            : "On-device";
        _modelPill.Text = $"{name}  ·  {suffix}";
        _modelPill.AccessibleName = $"Model: {name}, {suffix.ToLowerInvariant()}";
    }

    private void UpdateScaleTooltips()
    {
        bool kandinsky = SelectedBackend == BackendKind.Kandinsky;
        foreach (SegmentButton button in _scaleButtons)
        {
            if (button.Tag is 3)
            {
                _toolTip.SetToolTip(
                    button,
                    "3x output. The model is natively 4x and the result is Lanczos-downscaled to 3x." +
                    (kandinsky ? " Kandinsky is asked for its native 4x first." : string.Empty));
                continue;
            }

            _toolTip.SetToolTip(button, $"{button.Text} output size. The model is natively 4x.");
        }
    }

    private static string FormatWorkerCount(int workers) =>
        workers == 1 ? "1 worker" : $"{workers} workers";

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1d)
        {
            return elapsed.ToString(@"h\:mm\:ss");
        }

        return elapsed.ToString(@"mm\:ss");
    }

    private void ElapsedTimerOnTick(object? sender, EventArgs e)
    {
        if (_isRunning)
        {
            UpdateCountsLabel(_runWatch.Elapsed);
        }
    }

    private void SetStatus(string text, Color color)
    {
        _statusLabel.Text = text;
        _statusLabel.ForeColor = color;
    }

    private void SetDevicePill(string text, Color fill, Color textColor, Color border)
    {
        _devicePill.Text = text;
        _devicePill.FillColor = fill;
        _devicePill.TextColor = textColor;
        _devicePill.BorderColor = border;
        _devicePill.AccessibleName = $"Execution mode: {text}";
    }

    private void InputTextChanged()
    {
        if (_suppressAutoSuggestion)
        {
            UpdateOpenOutputState();
            return;
        }

        UpdateSuggestedOutput();
        UpdateOpenOutputState();
    }

    private void OutputTextChanged()
    {
        if (!_updatingOutput)
        {
            _autoOutput = null;
        }

        UpdateOpenOutputState();
    }

    private void UpdateSuggestedOutput()
    {
        string input = _inputField.Text.Trim();
        if (input.Length == 0)
        {
            if (_autoOutput is not null &&
                string.Equals(_outputField.Text.Trim(), _autoOutput, StringComparison.OrdinalIgnoreCase))
            {
                _autoOutput = null;
                SetOutputText(string.Empty);
            }

            return;
        }

        string suggestion;
        try
        {
            suggestion = Path.TrimEndingDirectorySeparator(input) + "_upscaled";
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        bool outputIsAuto = _outputField.Text.Length == 0 ||
                            (_autoOutput is not null &&
                             string.Equals(
                                 _outputField.Text.Trim(),
                                 _autoOutput,
                                 StringComparison.OrdinalIgnoreCase));
        if (!outputIsAuto)
        {
            return;
        }

        _autoOutput = suggestion;
        SetOutputText(suggestion);
    }

    private void SetOutputText(string text)
    {
        _updatingOutput = true;
        try
        {
            _outputField.Text = text;
        }
        finally
        {
            _updatingOutput = false;
        }
    }

    private void UpdateOpenOutputState()
    {
        bool exists = false;
        string output = _outputField?.Text.Trim() ?? string.Empty;
        if (output.Length > 0)
        {
            try
            {
                exists = Directory.Exists(Path.GetFullPath(output));
            }
            catch
            {
                exists = false;
            }
        }

        _openOutputButton.Enabled = exists;
    }

    private void BrowseForInput()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose the folder containing images to upscale",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(_inputField.Text) ? _inputField.Text : string.Empty,
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _inputField.Text = dialog.SelectedPath;
            _inputField.InnerTextBox.Focus();
        }
    }

    private void BrowseForOutput()
    {
        string initial = Directory.Exists(_outputField.Text)
            ? _outputField.Text
            : Directory.Exists(_inputField.Text) ? _inputField.Text : string.Empty;

        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose the folder that receives upscaled images",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = initial,
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _outputField.Text = dialog.SelectedPath;
            _outputField.InnerTextBox.Focus();
        }
    }

    private void OpenOutputFolder()
    {
        string output = _outputField.Text.Trim();
        if (!Directory.Exists(output))
        {
            SetStatus("Output folder does not exist yet", Theme.Warning);
            AppendLogLine("Cannot open the output folder: it does not exist yet.", Theme.LogWarning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = output,
                UseShellExecute = true,
            });
        }
        catch (Exception exception)
        {
            SetStatus("Could not open the output folder", Theme.Error);
            AppendLogLine($"Could not open output folder: {exception.Message}", Theme.LogError);
            MessageBox.Show(
                this,
                $"Could not open the output folder.\n\n{exception.Message}",
                AppInfo.Title,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void CopyLog()
    {
        if (_log.TextLength == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(_log.Text);
            SetStatus("Log copied to clipboard", Theme.Success);
        }
        catch (Exception exception) when (exception is ExternalException or InvalidOperationException)
        {
            SetStatus("Could not copy the log", Theme.Error);
            AppendLogLine($"Could not copy log: {exception.Message}", Theme.LogError);
        }
    }

    private void ClearLog()
    {
        _log.Clear();
        _logLineCount = 0;
    }

    private void AppendLogLine(string message, Color color)
    {
        if (_log.IsDisposed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        string[] lines = message.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        foreach (string line in lines)
        {
            _log.SelectionStart = _log.TextLength;
            _log.SelectionLength = 0;
            _log.SelectionColor = Theme.LogMuted;
            _log.AppendText($"{DateTime.Now:HH:mm:ss}  ");
            _log.SelectionColor = color;
            _log.AppendText(line.TrimEnd() + Environment.NewLine);
            _logLineCount++;
        }

        if (_logLineCount > MaxLogLines)
        {
            int removeLines = _logLineCount - MaxLogLines + 250;
            int characterIndex = _log.GetFirstCharIndexFromLine(removeLines);
            if (characterIndex > 0)
            {
                _log.Select(0, characterIndex);
                _log.SelectedText = string.Empty;
                _logLineCount -= removeLines;
            }
        }

        _log.SelectionStart = _log.TextLength;
        _log.SelectionLength = 0;
        _log.ScrollToCaret();
    }

    private static Color ClassifyLogLine(string message)
    {
        if (message.StartsWith("FAILED", StringComparison.OrdinalIgnoreCase))
        {
            return Theme.LogError;
        }

        if (message.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith("GPU requested, but DirectML is unavailable", StringComparison.OrdinalIgnoreCase))
        {
            return Theme.LogWarning;
        }

        if (message.StartsWith("OK ", StringComparison.OrdinalIgnoreCase))
        {
            return Theme.LogSuccess;
        }

        if (message.StartsWith("Finished", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith("Cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return Theme.LogAccent;
        }

        return Theme.LogText;
    }

    private void ShowAbout()
    {
        using var dialog = new AboutDialog();
        dialog.ShowDialog(this);
    }

    private async void MainFormOnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_allowClose)
        {
            SaveSettingsFromForm();
            return;
        }

        if (!_isRunning)
        {
            SaveSettingsFromForm();
            return;
        }

        e.Cancel = true;
        if (_closePromptActive)
        {
            return;
        }

        _closePromptActive = true;
        try
        {
            DialogResult answer = MessageBox.Show(
                this,
                "Cancel the current upscale and exit?",
                AppInfo.Title,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);

            if (answer != DialogResult.Yes)
            {
                return;
            }

            RequestCancel();
            Task? activeRun = _activeRun;
            if (activeRun is not null)
            {
                try
                {
                    await activeRun;
                }
                catch
                {
                    // The run's own handler reports failures; closing must not deadlock.
                }
            }

            _allowClose = true;
            SaveSettingsFromForm();
            Close();
        }
        finally
        {
            _closePromptActive = false;
        }
    }

    private void SaveSettingsFromForm()
    {
        _settings.InputFolder = _inputField.Text.Trim();
        _settings.OutputFolder = _outputField.Text.Trim();
        _settings.FileNamePattern = _fileNamePattern.Text;
        _settings.FileNameReplacement = _fileNameReplacement.Text;
        _settings.SkipExisting = _skipExisting.Checked;
        _settings.UseGpu = _useGpu.Checked;
        _settings.DownscaleToOriginal = _downscaleToOriginal.Checked;
        _settings.Workers = SelectedWorkers;
        _settings.Backend = SelectedBackend;
        _settings.Creativity = (int)_creativityNumeric.Value;

        SegmentButton? selected = _scaleButtons.FirstOrDefault(button => button.Checked);
        if (selected?.Tag is int scale)
        {
            _settings.Scale = scale;
        }

        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _settings.WindowX = bounds.X;
        _settings.WindowY = bounds.Y;
        _settings.WindowWidth = bounds.Width;
        _settings.WindowHeight = bounds.Height;
        _settings.Maximized = WindowState == FormWindowState.Maximized;
        _settings.Save();
    }

    private RoundedPanel CreateCard(int height = 0)
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Radius = 10,
            FillColor = Theme.Card,
            BorderColor = Theme.Border,
            BackColor = Theme.Background,
            Padding = new Padding(16, 12, 16, 12),
            Margin = new Padding(0, 0, 0, 10),
        };

        if (height > 0)
        {
            card.Height = height;
        }

        return card;
    }

    private Label CreateCardTitle(string text) => new()
    {
        AutoSize = true,
        Font = _fonts.CardTitle,
        ForeColor = Theme.Text,
        BackColor = Color.Transparent,
        Text = text,
        Margin = new Padding(0, 0, 0, 2),
    };

    private Label CreateFieldLabel(string text) => new()
    {
        AutoSize = false,
        Dock = DockStyle.Fill,
        Font = _fonts.Body,
        ForeColor = Theme.Muted,
        BackColor = Color.Transparent,
        Text = text,
        TextAlign = ContentAlignment.MiddleLeft,
        Margin = new Padding(0, 0, 10, 0),
    };

    private RoundedButton CreateSecondaryButton(string text, int width, int height)
    {
        return new RoundedButton
        {
            Text = text,
            Primary = false,
            SurroundColor = Theme.Card,
            Font = _fonts.SmallButton,
            Size = new Size(width, height),
            Anchor = AnchorStyles.Left,
        };
    }

    private static WorkerChoice[] CreateWorkerChoices()
    {
        var choices = new WorkerChoice[BatchRequest.MaxWorkers + 1];
        choices[0] = new("Auto", 0);

        for (int i = 1; i < choices.Length; i++)
        {
            choices[i] = new(
                i.ToString(CultureInfo.InvariantCulture),
                i);
        }

        return choices;
    }

    private sealed record WorkerChoice(string Text, int Tag)
    {
        public override string ToString() => Text;
    }

    private sealed record BackendChoice(string Text, BackendKind Tag)
    {
        public override string ToString() => Text;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_isRunning)
            {
                _runCts?.Cancel();
            }
            else
            {
                _engine?.Dispose();
                _engine = null;
            }

            _elapsedTimer.Dispose();
            _toolTip.Dispose();
            Icon = null;
            _formIcon.Dispose();
            _headerImage.Dispose();
        }

        base.Dispose(disposing);

        if (disposing)
        {
            _fonts.Dispose();
        }
    }
}

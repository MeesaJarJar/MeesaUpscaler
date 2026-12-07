using System.Diagnostics;
using FolderUpscaler.Ui.Controls;

namespace FolderUpscaler.Ui;

internal sealed class AboutDialog : Form
{
    private readonly Font _titleFont;
    private readonly Font _subtitleFont;
    private readonly Font _bodyFont;
    private readonly Font _buttonFont;
    private readonly Icon _windowIcon;
    private readonly Image _headerImage;
    private readonly RichTextBox _body;

    public AboutDialog()
    {
        _titleFont = new Font("Segoe UI Semibold", 14f, FontStyle.Regular, GraphicsUnit.Point);
        _subtitleFont = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
        _bodyFont = new Font("Segoe UI", 9.25f, FontStyle.Regular, GraphicsUnit.Point);
        _buttonFont = new Font("Segoe UI Semibold", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        _windowIcon = AppInfo.LoadIcon(64);
        using (Icon header = AppInfo.LoadIcon(40))
        {
            _headerImage = header.ToBitmap();
        }

        SuspendLayout();

        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        Font = _subtitleFont;
        Text = $"About {AppInfo.Title}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(660, 620);
        MinimumSize = new Size(520, 420);
        ShowInTaskbar = false;
        MinimizeBox = false;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Icon = _windowIcon;
        Padding = new Padding(20, 18, 20, 18);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildHeader(), 0, 0);

        var bodyCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Radius = 10,
            FillColor = Theme.Card,
            BorderColor = Theme.Border,
            BackColor = Theme.Background,
            Padding = new Padding(12, 10, 12, 10),
            Margin = new Padding(0, 12, 0, 12),
        };

        _body = new RichTextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Card,
            ForeColor = Theme.Text,
            Font = _bodyFont,
            ReadOnly = true,
            DetectUrls = true,
            HideSelection = false,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            ShortcutsEnabled = true,
            Text = BuildBodyText(),
            AccessibleName = "License and third-party notices",
        };
        _body.LinkClicked += BodyOnLinkClicked;
        _body.SelectionStart = 0;
        _body.SelectionLength = 0;
        bodyCard.Controls.Add(_body);
        root.Controls.Add(bodyCard, 0, 1);

        var footer = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        var closeButton = new RoundedButton
        {
            Text = "Close",
            Primary = true,
            SurroundColor = Theme.Background,
            Font = _buttonFont,
            Size = new Size(100, 36),
            Margin = Padding.Empty,
            DialogResult = DialogResult.Cancel,
            AccessibleName = "Close about dialog",
        };

        footer.Controls.Add(closeButton);
        root.Controls.Add(footer, 0, 2);

        Controls.Add(root);
        AcceptButton = closeButton;
        CancelButton = closeButton;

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
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        var icon = new PictureBox
        {
            Image = _headerImage,
            Size = new Size(42, 42),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 2, 12, 0),
            TabStop = false,
            AccessibleName = $"{AppInfo.Title} logo",
        };

        var textStack = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
        };
        textStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        textStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        textStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = new Label
        {
            AutoSize = true,
            Font = _titleFont,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Text = AppInfo.Title,
            Margin = Padding.Empty,
        };

        var version = new Label
        {
            AutoSize = true,
            Font = _subtitleFont,
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Text = $"Version {AppInfo.Version}  ·  MIT License  ·  x64",
            Margin = new Padding(0, 1, 0, 0),
        };

        var model = new Label
        {
            AutoSize = true,
            Font = _subtitleFont,
            ForeColor = Theme.Faint,
            BackColor = Color.Transparent,
            Text = "Real-ESRGAN x4plus or Kandinsky ImageSR 2.0  ·  runs entirely on this PC",
            Margin = new Padding(0, 2, 0, 0),
        };

        textStack.Controls.Add(title, 0, 0);
        textStack.Controls.Add(version, 0, 1);
        textStack.Controls.Add(model, 0, 2);

        header.Controls.Add(icon, 0, 0);
        header.Controls.Add(textStack, 1, 0);
        return header;
    }

    private static string BuildBodyText()
    {
        string license = AppInfo.ReadLicense();
        string notices = AppInfo.ReadThirdPartyNotices();

        return
            $"{AppInfo.Title} {AppInfo.Version}\r\n" +
            "Local batch upscaling. Nothing is uploaded and no telemetry is collected. " +
            "Real-ESRGAN runs fully in-process; Kandinsky runs in a local sidecar over loopback.\r\n\r\n" +
            "ENGINES\r\n" +
            "  Real-ESRGAN x4plus     Embedded ONNX model on ONNX Runtime DirectML (CPU fallback).\r\n" +
            "  Kandinsky ImageSR 2.0  Optional generative PyTorch sidecar; slower. Requires\r\n" +
            @"                         sidecar\bootstrap.ps1 once, then it is spawned automatically.\r\n" +
            "                         Sidecar code is MIT; the FLUX VAE component is Apache-2.0.\r\n\r\n" +
            $"{AppInfo.Title} is released under the MIT License.\r\n\r\n" +
            "------------------------------------------------------------------------------\r\n" +
            "APP LICENSE (MIT)\r\n" +
            "------------------------------------------------------------------------------\r\n\r\n" +
            license.Trim() +
            "\r\n\r\n\r\n" +
            notices.Trim() +
            "\r\n";
    }

    private void BodyOnLinkClicked(object? sender, LinkClickedEventArgs e)
    {
        string? target = e.LinkText;
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        if (!Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true,
            });
        }
        catch
        {
            // A failed link launch is not worth interrupting the dialog.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _body.LinkClicked -= BodyOnLinkClicked;
            Icon = null;
            _windowIcon.Dispose();
            _headerImage.Dispose();
            _titleFont.Dispose();
            _subtitleFont.Dispose();
            _bodyFont.Dispose();
            _buttonFont.Dispose();
        }

        base.Dispose(disposing);
    }
}

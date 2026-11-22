using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Drawing.Drawing2D;

namespace FolderUpscaler.Ui.Controls;

internal sealed class InputField : Panel
{
    private readonly TextBox _textBox;
    private bool _focused;
    private bool _dragOver;
    private bool _allowFolderDrop = true;

    public InputField()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.ContainerControl,
            true);

        BackColor = Theme.Card;
        Height = 36;
        Padding = Padding.Empty;

        _textBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Card,
            ForeColor = Theme.Text,
            Font = Font,
            TabIndex = 0,
        };

        _textBox.TextChanged += (_, _) => OnTextChanged(EventArgs.Empty);
        _textBox.Enter += (_, _) =>
        {
            _focused = true;
            Invalidate();
        };
        _textBox.Leave += (_, _) =>
        {
            _focused = false;
            Invalidate();
        };
        _textBox.HandleCreated += (_, _) => LayoutTextBox();

        Controls.Add(_textBox);

        AllowFolderDrop = true;
        DragEnter += OnDragEnter;
        DragLeave += OnDragLeave;
        DragDrop += OnDragDrop;
        _textBox.DragEnter += OnDragEnter;
        _textBox.DragLeave += OnDragLeave;
        _textBox.DragDrop += OnDragDrop;

        MouseDown += (_, _) => _textBox.Focus();
    }

    public event Action<string>? FolderDropped;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AllowFolderDrop
    {
        get => _allowFolderDrop;
        set
        {
            _allowFolderDrop = value;
            AllowDrop = value;
            _textBox.AllowDrop = value;

            if (!value)
            {
                _dragOver = false;
            }

            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText
    {
        get => _textBox.PlaceholderText;
        set => _textBox.PlaceholderText = value;
    }

    public TextBox InnerTextBox => _textBox;

    [AllowNull]
    public override string Text
    {
        get => _textBox.Text;
        set
        {
            if (_textBox.Text == value)
            {
                return;
            }

            _textBox.Text = value;
            Invalidate();
        }
    }

    public void SelectAllText()
    {
        _textBox.Focus();
        _textBox.SelectAll();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        _textBox.Font = Font;
        LayoutTextBox();
        Invalidate();
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        LayoutTextBox();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        _textBox.Enabled = Enabled;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Card);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        Rectangle bounds = ClientRectangle;
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        var rectangle = new RectangleF(0.5f, 0.5f, bounds.Width - 1f, bounds.Height - 1f);
        float radius = Theme.Scale(this, 7);
        using GraphicsPath path = Theme.RoundedRectangle(rectangle, radius);

        Color fill = Enabled ? Theme.Card : Color.FromArgb(0xF9, 0xFA, 0xFC);
        using (var brush = new SolidBrush(fill))
        {
            e.Graphics.FillPath(brush, path);
        }

        Color border = !Enabled
            ? Theme.Border
            : _dragOver ? Theme.Success : _focused ? Theme.Accent : Theme.BorderStrong;
        using var pen = new Pen(border, _focused || _dragOver ? 1.6f : 1f);
        e.Graphics.DrawPath(pen, path);
    }

    private void LayoutTextBox()
    {
        if (_textBox is null)
        {
            return;
        }

        int horizontal = Theme.Scale(this, 11);
        int height = _textBox.Height;
        _textBox.SetBounds(
            horizontal,
            Math.Max(1, (ClientSize.Height - height) / 2),
            Math.Max(1, ClientSize.Width - (horizontal * 2)),
            height);
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (!_allowFolderDrop ||
            !Enabled ||
            _textBox.ReadOnly ||
            !TryGetDroppedFolder(e.Data, out _))
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        e.Effect = DragDropEffects.Copy;
        _dragOver = true;
        Invalidate();
    }

    private void OnDragLeave(object? sender, EventArgs e)
    {
        _dragOver = false;
        Invalidate();
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        _dragOver = false;
        Invalidate();

        if (!_allowFolderDrop || !Enabled || !TryGetDroppedFolder(e.Data, out string? folder))
        {
            return;
        }

        Text = folder;
        FolderDropped?.Invoke(folder);
    }

    private static bool TryGetDroppedFolder(IDataObject? data, out string folder)
    {
        folder = string.Empty;
        if (data?.GetDataPresent(DataFormats.FileDrop) != true)
        {
            return false;
        }

        if (data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths)
        {
            return false;
        }

        string candidate = paths[0];
        if (!Directory.Exists(candidate))
        {
            return false;
        }

        folder = candidate;
        return true;
    }
}

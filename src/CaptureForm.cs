using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace NoCensor;

internal enum Tool { Area, Redact, Blur, Pixelate }

internal sealed record Mark(Tool Kind, Rectangle Rect);

/// <summary>
/// Full-screen overlay over a frozen screenshot. Pick an area, then cover any number of
/// parts of it with black bars, blur or pixelation, and copy or save the result.
/// </summary>
internal sealed class CaptureForm : Form
{
    private const int HandleSize = 8;
    private const int MinSize = 3;

    private readonly Bitmap _shot;
    private readonly Bitmap _dim;
    private readonly Lazy<Bitmap> _blurred;
    private readonly Lazy<Bitmap> _pixelated;

    private Rectangle _sel = Rectangle.Empty;
    private Tool _tool = Tool.Area;
    private List<Mark> _marks = new();
    private readonly Stack<List<Mark>> _undo = new();
    private readonly Stack<List<Mark>> _redo = new();

    private enum DragMode { None, NewSelection, MoveSelection, ResizeSelection, NewMark }
    private DragMode _drag = DragMode.None;
    private Point _dragStart;
    private Rectangle _dragStartSel;
    private int _dragHandle = -1;
    private Rectangle _preview = Rectangle.Empty;
    private Point _mouse;
    private Rectangle _lastDirty = Rectangle.Empty;

    private readonly ToolStrip _bar;
    private readonly Dictionary<Tool, ToolStripButton> _toolButtons = new();
    private readonly ToolStripButton _undoBtn, _redoBtn;

    private readonly Font _labelFont = new("Segoe UI", 9f, FontStyle.Bold);
    private readonly Font _hintFont = new("Segoe UI", 11f);

    public CaptureForm(Bitmap shot, Rectangle virtualScreen)
    {
        _shot = shot;
        _dim = ImageFx.Dim(shot, 110);
        _blurred = new Lazy<Bitmap>(() => ImageFx.Blur(_shot));
        _pixelated = new Lazy<Bitmap>(() => ImageFx.Pixelate(_shot));

        Text = "no-censor";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = virtualScreen;
        TopMost = true;
        ShowInTaskbar = false;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        Cursor = Cursors.Cross;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);

        _bar = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            Dock = DockStyle.None,
            AutoSize = true,
            RenderMode = ToolStripRenderMode.System,
            BackColor = Color.FromArgb(250, 250, 250),
            Padding = new Padding(4, 2, 4, 2),
            Font = new Font("Segoe UI", 9.5f),
            Visible = false,
            TabStop = false,
            ShowItemToolTips = true
        };

        AddTool(Tool.Area, "Area", "Move / resize the area (A)");
        AddTool(Tool.Redact, "■ Redact", "Black bar (R)");
        AddTool(Tool.Blur, "Blur", "Blur (B)");
        AddTool(Tool.Pixelate, "Pixelate", "Pixelate (P)");
        _bar.Items.Add(new ToolStripSeparator());
        _undoBtn = AddAction("↶", "Undo (Ctrl+Z)", Undo);
        _redoBtn = AddAction("↷", "Redo (Ctrl+Y)", Redo);
        _bar.Items.Add(new ToolStripSeparator());
        AddAction("Copy", "Copy to clipboard and close (Ctrl+C / Enter)", CopyAndClose);
        AddAction("Save", "Save as PNG or JPG (Ctrl+S)", Save);
        AddAction("✕", "Cancel (Esc)", Close);
        Controls.Add(_bar);

        SetTool(Tool.Area);
        UpdateUndoButtons();
    }

    private void AddTool(Tool tool, string text, string tip)
    {
        var b = new ToolStripButton(text) { ToolTipText = tip, CheckOnClick = false };
        b.Click += (_, _) => SetTool(tool);
        _toolButtons[tool] = b;
        _bar.Items.Add(b);
    }

    private ToolStripButton AddAction(string text, string tip, Action action)
    {
        var b = new ToolStripButton(text) { ToolTipText = tip };
        b.Click += (_, _) => action();
        _bar.Items.Add(b);
        return b;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Start the hint at the real cursor, not at (0,0), so no stale copy is left behind.
        _mouse = PointToClient(Cursor.Position);
        _lastDirty = Rectangle.Inflate(HintBox(), 2, 2);
        Invalidate();
        Activate();
        Focus();
    }

    // ───────────────────────────── tools & history ─────────────────────────────

    private void SetTool(Tool tool)
    {
        _tool = tool;
        foreach (var (t, b) in _toolButtons) b.Checked = t == tool;
        // Warm up the effect image so the first drag is smooth.
        if (tool == Tool.Blur) _ = _blurred.Value;
        if (tool == Tool.Pixelate) _ = _pixelated.Value;
        UpdateCursor(_mouse);
    }

    private void PushHistory()
    {
        _undo.Push(new List<Mark>(_marks));
        _redo.Clear();
        UpdateUndoButtons();
    }

    private void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(_marks);
        _marks = _undo.Pop();
        UpdateUndoButtons();
        Invalidate();
    }

    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_marks);
        _marks = _redo.Pop();
        UpdateUndoButtons();
        Invalidate();
    }

    private void UpdateUndoButtons()
    {
        _undoBtn.Enabled = _undo.Count > 0;
        _redoBtn.Enabled = _redo.Count > 0;
    }

    // ───────────────────────────── mouse ─────────────────────────────

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _mouse = e.Location;

        if (e.Button == MouseButtons.Right)
        {
            RemoveMarkAt(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        _dragStart = e.Location;
        _dragStartSel = _sel;
        int handle = HitHandle(e.Location);

        if (!_sel.IsEmpty && handle >= 0)
        {
            _drag = DragMode.ResizeSelection;
            _dragHandle = handle;
        }
        else if (_tool == Tool.Area || _sel.IsEmpty)
        {
            _drag = !_sel.IsEmpty && _sel.Contains(e.Location) ? DragMode.MoveSelection : DragMode.NewSelection;
            if (_drag == DragMode.NewSelection) _sel = Rectangle.Empty;
        }
        else
        {
            _drag = DragMode.NewMark;
            _preview = Rectangle.Empty;
        }

        if (_drag != DragMode.NewMark) _bar.Visible = false;
        Capture = true;
        RepaintAround();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.Location;

        switch (_drag)
        {
            case DragMode.NewSelection:
                _sel = Clamp(Normalize(_dragStart, e.Location));
                break;
            case DragMode.MoveSelection:
            {
                var r = _dragStartSel;
                r.Offset(e.X - _dragStart.X, e.Y - _dragStart.Y);
                r.X = Math.Clamp(r.X, 0, Math.Max(0, ClientSize.Width - r.Width));
                r.Y = Math.Clamp(r.Y, 0, Math.Max(0, ClientSize.Height - r.Height));
                _sel = r;
                break;
            }
            case DragMode.ResizeSelection:
                _sel = Clamp(ResizeRect(_dragStartSel, _dragHandle, e.X - _dragStart.X, e.Y - _dragStart.Y));
                break;
            case DragMode.NewMark:
                _preview = Rectangle.Intersect(Normalize(_dragStart, e.Location), _sel);
                break;
            default:
                UpdateCursor(e.Location);
                if (_sel.IsEmpty) RepaintAround(); // crosshair hint follows the mouse
                return;
        }
        RepaintAround();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _drag == DragMode.None) return;
        Capture = false;

        var mode = _drag;
        _drag = DragMode.None;

        if (mode == DragMode.NewMark)
        {
            if (_preview.Width >= MinSize && _preview.Height >= MinSize)
            {
                PushHistory();
                _marks.Add(new Mark(_tool, _preview));
            }
            _preview = Rectangle.Empty;
        }
        else if (_sel.Width < MinSize || _sel.Height < MinSize)
        {
            _sel = Rectangle.Empty;
        }
        else if (mode == DragMode.NewSelection && _tool == Tool.Area && _marks.Count == 0)
        {
            // The usual next step after picking an area is to hide something in it.
            SetTool(Tool.Redact);
        }

        PlaceToolbar();
        Invalidate();
        UpdateCursor(e.Location);
    }

    private void RemoveMarkAt(Point p)
    {
        for (int i = _marks.Count - 1; i >= 0; i--)
        {
            if (!_marks[i].Rect.Contains(p)) continue;
            PushHistory();
            _marks.RemoveAt(i);
            Invalidate();
            return;
        }
    }

    private void UpdateCursor(Point p)
    {
        if (_drag != DragMode.None) return;
        int h = _sel.IsEmpty ? -1 : HitHandle(p);
        Cursor = h switch
        {
            0 or 4 => Cursors.SizeNWSE,
            2 or 6 => Cursors.SizeNESW,
            1 or 5 => Cursors.SizeNS,
            3 or 7 => Cursors.SizeWE,
            _ when _tool == Tool.Area && _sel.Contains(p) => Cursors.SizeAll,
            _ => Cursors.Cross
        };
    }

    // ───────────────────────────── geometry ─────────────────────────────

    private static Rectangle Normalize(Point a, Point b) =>
        Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    private Rectangle Clamp(Rectangle r) => Rectangle.Intersect(r, ClientRectangle);

    /// <summary>Handles: 0 TL, 1 T, 2 TR, 3 R, 4 BR, 5 B, 6 BL, 7 L.</summary>
    private Point[] HandlePoints(Rectangle r)
    {
        int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        return new[]
        {
            new Point(r.Left, r.Top), new Point(cx, r.Top), new Point(r.Right, r.Top), new Point(r.Right, cy),
            new Point(r.Right, r.Bottom), new Point(cx, r.Bottom), new Point(r.Left, r.Bottom), new Point(r.Left, cy)
        };
    }

    private int HitHandle(Point p)
    {
        if (_sel.IsEmpty) return -1;
        var pts = HandlePoints(_sel);
        for (int i = 0; i < pts.Length; i++)
        {
            var hit = new Rectangle(pts[i].X - HandleSize, pts[i].Y - HandleSize, HandleSize * 2, HandleSize * 2);
            if (hit.Contains(p)) return i;
        }
        return -1;
    }

    private static Rectangle ResizeRect(Rectangle r, int handle, int dx, int dy)
    {
        int l = r.Left, t = r.Top, rt = r.Right, b = r.Bottom;
        if (handle is 0 or 6 or 7) l += dx;
        if (handle is 2 or 3 or 4) rt += dx;
        if (handle is 0 or 1 or 2) t += dy;
        if (handle is 4 or 5 or 6) b += dy;
        return Normalize(new Point(l, t), new Point(rt, b));
    }

    private void PlaceToolbar()
    {
        if (_sel.IsEmpty)
        {
            _bar.Visible = false;
            return;
        }

        var size = _bar.PreferredSize;
        var screen = Screen.FromPoint(PointToScreen(new Point(_sel.Right, _sel.Bottom))).Bounds;
        var area = RectangleToClient(screen);

        int x = Math.Clamp(_sel.Right - size.Width, area.Left + 4, Math.Max(area.Left + 4, area.Right - size.Width - 4));
        int y = _sel.Bottom + 8;
        if (y + size.Height > area.Bottom - 4) y = _sel.Top - size.Height - 8; // above
        if (y < area.Top + 4) y = _sel.Bottom - size.Height - 8;               // inside, bottom
        _bar.Location = new Point(x, y);
        _bar.Visible = true;
    }

    // ───────────────────────────── painting ─────────────────────────────

    /// <summary>Repaints only what changed since the last frame (full-screen repaints are slow on 4K).</summary>
    private void RepaintAround()
    {
        Rectangle now;
        if (_sel.IsEmpty)
        {
            now = Rectangle.Inflate(HintBox(), 2, 2); // exactly the box DrawHint paints
        }
        else
        {
            now = Rectangle.Inflate(_sel, HandleSize + 4, HandleSize + 4);
            // size label above (or inside) the top-left corner; it can be wider than a small area
            now = Rectangle.FromLTRB(now.Left, now.Top - 32, Math.Max(now.Right, _sel.Left + 160), now.Bottom);
        }

        var dirty = _lastDirty.IsEmpty ? now : Rectangle.Union(_lastDirty, now);
        _lastDirty = now;
        Invalidate(dirty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        g.DrawImage(_dim, clip, clip, GraphicsUnit.Pixel);

        if (_sel.IsEmpty)
        {
            DrawHint(g);
            return;
        }

        var inner = Rectangle.Intersect(_sel, clip);
        if (!inner.IsEmpty)
        {
            g.SetClip(_sel, CombineMode.Intersect);
            g.DrawImage(_shot, inner, inner, GraphicsUnit.Pixel);
            foreach (var m in _marks) DrawMark(g, m);
            if (!_preview.IsEmpty) DrawMark(g, new Mark(_tool, _preview));
            g.ResetClip();
        }

        if (!_preview.IsEmpty)
        {
            using var dash = new Pen(Color.White, 1) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(dash, _preview);
        }

        DrawSelectionFrame(g);
    }

    private void DrawMark(Graphics g, Mark m)
    {
        switch (m.Kind)
        {
            case Tool.Redact:
                g.FillRectangle(Brushes.Black, m.Rect);
                break;
            case Tool.Blur:
                g.DrawImage(_blurred.Value, m.Rect, m.Rect, GraphicsUnit.Pixel);
                break;
            case Tool.Pixelate:
                g.DrawImage(_pixelated.Value, m.Rect, m.Rect, GraphicsUnit.Pixel);
                break;
        }
    }

    private void DrawSelectionFrame(Graphics g)
    {
        var accent = Color.FromArgb(0, 153, 255);
        using (var pen = new Pen(accent, 1))
            g.DrawRectangle(pen, _sel.X, _sel.Y, _sel.Width - 1, _sel.Height - 1);

        using (var fill = new SolidBrush(Color.White))
        using (var edge = new Pen(accent, 1))
        {
            foreach (var p in HandlePoints(_sel))
            {
                var r = new Rectangle(p.X - 3, p.Y - 3, 6, 6);
                g.FillRectangle(fill, r);
                g.DrawRectangle(edge, r);
            }
        }

        string label = $"{_sel.Width} × {_sel.Height}";
        var size = TextRenderer.MeasureText(label, _labelFont);
        int ly = _sel.Top - size.Height - 6;
        if (ly < 0) ly = _sel.Top + 4;
        var box = new Rectangle(_sel.Left, ly, size.Width + 6, size.Height + 2);
        using (var bg = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
            g.FillRectangle(bg, box);
        TextRenderer.DrawText(g, label, _labelFont, box, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private const string Hint = "Drag to select an area  ·  Esc to cancel";

    private Rectangle HintBox()
    {
        var size = TextRenderer.MeasureText(Hint, _hintFont);
        return new Rectangle(_mouse.X + 18, _mouse.Y + 22, size.Width + 16, size.Height + 8);
    }

    private void DrawHint(Graphics g)
    {
        var box = HintBox();
        using var bg = new SolidBrush(Color.FromArgb(210, 20, 20, 20));
        g.FillRectangle(bg, box);
        TextRenderer.DrawText(g, Hint, _hintFont, box, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    // ───────────────────────────── test hooks (used by --demo) ─────────────────────────────

    internal int MarkCount => _marks.Count;

    internal void CreateControlForTest() => CreateControl();

    internal Bitmap? RenderForTest() => RenderSelection();

    /// <summary>The form is never shown in --demo, so its toolbar is drawn on top by hand.</summary>
    internal void DrawToolbarForTest(Bitmap target)
    {
        _bar.CreateControl();
        var size = _bar.PreferredSize;
        _bar.Size = size;
        using var strip = new Bitmap(size.Width, size.Height);
        _bar.DrawToBitmap(strip, new Rectangle(Point.Empty, size));
        using var g = Graphics.FromImage(target);
        g.DrawImageUnscaled(strip, _bar.Location);
    }

    /// <summary>Runs one left-button drag through the real mouse handlers.</summary>
    internal void SimDrag(Tool tool, Point from, Point to)
    {
        SetTool(tool);
        OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, from.X, from.Y, 0));
        var mid = new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2);
        OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, mid.X, mid.Y, 0));
        OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, to.X, to.Y, 0));
        OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, to.X, to.Y, 0));
    }

    // ───────────────────────────── output ─────────────────────────────

    private Bitmap? RenderSelection()
    {
        if (_sel.Width < MinSize || _sel.Height < MinSize) return null;
        var bmp = new Bitmap(_sel.Width, _sel.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.TranslateTransform(-_sel.X, -_sel.Y);
        g.SetClip(_sel);
        g.DrawImage(_shot, _sel, _sel, GraphicsUnit.Pixel);
        foreach (var m in _marks) DrawMark(g, m);
        return bmp;
    }

    private void CopyAndClose()
    {
        using var bmp = RenderSelection();
        if (bmp == null) return;
        Clipboard.SetImage(bmp);
        Close();
    }

    private void Save()
    {
        using var bmp = RenderSelection();
        if (bmp == null) return;

        using var dlg = new SaveFileDialog
        {
            Title = "Save screenshot",
            Filter = "PNG image|*.png|JPEG image|*.jpg",
            FileName = $"no-censor_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            AddExtension = true,
            OverwritePrompt = true
        };
        TopMost = false;
        var result = dlg.ShowDialog(this);
        TopMost = true;
        if (result != DialogResult.OK) return;

        var format = dlg.FilterIndex == 2 ? ImageFormat.Jpeg : ImageFormat.Png;
        bmp.Save(dlg.FileName, format);
        Close();
    }

    // ───────────────────────────── keyboard ─────────────────────────────

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                if (_drag != DragMode.None) { _drag = DragMode.None; _preview = Rectangle.Empty; Invalidate(); }
                else Close();
                return true;
            case Keys.Control | Keys.Z: Undo(); return true;
            case Keys.Control | Keys.Y:
            case Keys.Control | Keys.Shift | Keys.Z: Redo(); return true;
            case Keys.Control | Keys.C:
            case Keys.Enter: CopyAndClose(); return true;
            case Keys.Control | Keys.S: Save(); return true;
            case Keys.Control | Keys.A:
                _sel = ClientRectangle;
                PlaceToolbar();
                Invalidate();
                return true;
            case Keys.A: SetTool(Tool.Area); return true;
            case Keys.R: SetTool(Tool.Redact); return true;
            case Keys.B: SetTool(Tool.Blur); return true;
            case Keys.P: SetTool(Tool.Pixelate); return true;
            case Keys.Delete:
            case Keys.Back:
                if (_marks.Count > 0) { PushHistory(); _marks.RemoveAt(_marks.Count - 1); Invalidate(); }
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _shot.Dispose();
            _dim.Dispose();
            if (_blurred.IsValueCreated) _blurred.Value.Dispose();
            if (_pixelated.IsValueCreated) _pixelated.Value.Dispose();
            _labelFont.Dispose();
            _hintFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

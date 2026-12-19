using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace NoCensor;

internal enum Tool { Area, Redact, Blur, Pixelate, Arrow, Underline, Pen }

/// <summary>
/// One edit on the screenshot. Cover tools (Redact, Blur, Pixelate) use <see cref="Rect"/>;
/// stroke tools (Arrow, Underline, Pen) use <see cref="Points"/>, <see cref="Color"/> and <see cref="Width"/>.
/// </summary>
internal sealed record Mark(Tool Kind, Rectangle Rect, Point[]? Points = null, Color Color = default, float Width = 0)
{
    public static bool IsStroke(Tool t) => t is Tool.Arrow or Tool.Underline or Tool.Pen;
}

/// <summary>
/// Full-screen overlay over a frozen screenshot. Pick an area, cover any number of parts of it
/// with black bars, blur or pixelation, draw arrows, underlines or freehand, then copy or save.
/// </summary>
internal sealed class CaptureForm : Form
{
    private const int HandleSize = 8;
    private const int MinSize = 3;
    private const int LoupeCells = 15; // odd, so there is a centre pixel
    private const int LoupeLabelHeight = 22;

    private static readonly Color[] Palette =
    {
        Color.FromArgb(235, 45, 45),   // red
        Color.FromArgb(255, 200, 0),   // yellow
        Color.FromArgb(40, 190, 80),   // green
        Color.FromArgb(30, 130, 255),  // blue
        Color.White,
        Color.Black
    };

    private readonly Bitmap _shot;
    private readonly Bitmap _dim;
    private readonly Lazy<Bitmap> _blurred;
    private readonly Lazy<Bitmap> _pixelated;

    private Rectangle _sel = Rectangle.Empty;
    private Tool _tool = Tool.Area;
    private List<Mark> _marks = new();
    private readonly Stack<List<Mark>> _undo = new();
    private readonly Stack<List<Mark>> _redo = new();

    private int _colorIndex;
    private float _strokeWidth = 4f;
    private bool _zoomOn; // off until the user turns it on (Zoom button or Z)
    private int _loupeScale = 8;
    private bool _overBar;

    private enum DragMode { None, NewSelection, MoveSelection, ResizeSelection, NewMark }
    private DragMode _drag = DragMode.None;
    private Point _dragStart;
    private Rectangle _dragStartSel;
    private int _dragHandle = -1;
    private Mark? _preview;
    private List<Point> _penPoints = new();
    private Point _mouse;

    // What was last painted for the cursor (hint + loupe) and for the selection; used to repaint only that.
    private Rectangle _lastCursorDirty = Rectangle.Empty;
    private Rectangle _lastSelDirty = Rectangle.Empty;

    private readonly ToolStrip _bar;
    private readonly Dictionary<Tool, ToolStripButton> _toolButtons = new();
    private readonly ToolStripButton _undoBtn, _redoBtn, _colorBtn, _zoomBtn;

    private readonly Font _labelFont = new("Segoe UI", 9f, FontStyle.Bold);
    private readonly Font _hintFont = new("Segoe UI", 11f);

    private Color CurrentColor => Palette[_colorIndex];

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
        _bar.MouseEnter += (_, _) => { _overBar = true; RepaintAround(false); };
        _bar.MouseLeave += (_, _) => { _overBar = false; };

        AddTool(Tool.Area, "Area", "Move / resize the area (A)");
        _bar.Items.Add(new ToolStripSeparator());
        AddTool(Tool.Redact, "■ Redact", "Black bar (R)");
        AddTool(Tool.Blur, "Blur", "Blur (B)");
        AddTool(Tool.Pixelate, "Pixelate", "Pixelate (P)");
        _bar.Items.Add(new ToolStripSeparator());
        AddTool(Tool.Arrow, "Arrow", "Arrow (X)");
        AddTool(Tool.Underline, "Underline", "Straight underline (U)");
        AddTool(Tool.Pen, "Pen", "Freehand pen (D)");
        _colorBtn = AddAction("", "Colour (C) · mouse wheel: thickness", NextColor);
        _colorBtn.DisplayStyle = ToolStripItemDisplayStyle.Image;
        _colorBtn.ImageScaling = ToolStripItemImageScaling.None;
        _bar.Items.Add(new ToolStripSeparator());
        _zoomBtn = AddAction("Zoom", "Magnifier next to the cursor (Z) · Ctrl+wheel: zoom level", ToggleZoom);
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
        UpdateColorButton();
        _zoomBtn.Checked = _zoomOn;
    }

    private void AddTool(Tool tool, string text, string tip)
    {
        var b = new ToolStripButton(text) { ToolTipText = tip };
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
        // Start the cursor overlay at the real cursor, not at (0,0), so no stale copy is left behind.
        _mouse = PointToClient(Cursor.Position);
        InvalidateAll();
        Activate();
        Focus();
    }

    // ───────────────────────────── tools, colour, zoom, history ─────────────────────────────

    private void SetTool(Tool tool)
    {
        _tool = tool;
        foreach (var (t, b) in _toolButtons) b.Checked = t == tool;
        // Warm up the effect image so the first drag is smooth.
        if (tool == Tool.Blur) _ = _blurred.Value;
        if (tool == Tool.Pixelate) _ = _pixelated.Value;
        UpdateCursor(_mouse);
        RepaintAround(false);
    }

    private void NextColor()
    {
        _colorIndex = (_colorIndex + 1) % Palette.Length;
        UpdateColorButton();
        if (!Mark.IsStroke(_tool)) SetTool(Tool.Pen);
    }

    private void UpdateColorButton()
    {
        var bmp = new Bitmap(20, 20);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float d = Math.Clamp(_strokeWidth + 4, 6, 18);
            var r = new RectangleF(10 - d / 2, 10 - d / 2, d, d);
            using var fill = new SolidBrush(CurrentColor);
            g.FillEllipse(fill, r);
            using var edge = new Pen(Color.FromArgb(90, 90, 90), 1);
            g.DrawEllipse(edge, r);
        }
        var old = _colorBtn.Image;
        _colorBtn.Image = bmp;
        old?.Dispose();
        _colorBtn.ToolTipText = $"Colour (C) · thickness {_strokeWidth:0} px (mouse wheel)";
    }

    private void ToggleZoom()
    {
        _zoomOn = !_zoomOn;
        _zoomBtn.Checked = _zoomOn;
        RepaintAround(false);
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
        InvalidateAll();
    }

    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_marks);
        _marks = _redo.Pop();
        UpdateUndoButtons();
        InvalidateAll();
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
            _preview = null;
            _penPoints = new List<Point> { e.Location };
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
                _preview = BuildMark(e.Location);
                break;
            default:
                UpdateCursor(e.Location);
                RepaintAround(false); // hint / magnifier follow the mouse
                return;
        }
        RepaintAround();
    }

    /// <summary>The mark the current drag would make if the button were released at <paramref name="p"/>.</summary>
    private Mark? BuildMark(Point p)
    {
        switch (_tool)
        {
            case Tool.Redact:
            case Tool.Blur:
            case Tool.Pixelate:
                var r = Rectangle.Intersect(Normalize(_dragStart, p), _sel);
                return r.IsEmpty ? null : new Mark(_tool, r);
            case Tool.Arrow:
                return new Mark(Tool.Arrow, Rectangle.Empty, new[] { _dragStart, p }, CurrentColor, _strokeWidth);
            case Tool.Underline:
                return new Mark(Tool.Underline, Rectangle.Empty,
                    new[] { _dragStart, new Point(p.X, _dragStart.Y) }, CurrentColor, _strokeWidth);
            case Tool.Pen:
                var last = _penPoints[^1];
                if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) >= 2) _penPoints.Add(p);
                return new Mark(Tool.Pen, Rectangle.Empty, _penPoints.ToArray(), CurrentColor, _strokeWidth);
            default:
                return null;
        }
    }

    private static bool IsUsable(Mark? m)
    {
        if (m == null) return false;
        if (!Mark.IsStroke(m.Kind)) return m.Rect.Width >= MinSize && m.Rect.Height >= MinSize;
        var pts = m.Points!;
        if (pts.Length < 2) return false;
        var a = pts[0];
        return pts.Any(p => Math.Abs(p.X - a.X) + Math.Abs(p.Y - a.Y) >= 4);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _drag == DragMode.None) return;
        Capture = false;
        _mouse = e.Location;

        var mode = _drag;
        _drag = DragMode.None;

        if (mode == DragMode.NewMark)
        {
            var mark = BuildMark(e.Location);
            if (IsUsable(mark))
            {
                PushHistory();
                _marks.Add(mark!);
            }
            _preview = null;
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
        InvalidateAll();
        UpdateCursor(e.Location);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int step = Math.Sign(e.Delta);
        if (step == 0) return;

        if ((ModifierKeys & Keys.Control) != 0)
        {
            _loupeScale = Math.Clamp(_loupeScale + step * 2, 4, 16);
            RepaintAround(false);
        }
        else
        {
            _strokeWidth = Math.Clamp(_strokeWidth + step, 1, 20);
            UpdateColorButton();
            if (_preview != null) { _preview = BuildMark(_mouse); RepaintAround(); }
        }
    }

    private void RemoveMarkAt(Point p)
    {
        for (int i = _marks.Count - 1; i >= 0; i--)
        {
            if (!HitMark(_marks[i], p)) continue;
            PushHistory();
            _marks.RemoveAt(i);
            InvalidateAll();
            return;
        }
    }

    private static bool HitMark(Mark m, Point p)
    {
        if (!Mark.IsStroke(m.Kind)) return m.Rect.Contains(p);
        float tolerance = Math.Max(6, m.Width / 2 + 4);
        var pts = m.Points!;
        for (int i = 1; i < pts.Length; i++)
            if (DistanceToSegment(p, pts[i - 1], pts[i]) <= tolerance) return true;
        return false;
    }

    private static float DistanceToSegment(Point p, Point a, Point b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float len2 = dx * dx + dy * dy;
        float t = len2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        float cx = a.X + t * dx - p.X, cy = a.Y + t * dy - p.Y;
        return MathF.Sqrt(cx * cx + cy * cy);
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
    private static Point[] HandlePoints(Rectangle r)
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

    /// <summary>The monitor under a client point, in client coordinates.</summary>
    private Rectangle MonitorAt(Point clientPoint) =>
        RectangleToClient(Screen.FromPoint(PointToScreen(clientPoint)).Bounds);

    private void PlaceToolbar()
    {
        if (_sel.IsEmpty)
        {
            _bar.Visible = false;
            return;
        }

        var size = _bar.PreferredSize;
        var area = MonitorAt(new Point(_sel.Right, _sel.Bottom));

        int x = Math.Clamp(_sel.Right - size.Width, area.Left + 4, Math.Max(area.Left + 4, area.Right - size.Width - 4));
        int y = _sel.Bottom + 8;
        if (y + size.Height > area.Bottom - 4) y = _sel.Top - size.Height - 8; // above
        if (y < area.Top + 4) y = _sel.Bottom - size.Height - 8;               // inside, bottom
        _bar.Location = new Point(x, y);
        _bar.Visible = true;
    }

    // ───────────────────────────── painting ─────────────────────────────

    private bool LoupeVisible =>
        _zoomOn && !_overBar && ClientRectangle.Contains(_mouse) && _drag != DragMode.MoveSelection &&
        (_sel.IsEmpty || _drag != DragMode.None || _tool != Tool.Area);

    private Rectangle LoupeRect()
    {
        int view = LoupeCells * _loupeScale;
        int w = Math.Max(view, 150), h = view + LoupeLabelHeight;
        var area = MonitorAt(_mouse);
        int x = _mouse.X + 24, y = _mouse.Y + 24;
        if (x + w > area.Right) x = _mouse.X - 24 - w;
        if (y + h > area.Bottom) y = _mouse.Y - 24 - h;
        return new Rectangle(x, y, w, h);
    }

    private const string Hint = "Drag to select an area  ·  Esc to cancel";

    private Rectangle HintBox()
    {
        var size = TextRenderer.MeasureText(Hint, _hintFont);
        int w = size.Width + 16, h = size.Height + 8;
        if (!LoupeVisible) return new Rectangle(_mouse.X + 18, _mouse.Y + 22, w, h);

        var loupe = LoupeRect();
        int y = loupe.Top > _mouse.Y ? loupe.Bottom + 6 : loupe.Top - h - 6;
        return new Rectangle(loupe.Left, y, w, h);
    }

    /// <summary>Area the cursor-following parts (hint, magnifier) cover right now.</summary>
    private Rectangle CursorOverlayRect()
    {
        var r = Rectangle.Empty;
        if (_sel.IsEmpty) r = Rectangle.Inflate(HintBox(), 2, 2);
        if (LoupeVisible) r = Union(r, Rectangle.Inflate(LoupeRect(), 2, 2));
        return r;
    }

    /// <summary>Area the selection, its frame, handles and size label cover right now.</summary>
    private Rectangle SelectionOverlayRect()
    {
        if (_sel.IsEmpty) return Rectangle.Empty;
        var r = Rectangle.Inflate(_sel, HandleSize + 4, HandleSize + 4);
        // size label above (or inside) the top-left corner; it can be wider than a small area
        return Rectangle.FromLTRB(r.Left, r.Top - 32, Math.Max(r.Right, _sel.Left + 160), r.Bottom);
    }

    private static Rectangle Union(Rectangle a, Rectangle b) =>
        a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b);

    /// <summary>Repaints only what changed since the last frame (full-screen repaints are slow on 4K).</summary>
    private void RepaintAround(bool selectionChanged = true)
    {
        var cursorNow = CursorOverlayRect();
        var dirty = Union(_lastCursorDirty, cursorNow);
        _lastCursorDirty = cursorNow;

        if (selectionChanged)
        {
            var selNow = SelectionOverlayRect();
            dirty = Union(dirty, Union(_lastSelDirty, selNow));
            _lastSelDirty = selNow;
        }
        if (!dirty.IsEmpty) Invalidate(dirty);
    }

    private void InvalidateAll()
    {
        _lastCursorDirty = CursorOverlayRect();
        _lastSelDirty = SelectionOverlayRect();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        g.DrawImage(_dim, clip, clip, GraphicsUnit.Pixel);

        if (!_sel.IsEmpty)
        {
            var inner = Rectangle.Intersect(_sel, clip);
            if (!inner.IsEmpty)
            {
                g.SetClip(_sel, CombineMode.Intersect);
                g.DrawImage(_shot, inner, inner, GraphicsUnit.Pixel);
                foreach (var m in _marks) DrawMark(g, m);
                if (_preview != null) DrawMark(g, _preview);
                g.ResetClip();
            }

            if (_preview != null && !Mark.IsStroke(_preview.Kind))
            {
                using var dash = new Pen(Color.White, 1) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(dash, _preview.Rect);
            }

            DrawSelectionFrame(g);
        }
        else
        {
            DrawHint(g);
        }

        if (LoupeVisible) DrawLoupe(g);
    }

    private void DrawMark(Graphics g, Mark m)
    {
        switch (m.Kind)
        {
            case Tool.Redact:
                g.FillRectangle(Brushes.Black, m.Rect);
                return;
            case Tool.Blur:
                g.DrawImage(_blurred.Value, m.Rect, m.Rect, GraphicsUnit.Pixel);
                return;
            case Tool.Pixelate:
                g.DrawImage(_pixelated.Value, m.Rect, m.Rect, GraphicsUnit.Pixel);
                return;
        }

        var pts = m.Points!;
        if (pts.Length < 2) return;
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(m.Color, m.Width)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        switch (m.Kind)
        {
            case Tool.Arrow:
                // Head size scales with the line width but stays visible on thin lines.
                float head = Math.Max(3f, 14f / m.Width);
                using (var cap = new AdjustableArrowCap(head * 0.8f, head, true))
                {
                    pen.CustomEndCap = cap;
                    g.DrawLine(pen, pts[0], pts[^1]);
                }
                break;
            case Tool.Underline:
                g.DrawLine(pen, pts[0], pts[^1]);
                break;
            case Tool.Pen:
                if (pts.Length == 2) g.DrawLine(pen, pts[0], pts[1]);
                else g.DrawLines(pen, pts);
                break;
        }
        g.SmoothingMode = oldSmoothing;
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

    private void DrawHint(Graphics g)
    {
        var box = HintBox();
        using var bg = new SolidBrush(Color.FromArgb(210, 20, 20, 20));
        g.FillRectangle(bg, box);
        TextRenderer.DrawText(g, Hint, _hintFont, box, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    /// <summary>Magnifier: the pixels around the cursor, edits included, blown up with hard edges.</summary>
    private void DrawLoupe(Graphics g)
    {
        var r = LoupeRect();
        int s = _loupeScale, viewSize = LoupeCells * s, half = LoupeCells / 2;
        var view = new Rectangle(r.X, r.Y, viewSize, viewSize);
        var src = new Rectangle(_mouse.X - half, _mouse.Y - half, LoupeCells, LoupeCells);

        using var cells = new Bitmap(LoupeCells, LoupeCells, PixelFormat.Format32bppArgb);
        using (var cg = Graphics.FromImage(cells))
        {
            cg.Clear(Color.Black);
            cg.TranslateTransform(-src.X, -src.Y);
            var part = Rectangle.Intersect(src, new Rectangle(Point.Empty, _shot.Size));
            if (!part.IsEmpty) cg.DrawImage(_shot, part, part, GraphicsUnit.Pixel);
            if (!_sel.IsEmpty)
            {
                cg.SetClip(_sel);
                foreach (var m in _marks) DrawMark(cg, m);
                if (_preview != null) DrawMark(cg, _preview);
            }
        }

        var state = g.Save();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(cells, view, 0, 0, LoupeCells, LoupeCells, GraphicsUnit.Pixel);
        g.Restore(state);

        // crosshair band through the centre pixel, and a frame around it
        var centre = new Rectangle(view.X + half * s, view.Y + half * s, s, s);
        using (var band = new SolidBrush(Color.FromArgb(60, 0, 153, 255)))
        {
            g.FillRectangle(band, view.X, centre.Y, view.Width, s);
            g.FillRectangle(band, centre.X, view.Y, s, view.Height);
        }
        g.DrawRectangle(Pens.White, centre.X, centre.Y, s - 1, s - 1);
        using (var frame = new Pen(Color.FromArgb(0, 153, 255), 2))
            g.DrawRectangle(frame, view.X + 1, view.Y + 1, viewSize - 2, viewSize - 2);

        // coordinates and colour of the centre pixel
        string text = $"{_mouse.X + Left}, {_mouse.Y + Top}";
        if (new Rectangle(Point.Empty, _shot.Size).Contains(_mouse))
        {
            var c = cells.GetPixel(half, half); // what the result will show, edits included
            text += $"   #{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        var label = new Rectangle(r.X, view.Bottom, r.Width, LoupeLabelHeight);
        using (var bg = new SolidBrush(Color.FromArgb(220, 20, 20, 20)))
            g.FillRectangle(bg, label);
        TextRenderer.DrawText(g, text, _labelFont, label, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    // ───────────────────────────── test hooks (used by --demo) ─────────────────────────────

    internal int MarkCount => _marks.Count;

    internal void CreateControlForTest() => CreateControl();

    internal Bitmap? RenderForTest() => RenderSelection();

    internal void SetColorForTest(int index)
    {
        _colorIndex = index % Palette.Length;
        UpdateColorButton();
    }

    internal void SetZoomForTest(bool on)
    {
        if (_zoomOn != on) ToggleZoom();
    }

    internal void HoverForTest(Point p) => OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0));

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
    internal void SimDrag(Tool tool, Point from, Point to) =>
        SimStroke(tool, new[] { from, new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2), to });

    /// <summary>Presses at the first point, moves through the rest, releases at the last.</summary>
    internal void SimStroke(Tool tool, Point[] path)
    {
        SetTool(tool);
        OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, path[0].X, path[0].Y, 0));
        foreach (var p in path.Skip(1))
            OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, p.X, p.Y, 0));
        OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, path[^1].X, path[^1].Y, 0));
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
                if (_drag != DragMode.None)
                {
                    _drag = DragMode.None;
                    _preview = null;
                    Capture = false;
                    PlaceToolbar();
                    InvalidateAll();
                }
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
                InvalidateAll();
                return true;
            case Keys.A: SetTool(Tool.Area); return true;
            case Keys.R: SetTool(Tool.Redact); return true;
            case Keys.B: SetTool(Tool.Blur); return true;
            case Keys.P: SetTool(Tool.Pixelate); return true;
            case Keys.X: SetTool(Tool.Arrow); return true;
            case Keys.U: SetTool(Tool.Underline); return true;
            case Keys.D: SetTool(Tool.Pen); return true;
            case Keys.C: NextColor(); return true;
            case Keys.Z: ToggleZoom(); return true;
            case Keys.Delete:
            case Keys.Back:
                if (_marks.Count > 0) { PushHistory(); _marks.RemoveAt(_marks.Count - 1); InvalidateAll(); }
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
            _colorBtn.Image?.Dispose();
            _labelFont.Dispose();
            _hintFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

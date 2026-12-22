using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PrismKeys;

/// <summary>Draws the keyboard with its current lights and reports which key the mouse is on.</summary>
public sealed class KeyboardView : FrameworkElement
{
    const double Margin_ = .45;
    static readonly Brush Case = Frozen(0x0D, 0x0E, 0x10), Cap = Frozen(0x1C, 0x1E, 0x21), Knob = Frozen(0x2A, 0x2D, 0x31);
    static readonly Pen CaseEdge = FrozenPen(0x33, 0x36, 0x3B, .03), KnobEdge = FrozenPen(0x46, 0x4A, 0x50, .05);
    static readonly Pen HoverPen = FrozenPen(0xF2, 0xB7, 0x2F, .06);
    static (KeyLayout For, Geometry[] Drawn)? legends; // used from the window's thread only

    static Geometry[] Legends
    {
        get
        {
            if (legends?.For != Keys.Current) legends = (Keys.Current, Keys.All.Select(BuildLegend).ToArray());
            return legends.Value.Drawn;
        }
    }

    Rgb[] colors = new Rgb[Keys.Count];
    int hover = -1;

    public bool Paintable { get; set; }
    /// <summary>Raised for each key the mouse is pressed on or dragged over; the flag is true for the right button.</summary>
    public event Action<int, bool>? KeyTouched;
    public event Action? StrokeStarted;

    public KeyboardView()
    {
        Cursor = Cursors.Hand;
        Focusable = true; // keys pressed to try an effect end up here, where they do nothing
        FocusVisualStyle = null;
        KeyboardNavigation.SetIsTabStop(this, false);
    }

    public void Show(Rgb[] next)
    {
        if (next.AsSpan().SequenceEqual(colors)) return;
        if (next.Length != colors.Length) colors = new Rgb[next.Length];
        next.CopyTo(colors, 0);
        InvalidateVisual();
    }

    double Scale_ => Math.Min(ActualWidth / (Keys.Width + 2 * Margin_), ActualHeight / (Keys.Height + 2 * Margin_));
    Point Origin => new((ActualWidth - Keys.Width * Scale_) / 2, (ActualHeight - Keys.Height * Scale_) / 2);

    public Point PointOf(int key)
    {
        var k = Keys.All[key];
        return new(Origin.X + k.CenterX * Scale_, Origin.Y + k.CenterY * Scale_);
    }

    public int KeyAt(Point p)
    {
        if (Scale_ <= 0) return -1;
        double x = (p.X - Origin.X) / Scale_, y = (p.Y - Origin.Y) / Scale_;
        return Array.FindIndex(Keys.All, k => x >= k.X && x < k.X + k.W && y >= k.Y && y < k.Y + k.H);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.PushTransform(new TranslateTransform(Origin.X, Origin.Y));
        dc.PushTransform(new ScaleTransform(Scale_, Scale_));
        dc.DrawRoundedRectangle(Case, CaseEdge, new Rect(-Margin_, -Margin_, Keys.Width + 2 * Margin_, Keys.Height + 2 * Margin_), .35, .35);
        if (Keys.Current.Knob is { } knob) dc.DrawEllipse(Knob, KnobEdge, new Point(knob.X, knob.Y), .52, .52);
        if (colors.Length != Keys.Count) colors = new Rgb[Keys.Count]; // the keyboard was changed and its lights are not here yet
        var legends = Legends;

        for (int i = 0; i < Keys.Count; i++) // light under the caps first, so it spills between neighbours
        {
            if (colors[i].IsBlack) continue;
            var k = Keys.All[i];
            var r = new Rect(k.X, k.Y, k.W, k.H);
            dc.DrawRoundedRectangle(Light(colors[i], 50), null, Rect.Inflate(r, .12, .12), .22, .22);
            dc.DrawRoundedRectangle(Light(colors[i], 150), null, Rect.Inflate(r, .01, .01), .16, .16);
        }
        for (int i = 0; i < Keys.Count; i++)
        {
            var k = Keys.All[i];
            var r = new Rect(k.X + .07, k.Y + .07, k.W - .14, k.H - .14);
            dc.DrawRoundedRectangle(Cap, null, r, .13, .13);
            if (!colors[i].IsBlack) dc.DrawRoundedRectangle(Light(colors[i], 62), null, r, .13, .13);
            if (i == hover) dc.DrawRoundedRectangle(null, HoverPen, r, .13, .13);
            dc.DrawGeometry(Solid(Rgb.Lerp(new Rgb(0x6A, 0x6E, 0x75), Bright(colors[i]), colors[i].IsBlack ? 0 : 1)), null, legends[i]);
        }
        dc.Pop();
        dc.Pop();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        Focus(); // leaves the name box, so Ctrl+Z undoes the drawing
        CaptureMouse();
        StrokeStarted?.Invoke();
        touched = -1;
        Touch(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        SetHover(KeyAt(e.GetPosition(this)));
        if (IsMouseCaptured) Touch(e);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) { if (IsMouseCaptured) ReleaseMouseCapture(); }
    protected override void OnMouseLeave(MouseEventArgs e) => SetHover(-1);

    int touched = -1;
    void Touch(MouseEventArgs e)
    {
        int key = KeyAt(e.GetPosition(this));
        if (key == touched) return;
        touched = key;
        if (key >= 0) KeyTouched?.Invoke(key, e.RightButton == MouseButtonState.Pressed);
    }

    void SetHover(int key)
    {
        if (!Paintable) key = -1;
        if (hover == key) return;
        hover = key;
        InvalidateVisual();
    }

    static Geometry BuildLegend(LedKey k)
    {
        if (k.Label.Length == 0 && k.Id != "Space") return Geometry.Empty; // a key known only by its place
        if (k.Label.Length == 0) // the space bar has a line instead of text
        {
            var line = new RectangleGeometry(new Rect(k.CenterX - .4, k.CenterY - .03, .8, .06), .03, .03);
            line.Freeze();
            return line;
        }
        var text = new FormattedText(k.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            (k.Label.Length > 1 ? 22 : 30) * Math.Min(1, k.W / (k.Label.Length > 3 ? 1.2 : .9)), Brushes.White, 1);
        var g = text.BuildGeometry(new Point(-text.Width / 2, -text.Height / 2)); // laid out at 100x, then scaled down
        g.Transform = new MatrixTransform(.01, 0, 0, .01, k.CenterX, k.CenterY);
        g.Freeze();
        return g;
    }

    static Rgb Bright(Rgb c) => Rgb.Lerp(c, new Rgb(255, 255, 255), .25);
    static SolidColorBrush Light(Rgb c, byte alpha) => Solid(c, alpha);
    internal static SolidColorBrush Solid(Rgb c, byte alpha = 255)
    {
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }
    static Brush Frozen(byte r, byte g, byte b) => Solid(new Rgb(r, g, b));
    static Pen FrozenPen(byte r, byte g, byte b, double width)
    {
        var p = new Pen(Frozen(r, g, b), width);
        p.Freeze();
        return p;
    }
}

/// <summary>Small picture of one frame for the timeline.</summary>
public sealed class FrameThumb : FrameworkElement
{
    const double Tallest = 112 * 6.25 / 16; // as on the F75
    readonly Rgb[] colors;
    public FrameThumb(Rgb[] colors) { this.colors = colors; Height = Math.Min(Tallest, 112 * Keys.Height / Keys.Width); Width = Height * Keys.Width / Keys.Height; }

    protected override void OnRender(DrawingContext dc)
    {
        double s = Width / Keys.Width;
        for (int i = 0; i < Math.Min(colors.Length, Keys.Count); i++)
        {
            var k = Keys.All[i];
            dc.DrawRectangle(KeyboardView.Solid(colors[i].IsBlack ? new Rgb(0x2C, 0x2F, 0x34) : colors[i]), null,
                new Rect(k.X * s + .5, k.Y * s + .5, Math.Max(1, k.W * s - 1), Math.Max(1, k.H * s - 1)));
        }
    }
}

using System.Diagnostics;
using System.Windows.Threading;

namespace PrismKeys;

/// <summary>
/// The small keyboards on the cards: a still picture for each effect or animation, and only the one under the mouse moves.
/// Effects run here on their own copy, so the copy the keyboard plays is never disturbed.
/// </summary>
public sealed class Previews
{
    const double StillFrom = 1, StillTo = 3, Step = 1 / 30.0; // the still is the brightest, most colourful moment in this stretch
    const double PressEvery = .45; // seconds between pretend presses, so effects that react to keys show something

    int[] Pressed = PressedOn(Keys.Current);

    readonly Dictionary<string, (string Made, Rgb[] Colors)> stills = new();
    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch clock = new();
    Rgb[] frame = new Rgb[Keys.Count];
    readonly Random random = new();

    KeyboardView? view;
    ILightSource? moving;
    double speed = 1, nextPress;

    public Previews() => timer.Tick += (_, _) => Move();

    static int[] PressedOn(KeyLayout layout)
    {
        var usual = new[] { "F", "J", "Space", "T", "Enter", "S", "8", "N" }.Select(layout.IndexOf).Where(i => i >= 0).ToArray();
        return usual.Length > 3 ? usual : Enumerable.Range(0, 8).Select(n => (n * 5 + 3) % layout.All.Length).ToArray(); // a number pad, say
    }

    /// <summary>Another keyboard: every picture is made again, when it is next shown.</summary>
    public void LayoutChanged()
    {
        Leave();
        stills.Clear();
        (Pressed, frame) = (PressedOn(Keys.Current), new Rgb[Keys.Count]);
    }

    public Rgb[] Still(object item) => item switch
    {
        KeyEffect e => Still(e),
        Animation a => Still(a),
        _ => new Rgb[Keys.Count],
    };

    Rgb[] Still(KeyEffect e)
    {
        string made = string.Join(",", e.Colors); // made again when the colours change
        if (stills.TryGetValue(e.Id, out var known) && known.Made == made) return known.Colors;
        var copy = Copy(e, still: true);
        var keys = new Rgb[Keys.Count];
        Rgb[] best = keys;
        double most = -1;
        int presses = 0;
        for (double t = 0; t <= StillTo; t += Step)
        {
            if (copy is IKeyReactive r && t >= presses * PressEvery) r.KeyPressed(Pressed[presses++ % Pressed.Length]);
            copy.Render(t, keys);
            if (t < StillFrom) continue;
            double light = keys.Sum(k => Math.Max(k.R, Math.Max(k.G, k.B)) * 2 - Math.Min(k.R, Math.Min(k.G, k.B))); // bright and colourful, rather than white
            if (light > most * 1.02) (most, best) = (light, (Rgb[])keys.Clone()); // a little better only, so a steady effect keeps its earlier frame
        }
        stills[e.Id] = (made, best);
        return best;
    }

    static Rgb[] Still(Animation a)
    {
        Rgb[] best = a.Frame(0);
        long most = -1;
        for (int i = 0; i < Math.Min(a.FrameCount, 300); i++)
        {
            var f = a.Frame(i);
            long light = f.Sum(k => (long)k.R + k.G + k.B);
            if (light > most) (most, best) = (light, f);
        }
        return best;
    }

    /// <summary>A copy of the effect with the user's colours. For the still, screen and music get a made-up picture and song.</summary>
    static KeyEffect Copy(KeyEffect e, bool still)
    {
        var copy = (KeyEffect)Activator.CreateInstance(e.GetType())!;
        copy.Colors = (Rgb[])e.Colors.Clone();
        if (!still) return copy;
        if (copy is ScreenColors screen) screen.Look = MadeUpScreen;
        if (copy is Weather weather) weather.Look = () => new WeatherNow(Sky.PartlyCloudy, 0, true, 18, 10, DateTime.UtcNow); // a blue sky with clouds
        if (copy is MusicEffect music)
        {
            int call = 0;
            music.Listen = bands => MadeUpSong(bands, call++);
        }
        return copy;
    }

    static void MadeUpScreen(double[] light)
    {
        for (int i = 0; i < Keys.Count; i++)
        {
            var k = Keys.All[i];
            var c = Rgb.FromHue(.55 + .35 * k.CenterX / Keys.Width + .05 * k.CenterY / Keys.Height);
            (light[i * 3], light[i * 3 + 1], light[i * 3 + 2]) = (c.R / 255.0, c.G / 255.0, c.B / 255.0);
        }
    }

    static void MadeUpSong(float[] bands, int call)
    {
        for (int b = 0; b < bands.Length; b++)
            bands[b] = (float)Math.Clamp(.95 * Math.Exp(-b / 13.0) + .2 * Math.Sin(b * .9 + call * .3) + .1, 0, 1);
    }

    /// <summary>Starts moving the picture of this item; any other one goes back to its still.</summary>
    public void Hover(KeyboardView on, object item)
    {
        Leave();
        (view, speed) = (on, 1);
        if (item is KeyEffect e) (moving, speed) = (Copy(e, still: false), e.Speed);
        else if (item is Animation a) moving = new AnimationPreview(a);
        else return;
        nextPress = 0;
        clock.Restart();
        Move();
        timer.Start();
    }

    /// <summary>Back to the still, when the mouse leaves or the list goes away.</summary>
    public void Leave(object? item = null)
    {
        if (view == null || item != null && view.DataContext != item) return;
        timer.Stop();
        if (view.DataContext is { } shown) view.Show(Still(shown));
        (view, moving) = (null, null);
    }

    void Move()
    {
        if (view == null || moving == null) return;
        if (!view.IsVisible) { Leave(); return; }
        double t = clock.Elapsed.TotalSeconds;
        if (moving is IKeyReactive r && t >= nextPress)
        {
            r.KeyPressed(Pressed[random.Next(Pressed.Length)]);
            nextPress = t + PressEvery;
        }
        moving.Render(t * speed, frame);
        view.Show(frame);
    }

    /// <summary>Plays an animation from its start, even while the editor holds one frame of it.</summary>
    sealed class AnimationPreview(Animation a) : ILightSource
    {
        public void Render(double time, Span<Rgb> keys) => a.Play(time, keys);
    }
}

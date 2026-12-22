namespace PrismKeys;

/// <summary>Smooth, repeatable randomness for effects that need to look natural.</summary>
static class Noise
{
    /// <summary>Soft noise in [0, 1], about one bump per unit.</summary>
    public static double At(double x, double y)
    {
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double fx = Smooth(x - ix), fy = Smooth(y - iy);
        double top = Hash(ix, iy) + (Hash(ix + 1, iy) - Hash(ix, iy)) * fx;
        double bottom = Hash(ix, iy + 1) + (Hash(ix + 1, iy + 1) - Hash(ix, iy + 1)) * fx;
        return top + (bottom - top) * fy;
    }

    public static double Smooth(double t) => t * t * (3 - 2 * t);

    /// <summary>The same two numbers always give the same value in [0, 1].</summary>
    public static double Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
        }
    }
}

/// <summary>For effects that remember something from one frame to the next.</summary>
public abstract class SteppedEffect : KeyEffect
{
    double last;
    bool started;

    public sealed override void Render(double time, Span<Rgb> keys)
    {
        if (!started || time < last) // first frame, or chosen again from the list
        {
            started = true;
            last = time;
            Restart();
        }
        double dt = Math.Min(time - last, .25);
        last = time;
        Step(time, dt, keys);
    }

    protected abstract void Restart();
    protected abstract void Step(double time, double dt, Span<Rgb> keys);
}

public sealed class TwinkleLights : KeyEffect
{
    public override string Id => "bulbs";
    public override string Name => Lang.T("Christmas lights", "Luminițe de brad");
    public override string About => Lang.T("Colored bulbs that take turns glowing, like the lights on a Christmas tree.", "Beculețe colorate care se aprind și se sting pe rând, ca instalația de pe brad.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Bulb 1", "Bec 1"), new Rgb(255, 0, 0)), (Lang.T("Bulb 2", "Bec 2"), new Rgb(0, 220, 30)), (Lang.T("Bulb 3", "Bec 3"), new Rgb(255, 150, 0)), (Lang.T("Bulb 4", "Bec 4"), new Rgb(20, 70, 255)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            // Two circuits take turns, and each bulb is slightly out of step with its circuit
            double phase = time / 3.2 + (i % 2) * .5 + Noise.Hash(i, 7) * .12;
            double level = Noise.Smooth(.5 + .5 * Math.Sin(phase * Math.PI * 2));
            keys[i] = Colors[(i + Keys.Current.RowOf[i]) % 4].Scale(.06 + .94 * level);
        }
    }
}

public sealed class Snow : SteppedEffect
{
    readonly Random random = new();
    readonly List<(double X, double Y, double Speed, double Sway)> flakes = new();
    readonly double[] settled = new double[Keys.Count];
    double next;

    public override string Id => "snow";
    public override string Name => Lang.T("Snowfall", "Ninsoare");
    public override string About => Lang.T("Snowflakes drift down and settle on the bottom row, where they melt.", "Fulgi care plutesc încet și se adună pe rândul de jos, unde se topesc.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Snowflakes", "Fulgi"), new Rgb(255, 255, 255)), (Lang.T("Sky", "Cer"), new Rgb(0, 10, 45)) };

    protected override void Restart()
    {
        flakes.Clear();
        Array.Clear(settled);
        next = 0;
        for (int i = 0; i < 10 * Keys.Current.Across; i++) Add(random.NextDouble() * Keys.Height);
    }

    void Add(double y) => flakes.Add((random.NextDouble() * Keys.Width, y, .9 + random.NextDouble() * .9, random.NextDouble() * 6.3));

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        for (next -= dt; next <= 0; next += (.18 + random.NextDouble() * .25) / Keys.Current.Across) Add(-1);
        for (int f = flakes.Count - 1; f >= 0; f--)
        {
            var flake = flakes[f];
            flake.Y += flake.Speed * dt;
            flakes[f] = flake;
            if (flake.Y < Keys.Height - .5) continue;
            flakes.RemoveAt(f);
            for (int i = 0; i < Keys.Count; i++)
                if (Keys.Current.Floor[i] && Math.Abs(Keys.All[i].CenterX - X(flake, time)) < Keys.All[i].W / 2 + .3) settled[i] = Math.Min(1, settled[i] + .4);
        }

        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            settled[i] *= Math.Exp(-dt * .22);
            double level = settled[i] * .85;
            foreach (var flake in flakes)
            {
                double across = Math.Max(0, Math.Abs(k.CenterX - X(flake, time)) - k.W / 2 + .5), down = k.CenterY - flake.Y;
                level = Math.Max(level, 1 - Math.Sqrt(across * across + down * down) / 1.05);
            }
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], level);
        }
    }

    static double X((double X, double Y, double Speed, double Sway) f, double time) => f.X + Math.Sin(time * 1.1 + f.Sway) * .7;
}

public sealed class Aurora : KeyEffect
{
    public override string Id => "aurora";
    public override string Name => Lang.T("Northern lights", "Auroră boreală");
    public override string About => Lang.T("Slow curtains of light, like the northern sky.", "Perdele lente de lumină, ca pe cerul nordului.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Green", "Verde"), new Rgb(0, 255, 110)), (Lang.T("Turquoise", "Turcoaz"), new Rgb(0, 150, 255)), (Lang.T("Purple", "Violet"), new Rgb(160, 0, 255)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double bend = Noise.At(k.CenterY * .35, time * .25) * 3;
            double curtain = Noise.At((k.CenterX + bend) * .42 + time * .22, time * .3);
            double ray = Noise.At(k.CenterX * 1.4 - time * .5, 9 + time * .4);
            double light = Math.Clamp((curtain - .22) * 2.6, 0, 1) * (.75 + .25 * ray);
            double hue = Math.Clamp(Noise.At(k.CenterX * .18 - time * .12, 50 + k.CenterY * .3) * 2.4 - .2, 0, 2);
            var color = hue < 1 ? Rgb.Lerp(Colors[0], Colors[1], hue) : Rgb.Lerp(Colors[1], Colors[2], hue - 1);
            keys[i] = color.Scale(.04 + .96 * light);
        }
    }
}

public sealed class Stars : KeyEffect
{
    public override string Id => "stars";
    public override string Name => Lang.T("Starry sky", "Cer înstelat");
    public override string About => Lang.T("Stars that twinkle now and then, each at its own pace.", "Stele care clipesc rar, fiecare în ritmul ei.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Stars", "Stele"), new Rgb(255, 235, 190)), (Lang.T("Sky", "Cer"), new Rgb(4, 0, 30)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            double cycle = time / (1.8 + 2.6 * Noise.Hash(i, 1)) + Noise.Hash(i, 2);
            bool lit = Noise.Hash(i, 10 + (int)cycle) > .55;
            double glow = lit ? Math.Pow(Math.Sin(Frac(cycle) * Math.PI), 3) : 0;
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], glow);
        }
    }
}

public sealed class Fireworks : SteppedEffect
{
    const double Life = 1.7;
    readonly Random random = new();
    readonly List<(double X, double Y, double Hue, double Reach, double Age)> bursts = new();
    double next;

    public override string Id => "fireworks";
    public override string Name => Lang.T("Fireworks", "Artificii");
    public override string About => Lang.T("Bursts of color in random places that open up and fade.", "Explozii de culoare în locuri la întâmplare, care se deschid și se sting.");

    protected override void Restart()
    {
        bursts.Clear();
        next = 0;
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        for (int b = bursts.Count - 1; b >= 0; b--)
        {
            var burst = bursts[b];
            burst.Age += dt / Life;
            if (burst.Age >= 1) bursts.RemoveAt(b); else bursts[b] = burst;
        }
        for (next -= dt; next <= 0; next += (.35 + random.NextDouble() * .75) / Keys.Current.Across)
            bursts.Add((1 + random.NextDouble() * (Keys.Width - 2), .5 + random.NextDouble() * (Keys.Height - 1.25), random.NextDouble(), 2.6 + random.NextDouble() * 2.2, 0));

        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double r = 0, g = 0, b = 0;
            foreach (var burst in bursts)
            {
                double radius = burst.Reach * (1 - Math.Exp(-4.5 * burst.Age));
                double distance = Math.Sqrt(Math.Pow(k.CenterX - burst.X, 2) + Math.Pow(k.CenterY - burst.Y, 2));
                double ring = Math.Max(0, 1.35 - Math.Abs(distance - radius) / .95);
                if (distance < radius) ring = Math.Max(ring, .3); // embers inside the ring
                double spark = .7 + .3 * Noise.Hash(i, (int)(burst.Hue * 1000) + (int)(burst.Age * 14));
                double level = Math.Min(1, ring * spark * 1.5 * (1 - burst.Age));
                var color = Rgb.Lerp(Rgb.FromHue(burst.Hue), new Rgb(255, 255, 255), Math.Max(0, .7 - burst.Age * 4));
                (r, g, b) = (r + color.R * level, g + color.G * level, b + color.B * level);
            }
            keys[i] = new((byte)Math.Min(255, r), (byte)Math.Min(255, g), (byte)Math.Min(255, b));
        }
    }
}

public sealed class Vortex : KeyEffect
{
    public override string Id => "vortex";
    public override string Name => Lang.T("Vortex", "Vârtej");
    public override string About => Lang.T("A rainbow spiral turning around the center.", "Un curcubeu în spirală care se rotește în jurul centrului.");

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            double x = Keys.All[i].CenterX - Keys.Width / 2, y = (Keys.All[i].CenterY - Keys.Height / 2) * 1.8;
            keys[i] = Rgb.FromHue(Math.Atan2(y, x) / (Math.PI * 2) + Math.Sqrt(x * x + y * y) * .07 - time * .35);
        }
    }
}

public sealed class Plasma : KeyEffect
{
    public override string Id => "plasma";
    public override string Name => Lang.T("Lava lamp", "Lampă cu lavă");
    public override string About => Lang.T("Soft blobs of color that slowly blend together.", "Pete moi de culoare care se amestecă încet.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Color 1", "Culoarea 1"), new Rgb(255, 0, 70)), (Lang.T("Color 2", "Culoarea 2"), new Rgb(255, 120, 0)), (Lang.T("Color 3", "Culoarea 3"), new Rgb(90, 0, 255)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            double x = Keys.All[i].CenterX, y = Keys.All[i].CenterY;
            double wave = Math.Sin(x * .55 + time * .9) + Math.Sin(y * .9 - time * 1.1) + Math.Sin((x + y) * .4 + time * .7)
                + Math.Sin(Math.Sqrt(Math.Pow(x - Keys.Width / 2 - 5 * Keys.Current.Across * Math.Sin(time * .4), 2) + Math.Pow(y - 3 * Keys.Current.Down, 2) * 2) * .8 - time);
            double p = Frac(wave / 8 + time * .04) * 3;
            int from = (int)p % 3;
            keys[i] = Rgb.Lerp(Colors[from], Colors[(from + 1) % 3], Noise.Smooth(p - Math.Floor(p)));
        }
    }
}

public sealed class Scanner : SteppedEffect
{
    readonly double[] glow = new double[Keys.Count];

    public override string Id => "scanner";
    public override string Name => Lang.T("Scanner", "Scaner");
    public override string About => Lang.T("A bar of light sweeps from side to side and leaves a trail.", "O bară de lumină merge dintr-o parte în alta și lasă urmă.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Bar", "Bară"), new Rgb(255, 10, 0)), (Lang.T("Background", "Fundal"), new Rgb(10, 0, 0)) };

    protected override void Restart() => Array.Clear(glow);

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        double at = Keys.Width * (.5 - .5 * Math.Cos(time * Math.PI / 1.5));
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double off = Math.Max(0, Math.Abs(k.CenterX - at) - k.W / 2 + .5);
            glow[i] = Math.Max(glow[i] * Math.Exp(-dt * 4.5), Math.Max(0, 1 - off / 1.3));
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], glow[i]);
        }
    }
}

public sealed class Snake : SteppedEffect
{
    const double StepSeconds = .14;
    readonly int fullLength = Math.Min(Math.Clamp(Keys.Count / 5, 4, 16), Math.Max(1, Keys.Count - 2)); // short on a small keyboard, so it does not get stuck at once
    readonly int[][] neighbours = Enumerable.Range(0, Keys.Count).Select(FindNeighbours).ToArray();

    readonly Random random = new();
    readonly LinkedList<int> body = new(); // head first
    int food;
    double wait, ending;

    public override string Id => "snake";
    public override string Name => Lang.T("Snake", "Șarpe");
    public override string About => Lang.T("The snake game, playing itself: it finds food, grows, then starts over.", "Jocul cu șarpele, care se joacă singur: caută mâncarea, crește, apoi o ia de la capăt.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Snake", "Șarpe"), new Rgb(0, 255, 60)), (Lang.T("Food", "Mâncare"), new Rgb(255, 30, 0)), (Lang.T("Background", "Fundal"), new Rgb(0, 4, 10)) };

    protected override void Restart()
    {
        body.Clear();
        body.AddFirst(Math.Max(Keys.IndexOf("G"), 0));
        wait = ending = 0;
        PlaceFood();
    }

    void PlaceFood()
    {
        do food = random.Next(Keys.Count); while (body.Contains(food) && body.Count < Keys.Count);
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        if (ending > 0) // blink, then start over
        {
            ending -= dt;
            if (ending <= 0) Restart();
        }
        else
            for (wait += dt; wait >= StepSeconds && ending <= 0; wait -= StepSeconds) Move();

        keys.Fill(Colors[2]);
        if (ending <= 0) keys[food] = Rgb.Lerp(Colors[1].Scale(.45), Colors[1], .5 + .5 * Math.Sin(time * 6));
        double shown = ending <= 0 ? 1 : .55 + .45 * Math.Cos(ending * Math.PI * 2 / .6);
        int part = 0;
        foreach (int key in body)
        {
            var color = part == 0 ? Rgb.Lerp(Colors[0], new Rgb(255, 255, 255), .55) : Colors[0].Scale(1 - .75 * part / fullLength);
            keys[key] = Rgb.Lerp(Colors[2], color, shown);
            part++;
        }
    }

    void Move()
    {
        int to = NextKey();
        if (to < 0) { ending = 1.8; return; }
        body.AddFirst(to);
        if (to != food) body.RemoveLast();
        else if (body.Count >= fullLength) ending = 1.8;
        else PlaceFood();
    }

    /// <summary>First step of the shortest free way to the food; any free key if there is none; -1 when stuck.</summary>
    int NextKey()
    {
        int head = body.First!.Value;
        var from = new int[Keys.Count];
        Array.Fill(from, -1);
        from[head] = head;
        var queue = new Queue<int>(new[] { head });
        while (queue.Count > 0 && from[food] < 0)
        {
            int key = queue.Dequeue();
            foreach (int n in neighbours[key])
            {
                if (from[n] >= 0 || body.Contains(n)) continue;
                from[n] = key;
                queue.Enqueue(n);
            }
        }
        if (from[food] >= 0)
        {
            int step = food;
            while (from[step] != head) step = from[step];
            return step;
        }
        var free = neighbours[head].Where(n => !body.Contains(n)).ToArray();
        return free.Length == 0 ? -1 : free[random.Next(free.Length)];
    }

    static int[] FindNeighbours(int key)
    {
        var all = Keys.All;
        var rows = Keys.Current.Rows;
        var k = all[key];
        var near = new List<int>();
        int mine = Keys.Current.RowOf[key], at = Array.IndexOf(rows[mine], key);
        foreach (int side in new[] { at - 1, at + 1 }) // next key along the row
            if (side >= 0 && side < rows[mine].Length) near.Add(rows[mine][side]);
        foreach (int row in new[] { mine - 1, mine + 1 }) // the key closest to straight above or below
            if (row >= 0 && row < rows.Length) near.Add(rows[row].MinBy(i => Math.Max(0, Math.Abs(all[i].CenterX - k.CenterX) - all[i].W / 2)));
        return near.ToArray();
    }
}

public sealed class Heartbeat : KeyEffect
{
    public override string Id => "heartbeat";
    public override string Name => Lang.T("Heartbeat", "Bătăi de inimă");
    public override string About => Lang.T("Two short beats spread from the center, then a pause.", "Două bătăi scurte pornesc din centru, apoi o pauză.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Beat", "Bătaie"), new Rgb(255, 0, 30)), (Lang.T("Pause", "Pauză"), new Rgb(18, 0, 4)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            double x = Keys.All[i].CenterX - Keys.Width / 2, y = Keys.All[i].CenterY - Keys.Height / 2;
            double distance = Math.Sqrt(x * x + y * y);
            double t = Frac((time - distance * .03) / 1.5) * 1.5;
            double level = Math.Max(Beat(t), .7 * Beat(t - .32)) * (1 - distance * .055);
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], level);
        }
    }

    static double Beat(double t) => t < 0 ? 0 : t < .09 ? t / .09 : Math.Exp(-(t - .09) * 6);
}

public sealed class TwinWaves : KeyEffect
{
    public override string Id => "twins";
    public override string Name => Lang.T("Twin waves", "Unde gemene");
    public override string About => Lang.T("Two waves weaving together from left to right.", "Două unde care se împletesc de la stânga la dreapta.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("First wave", "Prima undă"), new Rgb(0, 220, 255)), (Lang.T("Second wave", "A doua undă"), new Rgb(255, 0, 170)), (Lang.T("Background", "Fundal"), new Rgb(2, 0, 12)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double swing = 2.5 * Keys.Current.Down * Math.Sin(k.CenterX * .52 - time * 2.4), middle = k.CenterY - Keys.Height / 2;
            double first = Math.Max(0, 1 - Math.Abs(middle - swing) / 1.25), second = Math.Max(0, 1 - Math.Abs(middle + swing) / 1.25);
            var both = Rgb.Lerp(Colors[0], Colors[1], first + second == 0 ? 0 : second / (first + second));
            keys[i] = Rgb.Lerp(Colors[2], both, Math.Max(first, second));
        }
    }
}

public sealed class Love : SteppedEffect
{
    const int Slices = 16; // horizontal slices per key row
    const double Height = 4.6;

    readonly Random random = new();
    readonly List<(double Size, double X, double Top, double Speed, double Sway)> hearts = new();
    double next, lastX;
    bool big;

    public override string Id => "love";
    public override string Name => "Love";
    public override string About => Lang.T("Red hearts float up over a white background.", "Inimioare roșii se ridică pe un fundal alb.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Hearts", "Inimi"), new Rgb(255, 0, 20)), (Lang.T("Background", "Fundal"), new Rgb(255, 255, 255)) };

    protected override void Restart()
    {
        hearts.Clear();
        lastX = Keys.Width / 4;
        hearts.Add((1, lastX, 1, 1.5, 0)); // one is already there when the effect starts
        big = true;
        next = .5;
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        for (int h = hearts.Count - 1; h >= 0; h--)
        {
            var heart = hearts[h];
            heart.Top -= heart.Speed * dt;
            if (heart.Top < -Height * heart.Size) hearts.RemoveAt(h); else hearts[h] = heart;
        }
        for (next -= dt; next <= 0; next += (1.5 + random.NextDouble() * .5) / Math.Max(.6, Keys.Current.Across))
        {
            lastX = 2.2 + (lastX - 2.2 + 4.8 + random.NextDouble() * 2) % Math.Max(.4, Keys.Width - 4.4); // well away from the one before, where there is room
            big = !big || random.Next(3) == 0;
            hearts.Add((big ? 1 : .72, lastX, Keys.Height, 1.3 + random.NextDouble() * .4, random.NextDouble() * 6.3));
        }

        // Each key takes on exactly as much red as the heart covers of it at this moment, which is what makes the hearts glide
        for (int i = 0; i < keys.Length; i++)
        {
            double red = 0;
            foreach (var heart in hearts) red += Covered(Keys.All[i], heart.Size, heart.X + .3 * Math.Sin(time * 1.1 + heart.Sway), heart.Top);
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], red);
        }
    }

    /// <summary>How much of the key a heart covers, from 0 to 1.</summary>
    static double Covered(LedKey k, double size, double x, double top)
    {
        if (k.Y + k.H < top || k.Y > top + Height * size || k.X + k.W < x - 2.5 * size || k.X > x + 2.5 * size) return 0;
        double Overlap(double from, double to) => Math.Max(0, Math.Min(to, k.X + k.W) - Math.Max(from, k.X));
        double sum = 0;
        for (int n = 0; n < Slices; n++)
        {
            double y = (k.Y + (n + .5) * k.H / Slices - top) / size;
            if (y < 0 || y > Height) continue;
            // Half a heart, in keys from its middle: a rounded lobe, full width, then down to the point.
            // The notch is deeper than one row, so it shows wherever the heart is between two rows.
            double outer = size * (y < 1.2 ? 1.9 + .5 * Math.Sqrt(1 - Math.Pow(1 - y / 1.2, 2)) : y < 1.9 ? 2.4 : 2.4 * (Height - y) / (Height - 1.9));
            double inner = y < 1.5 ? size * (1 - .5 * y / 1.5) : 0;
            sum += Overlap(x - outer, x - inner) + Overlap(x + inner, x + outer);
        }
        return sum / (Slices * k.W);
    }
}

/// <summary>Night turns to dawn and full day from the bottom row up, then back to night: one way takes a minute.</summary>
public sealed class Sunrise : KeyEffect
{
    const double Period = 120, StartAt = 20; // it starts while the sun is coming up, so something shows at once

    public override string Id => "sunrise";
    public override string Name => Lang.T("Sunrise and sunset", "Răsărit și apus");
    public override string About => Lang.T("Night turns to dawn and day from the bottom row up, over a minute, then the sun goes down again.",
        "Noaptea trece în zori și zi de jos în sus, timp de un minut, apoi soarele apune din nou.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Night", "Noapte"), new Rgb(4, 6, 48)), (Lang.T("Dawn", "Zori"), new Rgb(255, 70, 0)), (Lang.T("Day", "Zi"), new Rgb(255, 185, 20)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        double sun = .5 - .5 * Math.Cos((time + StartAt) * 2 * Math.PI / Period); // 0 night, 1 day
        for (int i = 0; i < keys.Length; i++)
        {
            double up = (Keys.Height - Keys.All[i].CenterY) / Keys.Height; // 0 at the bottom row, 1 at the F row
            double light = Math.Clamp(sun * 1.7 - up * .7, 0, 1);
            keys[i] = light < .5 ? Rgb.Lerp(Colors[0], Colors[1], light * 2) : Rgb.Lerp(Colors[1], Colors[2], light * 2 - 1);
        }
    }
}

/// <summary>A ball of light that rolls across the keyboard, bounces off the edges and leaves a short trail.</summary>
public sealed class BouncingBall : SteppedEffect
{
    readonly double[] glow = new double[Keys.Count];
    double x, y, vx, vy;

    public override string Id => "ball";
    public override string Name => Lang.T("Bouncing ball", "Bila");
    public override string About => Lang.T("A ball of light rolls across the keys, bounces off the edges and leaves a short trail.",
        "O bilă de lumină se rostogolește peste taste, ricoșează de margini și lasă o urmă scurtă.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Ball", "Bilă"), new Rgb(0, 255, 140)), (Lang.T("Background", "Fundal"), new Rgb(0, 6, 14)) };

    protected override void Restart()
    {
        Array.Clear(glow);
        (x, y, vx, vy) = (3, 2, 6.3, 3.9); // not a simple ratio, so it does not run along the same line for long
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        x += vx * dt; y += vy * dt;
        if (x < .5) (x, vx) = (1 - x, Math.Abs(vx));
        if (x > Keys.Width - .5) (x, vx) = (2 * (Keys.Width - .5) - x, -Math.Abs(vx));
        if (y < .5) (y, vy) = (1 - y, Math.Abs(vy));
        if (y > Keys.Height - .5) (y, vy) = (2 * (Keys.Height - .5) - y, -Math.Abs(vy));

        (x, y) = (Math.Clamp(x, 0, Keys.Width), Math.Clamp(y, 0, Keys.Height)); // on the smallest keyboards one step can cross all of it
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double dx = Math.Max(0, Math.Abs(x - k.CenterX) - k.W / 2), dy = Math.Max(0, Math.Abs(y - k.CenterY) - k.H / 2); // from the ball to the edge of the key
            double lit = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy) / .75, 0, 1);
            glow[i] = Math.Max(glow[i] * Math.Exp(-dt * 7), lit);
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], glow[i]);
        }
    }
}

/// <summary>
/// The time, read on the number row: the digits of the hour light up one after the other, then those of the minutes,
/// each in its own color, then a pause. The rest of the keyboard breathes slowly.
/// </summary>
public sealed class Clock : KeyEffect
{
    internal const double On = .6, Gap = .15, Between = .7, Pause = 2.2;
    internal Func<DateTime> Now = () => DateTime.Now; // tests set the time

    public override string Id => "clock";
    public override string Name => Lang.T("Clock", "Ceas");
    public override string About => Lang.T("The number row spells the time: the hour, then the minutes, one digit after the other. For 14:05 it lights 1, 4, then 0, 5.",
        "Rândul de cifre arată ora: întâi ora, apoi minutele, cifră cu cifră. Pentru 14:05 se aprind 1, 4, apoi 0, 5.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Hour", "Ora"), new Rgb(255, 140, 0)), (Lang.T("Minutes", "Minutele"), new Rgb(0, 190, 255)), (Lang.T("Background", "Fundal"), new Rgb(18, 14, 60)) };

    /// <summary>When each digit lights, in seconds from the start of a round, and for how long a round lasts.</summary>
    internal static (double At, int Digit, bool Hour)[] Round(DateTime now, out double length)
    {
        var shown = new List<(double, int, bool)>();
        double at = 0;
        foreach (char c in now.Hour.ToString()) { shown.Add((at, c - '0', true)); at += On + Gap; }
        at += Between - Gap;
        foreach (char c in now.Minute.ToString("00")) { shown.Add((at, c - '0', false)); at += On + Gap; }
        length = at - Gap + Pause;
        return shown.ToArray();
    }

    public override void Render(double time, Span<Rgb> keys)
    {
        double breath = .45 + .55 * (.5 - .5 * Math.Cos(time * 2 * Math.PI / 5));
        var background = Colors[2].Scale(breath);
        keys.Fill(background);

        var digits = Round(Now(), out double length);
        double t = Frac(time / length) * length;
        foreach (var (at, digit, hour) in digits)
        {
            double into = t - at;
            if (into < 0 || into > On) continue;
            double level = Math.Min(1, Math.Min(into, On - into) / .08); // a quick fade in and out, so the same digit twice is seen twice
            keys[Keys.Current.Digits[digit]] = Rgb.Lerp(background, Colors[hour ? 0 : 1], level);
        }
    }
}

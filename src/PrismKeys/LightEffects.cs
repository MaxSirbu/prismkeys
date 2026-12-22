namespace PrismKeys;

/// <summary>The moon slides over the sun until only a ring of light is left, then moves on.</summary>
public sealed class Eclipse : KeyEffect
{
    const double Period = 26, X = 7.6, Y = 3.1, Sun = 3, Moon = 2.05;
    const double In = .16, Full = .42, Out = .64, Gone = .9; // when the moon arrives, covers the sun, leaves it and is gone, as parts of a round

    public override string Id => "eclipse";
    public override string Name => Lang.T("Eclipse", "Eclipsă");
    public override string About => Lang.T("The moon slides over the sun, the sky goes dark and only a ring of light is left.",
        "Luna acoperă soarele, cerul se întunecă și rămâne doar un inel de lumină.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Sun", "Soare"), new Rgb(255, 170, 20)), (Lang.T("Sky", "Cer"), new Rgb(0, 60, 170)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        double p = Frac(time / Period + Full); // it starts with the ring
        double away = p < In ? -1 : p < Full ? Noise.Smooth((p - In) / (Full - In)) - 1 : p < Out ? 0 : p < Gone ? Noise.Smooth((p - Out) / (Gone - Out)) : 1;
        double moonX = X + away * 6.2, dark = Noise.Smooth(Math.Clamp(1.15 - Math.Abs(away) * 1.6, 0, 1));
        var sky = Rgb.Lerp(Colors[1], new Rgb(2, 2, 12), dark);
        var ring = Rgb.Lerp(Colors[0], new Rgb(255, 245, 210), .45 * dark); // the last light is the whitest

        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double sun = 0, glow = 0;
            int parts = Math.Max(3, (int)Math.Round(k.W * 3));
            for (int n = 0; n < parts; n++) // wide keys lie partly inside and partly outside
            {
                double x = k.X + (n + .5) * k.W / parts, dy = k.CenterY - Y;
                double fromSun = Math.Sqrt((x - X) * (x - X) + dy * dy), fromMoon = Math.Sqrt((x - moonX) * (x - moonX) + dy * dy);
                sun += Math.Clamp(Sun - fromSun + .5, 0, 1) * Math.Clamp(fromMoon - Moon + .5, 0, 1);
                double ray = .7 + .6 * Noise.At(Math.Atan2(dy, x - X) * 2.2 + 20, time * .7); // the corona flickers
                glow += Math.Exp(-Math.Max(0, fromSun - Sun) / 1.1) * ray * Math.Clamp(fromMoon - Moon + .5, 0, 1);
            }
            keys[i] = Rgb.Lerp(Rgb.Lerp(sky, Colors[0], glow / parts * (.25 + .3 * dark)), ring, sun / parts);
        }
    }
}

/// <summary>A neon sign with a frame and three arrows. Now and then one of its tubes stutters or goes out for a moment.</summary>
public sealed class BrokenNeon : SteppedEffect
{
    const int Tubes = 5; // the two halves of the frame, then three arrows
    readonly Random random = new();
    readonly double[] level = new double[Tubes], until = new double[Tubes], next = new double[Tubes];
    readonly bool[] lit = new bool[Tubes];
    double nextFault;

    public override string Id => "neon";
    public override string Name => Lang.T("Broken neon", "Neon defect");
    public override string About => Lang.T("A neon sign with a frame and three arrows. Every few seconds one of its tubes flickers or goes out for a moment.",
        "O reclamă cu neon, cu o ramă și trei săgeți. La câteva secunde, unul dintre tuburi pâlpâie sau se stinge o clipă.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Frame", "Ramă"), new Rgb(255, 0, 110)), (Lang.T("Arrows", "Săgeți"), new Rgb(0, 220, 255)), (Lang.T("Background", "Fundal"), new Rgb(4, 0, 12)) };

    protected override void Restart()
    {
        Array.Fill(level, 1);
        Array.Fill(lit, true);
        Array.Clear(until);
        nextFault = .8;
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        if ((nextFault -= dt) <= 0)
        {
            int tube = random.Next(Tubes);
            until[tube] = time + .5 + random.NextDouble() * 1.3;
            next[tube] = time;
            nextFault = 2 + random.NextDouble() * 4;
        }
        for (int t = 0; t < Tubes; t++)
        {
            if (time >= until[t]) lit[t] = true;
            else if (time >= next[t])
            {
                lit[t] = !lit[t];
                next[t] = time + (lit[t] ? .04 + random.NextDouble() * .12 : random.Next(4) == 0 ? .35 : .04 + random.NextDouble() * .1); // sometimes it stays out a little longer
            }
            level[t] += ((lit[t] ? 1 : .06) - level[t]) * (1 - Math.Exp(-dt * (lit[t] ? 40 : 22)));
        }

        double hum = .95 + .05 * Math.Sin(time * 9);
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double inside = Math.Min(Math.Min(k.CenterY - .5, Keys.Height - .5 - k.CenterY), Math.Min(k.X, Keys.Width - k.X - k.W));
            double frame = (inside < .3 ? 1 : .16 * Math.Max(0, 1 - (inside - .3) / 1.5)) * level[k.CenterX < Keys.Width / 2 ? 0 : 1];
            double arrows = 0;
            if (inside >= .3)
                for (int a = 0; a < 3; a++)
                {
                    double off = Math.Abs(k.CenterX - (5.1 + a * 3.2 - Math.Abs(k.CenterY - 3.25)));
                    arrows = Math.Max(arrows, Math.Max(Math.Clamp(1.25 - off, 0, 1), .12 * Math.Max(0, 1 - off / 2)) * level[2 + a]);
                }
            keys[i] = Rgb.Lerp(Rgb.Lerp(Colors[2], Colors[0], frame * hum), Colors[1], arrows * hum);
        }
    }
}

/// <summary>Spots of coloured light from a turning mirror ball glide over the keys, faster in the middle than at the edges.</summary>
public sealed class DiscoBall : KeyEffect
{
    const int Rows = 4, PerRow = 5;
    const double Around = 21; // how far a spot travels before it comes back, in keys

    public override string Id => "disco";
    public override string Name => Lang.T("Disco ball", "Glob disco");
    public override string About => Lang.T("Spots of colored light from a turning mirror ball glide over the keys.", "Puncte de lumină colorată, de la un glob cu oglinzi, se plimbă peste taste.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Background", "Fundal"), new Rgb(8, 0, 22)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double r = 0, g = 0, b = 0, most = 0;
            for (int row = 0; row < Rows; row++)
                for (int n = 0; n < PerRow; n++)
                {
                    int spot = row * PerRow + n;
                    double x = Frac((n + row * .5 + .35 * Noise.Hash(spot, 3)) / PerRow + time * (row is 1 or 2 ? 2.3 : 1.8) / Around) * Around - 2.5;
                    double bend = (x - Keys.Width / 2) / (Keys.Width / 2);
                    double y = .5 + row * 1.75 + (row < 2 ? -.35 : .35) * bend * bend + .3 * Math.Sin(time * .6 + spot * 2.1);
                    double dx = Math.Max(0, Math.Abs(k.CenterX - x) - (k.W - 1) / 2), dy = k.CenterY - y;
                    double light = Math.Max(0, 1 - Math.Sqrt(dx * dx + dy * dy) / 1.6);
                    if (light == 0) continue;
                    light = Noise.Smooth(light) * (.8 + .2 * Math.Sin(time * 3 + spot * 1.7)) / Math.Sqrt(k.W); // a spot covers only a part of a wide key
                    var c = Rgb.FromHue(spot * .382 + time * .03);
                    (r, g, b, most) = (r + c.R * light, g + c.G * light, b + c.B * light, Math.Max(most, light));
                }
            double top = Math.Max(255, Math.Max(r, Math.Max(g, b))); // where spots cross, their colours add up
            var back = Colors[0].Scale(1 - most);
            keys[i] = new(Byte(back.R + r * 255 / top), Byte(back.G + g * 255 / top), Byte(back.B + b * 255 / top));
        }
    }

    static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 255));
}

/// <summary>One small flame in a dark room. It hardly moves; only its glow breathes a little.</summary>
public sealed class Candle : KeyEffect
{
    const double Foot = 5.1, Tall = 4.1; // where the flame stands and how high it is

    public override string Id => "candle";
    public override string Name => Lang.T("Candle", "Lumânare");
    public override string About => Lang.T("One small, very quiet flame in the middle, with a warm glow around it.", "O flacără mică și foarte liniștită în mijloc, cu o lumină caldă în jur.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Flame", "Flacără"), new Rgb(255, 120, 10)), (Lang.T("Room", "Cameră"), new Rgb(6, 1, 0)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        double breath = Noise.At(time * .55, 2), tall = Tall * (.9 + .16 * breath), lean = (Noise.At(time * .4, 8) - .5) * 1.5;
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double up = (Foot - k.CenterY) / tall; // 0 at the wick, 1 at the tip
            double x = 6.9 + lean * Math.Max(0, up) * Math.Max(0, up);
            double off = Math.Max(0, Math.Abs(k.CenterX - x) - (k.W - 1) / 2);
            double dy = k.CenterY - 3.6, far = Math.Sqrt(off * off + dy * dy * 1.3);
            var c = Rgb.Lerp(Colors[1], Colors[0], (.3 + .1 * breath) * Math.Exp(-far * far / 9)); // the glow

            double wide = up is < -.12 or > 1.12 ? 0 : 1.25 * Math.Pow(Math.Clamp(1.12 - up, 0, 1), .7) * Math.Min(1, (up + .5) / .6);
            double flame = wide == 0 ? 0 : Math.Clamp((wide - off) / .7 + .15, 0, 1) * Math.Min(1, wide * 2.5); // the tip appears softly
            var body = Rgb.Lerp(Colors[0], new Rgb(255, 215, 110), Math.Clamp(1.1 - off * 1.1 - Math.Abs(up - .35), 0, 1)); // brightest in its heart
            keys[i] = Rgb.Lerp(c, body, flame);
        }
    }
}

/// <summary>Embers that glow and fade slowly on the lower rows, with a spark flying up now and then.</summary>
public sealed class Fireplace : SteppedEffect
{
    readonly Random random = new();
    readonly List<(double X, double Y, double Speed, double Sway, double Age)> sparks = new();
    double next;

    public override string Id => "fireplace";
    public override string Name => Lang.T("Fireplace", "Șemineu");
    public override string About => Lang.T("Embers glow slowly on the lower rows, and a spark flies up now and then.", "Jarul mocnește încet pe rândurile de jos, iar din când în când sare o scânteie.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Embers", "Jar"), new Rgb(255, 45, 0)), (Lang.T("Sparks", "Scântei"), new Rgb(255, 200, 80)), (Lang.T("Background", "Fundal"), new Rgb(10, 1, 0)) };

    protected override void Restart()
    {
        sparks.Clear();
        next = 1;
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        if ((next -= dt) <= 0)
        {
            for (int n = random.Next(5) == 0 ? 3 : 1; n > 0; n--) // rarely, a log cracks and a few fly at once
                sparks.Add((2 + random.NextDouble() * 12, 5, 2.2 + random.NextDouble() * 1.6, random.NextDouble() * 6.3, 0));
            next = 1.4 + random.NextDouble() * 3.2;
        }
        for (int n = sparks.Count - 1; n >= 0; n--)
        {
            var s = sparks[n];
            s.Age += dt;
            s.Y -= s.Speed * dt;
            if (s.Y < -1) sparks.RemoveAt(n); else sparks[n] = s;
        }

        double draft = .85 + .3 * Noise.At(time * .25, 5); // air makes all of it glow a little more, then less
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double depth = Math.Clamp((k.CenterY - 1.6) / 4.1, 0, 1); // embers only below, their light reaches a little higher
            double coal = .6 * Noise.At(k.CenterX * .8, k.CenterY * 1.1 + time * .16) + .4 * Noise.At(k.CenterX * 1.7 + 30, k.CenterY * 1.6 - time * .3);
            double heat = Math.Clamp(depth * depth * (.2 + 1.15 * coal) * draft, 0, 1);
            var c = Rgb.Lerp(Colors[2], Colors[0], heat);
            c = Rgb.Lerp(c, Colors[1], .55 * Math.Clamp((heat - .62) / .38, 0, 1)); // the hottest coals turn yellow
            foreach (var s in sparks)
            {
                double x = s.X + Math.Sin(s.Age * 2.6 + s.Sway) * .7, dx = Math.Max(0, Math.Abs(k.CenterX - x) - (k.W - 1) / 2), dy = k.CenterY - s.Y;
                double light = 1 - Math.Sqrt(dx * dx + (dy > 0 ? dy * dy * .35 : dy * dy)) / 1.05; // a short tail below
                if (light > 0) c = Rgb.Lerp(c, Colors[1], Math.Min(1, light * 1.3) * Math.Clamp((s.Y + 1) / 3, 0, 1));
            }
            keys[i] = c;
        }
    }
}

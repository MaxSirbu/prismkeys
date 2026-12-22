namespace PrismKeys;

/// <summary>What the typing effects need to know about a key.</summary>
static class Typing
{
    public static int Space => Keys.Current.Space;
    public static int Enter => Keys.Current.Enter;
    public static int Backspace => Keys.Current.Backspace;

    public static bool IsLetter(int key) => Keys.All[key].Vk is >= 'A' and <= 'Z';

    /// <summary>Keys that put a character on the screen, other than Space.</summary>
    public static bool IsCharacter(int key) => IsLetter(key) || Keys.All[key].Vk is >= '0' and <= '9' or >= 0xBA and <= 0xC0 or >= 0xDB and <= 0xDE or 0xE2 or >= 0x60 and <= 0x6F;

    /// <summary>From a point to the key, where a wide or tall key counts along its whole length.</summary>
    public static double Distance(LedKey k, double x, double y)
    {
        double dx = Math.Max(0, Math.Abs(k.CenterX - x) - (k.W - 1) / 2), dy = Math.Max(0, Math.Abs(k.CenterY - y) - (k.H - 1) / 2);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

/// <summary>Every key pressed blows a shimmering bubble that grows, drifts up and bursts.</summary>
public sealed class SoapBubbles : ReactiveEffect
{
    const double Grow = 1.5, Burst = .4, Size = 2.1;
    readonly Random random = new();
    readonly List<(double X, double Y, double Start, double Life, double Hue)> bubbles = new();

    public override string Id => "bubbles";
    public override string Name => Lang.T("Soap bubbles", "Baloane de săpun");
    public override string About => Lang.T("Every key you press blows a bubble that shimmers, drifts up and bursts.", "Fiecare tastă apăsată umflă un balon care sclipește, urcă ușor și se sparge.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Background", "Fundal"), new Rgb(0, 6, 26)) };

    protected override void Clear() => bubbles.Clear();

    protected override void Pressed(int key, double time)
    {
        if (bubbles.Count >= 30) bubbles.RemoveAt(0);
        bubbles.Add((Keys.All[key].CenterX, Keys.All[key].CenterY, time, Grow + random.NextDouble() * .5, random.NextDouble()));
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        bubbles.RemoveAll(b => time - b.Start > b.Life + Burst);
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            var c = Colors[0];
            foreach (var b in bubbles)
            {
                double age = time - b.Start, burst = Math.Max(0, age - b.Life) / Burst;
                double y = b.Y - Math.Min(age, b.Life) * .35, far = Typing.Distance(k, b.X, y);
                double size = Size * (1 - Math.Exp(-Math.Min(age, b.Life) * 2.4)) + burst * 1.8;
                double film = Math.Max(0, 1 - Math.Abs(far - size) / .68);
                double light = burst > 0 ? film * (1 - burst) * (Noise.Hash(i, (int)(b.Hue * 1000)) > .45 ? 1 : .2) : Math.Max(film, far < size ? .22 : 0); // it bursts into drops
                if (light <= 0) continue;
                var color = Rgb.Lerp(Rgb.FromHue(b.Hue + Math.Atan2(k.CenterY - y, k.CenterX - b.X) / (2 * Math.PI) + age * .25), new Rgb(255, 255, 255), burst > 0 ? .5 : .12);
                c = Rgb.Lerp(c, color, light);
            }
            keys[i] = c;
        }
    }
}

/// <summary>Small lights rest all over the keyboard. The key pressed pulls the ones around it close, then lets them go back.</summary>
public sealed class Magnet : ReactiveEffect
{
    const double Near = 1.2;
    static readonly (double X, double Y)[] Pattern =
    {
        (.6, .6), (4.5, .5), (8.8, .5), (13, .6), (2.4, 2.3), (6.4, 2.2), (10.6, 2.3), (14.8, 2.4),
        (.9, 4.2), (4.6, 4), (8.4, 4.2), (12, 3.9), (15.4, 5), (2, 5.7),
    };

    readonly (double X, double Y)[] Home = Rest();
    readonly (double X, double Y, double Vx, double Vy)[] lights;
    int Lights => lights.Length;

    public Magnet() => lights = new (double, double, double, double)[Home.Length];

    /// <summary>The same pattern for every keyboard: cut short on a narrow one, repeated on a wide one.</summary>
    static (double X, double Y)[] Rest() => Enumerable.Range(0, (int)Math.Ceiling(Keys.Width / 16))
        .SelectMany(n => Pattern.Select(p => (X: p.X + n * 16, Y: p.Y * Keys.Current.Down))).Where(p => p.X < Keys.Width).ToArray();

    readonly List<(double X, double Y, double Start)> pulls = new();
    readonly double[] pole = new double[Keys.Count];

    public override string Id => "magnet";
    public override string Name => "Magnet";
    public override string About => Lang.T("Small lights rest all over the keyboard. Every key you press pulls the ones around it close, then lets them drift back.",
        "Luminițe stau răspândite pe toată tastatura. Fiecare tastă apăsată le atrage pe cele din jur, apoi le lasă să plece la loc.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Lights", "Lumini"), new Rgb(0, 200, 255)), (Lang.T("Pulled", "Atrase"), new Rgb(255, 30, 90)), (Lang.T("Background", "Fundal"), new Rgb(3, 2, 18)) };

    protected override void Clear()
    {
        for (int n = 0; n < Lights; n++) lights[n] = (Home[n].X, Home[n].Y, 0, 0);
        pulls.Clear();
        Array.Clear(pole);
    }

    protected override void Pressed(int key, double time)
    {
        if (pulls.Count >= 12) pulls.RemoveAt(0);
        pulls.Add((Keys.All[key].CenterX, Keys.All[key].CenterY, time));
        pole[key] = 1;
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        pulls.RemoveAll(p => time - p.Start > 1.6);
        int steps = Math.Max(1, (int)Math.Ceiling(dt / .012)); // small steps, so a slow frame does not fling the lights away
        double h = dt / steps, slow = Math.Exp(-h * 4.5);
        for (int step = 0; step < steps; step++)
            for (int n = 0; n < Lights; n++)
            {
                var (x, y, vx, vy) = lights[n];
                double ax = (Home[n].X - x) * 9, ay = (Home[n].Y - y) * 9;
                foreach (var p in pulls)
                {
                    double dx = p.X - x, dy = p.Y - y, far = Math.Sqrt(dx * dx + dy * dy);
                    double pull = 150 * Math.Exp(-(time - p.Start) * 1.9) * Math.Exp(-far / 3.2) * Math.Min(1, far / .8);
                    if (far > .01) (ax, ay) = (ax + dx / far * pull, ay + dy / far * pull);
                }
                (vx, vy) = ((vx + ax * h) * slow, (vy + ay * h) * slow);
                lights[n] = (x + vx * h, y + vy * h, vx, vy);
            }

        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double light = 0, moved = 0;
            for (int n = 0; n < Lights; n++)
            {
                double l = 1 - Typing.Distance(k, lights[n].X, lights[n].Y) / Near;
                if (l <= 0) continue;
                double away = Math.Abs(lights[n].X - Home[n].X) + Math.Abs(lights[n].Y - Home[n].Y);
                light += l;
                moved += l * Math.Min(1, away / 1.4);
            }
            var c = light > 0 ? Rgb.Lerp(Colors[0], Colors[1], moved / light) : Colors[0];
            keys[i] = Rgb.Lerp(Rgb.Lerp(Colors[2], c, Math.Min(1, light * 1.25)), new Rgb(255, 255, 255), pole[i] * .8);
            pole[i] *= Math.Exp(-dt * 5);
        }
    }
}

/// <summary>
/// The keys used most today glow the hottest. Only how often each key was pressed is counted, never in what order, and only while
/// the effect plays. The counts live in memory: they start over at midnight and are gone when the app closes.
/// </summary>
public sealed class TodaysMap : ReactiveEffect
{
    internal Func<DateTime> Now = () => DateTime.Now; // tests set the day
    readonly int[] presses = new int[Keys.Count];
    readonly double[] shown = new double[Keys.Count], flash = new double[Keys.Count];
    DateTime day;

    public override string Id => "today";
    public override string Name => Lang.T("Today's map", "Harta zilei");
    public override string About => Lang.T(
        "The keys you used most today glow the hottest. Presses are counted only while this effect plays. The counts are never saved: they start over at midnight or when the app closes.",
        "Tastele folosite cel mai mult azi strălucesc cel mai tare. Apăsările se numără doar cât merge efectul. Nu se salvează nicăieri: o iau de la capăt la miezul nopții sau când se închide aplicația.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Rarely", "Rar"), new Rgb(0, 40, 160)), (Lang.T("Often", "Des"), new Rgb(255, 0, 140)), (Lang.T("Most", "Cel mai des"), new Rgb(255, 220, 40)), (Lang.T("Not used", "Nefolosite"), new Rgb(2, 3, 14)) };

    protected override void Clear() => Array.Clear(flash); // choosing the effect again keeps the day's counts

    protected override void Pressed(int key, double time)
    {
        presses[key]++;
        flash[key] = 1;
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        var today = Now().Date;
        if (today != day)
        {
            if (day != default) Array.Clear(presses);
            day = today;
        }
        double most = Math.Max(5, presses.Max()); // the first few presses do not turn a key hot at once
        for (int i = 0; i < keys.Length; i++)
        {
            double wanted = presses[i] == 0 ? 0 : .22 + .78 * Math.Sqrt(presses[i] / most); // the square root keeps rarer keys apart too
            shown[i] += (wanted - shown[i]) * (1 - Math.Exp(-dt * 4));
            double s = shown[i];
            var c = s < .22 ? Rgb.Lerp(Colors[3], Colors[0], s / .22) : s < .65 ? Rgb.Lerp(Colors[0], Colors[1], (s - .22) / .43) : Rgb.Lerp(Colors[1], Colors[2], (s - .65) / .35);
            keys[i] = Rgb.Lerp(c, new Rgb(255, 255, 255), flash[i] * .6);
            flash[i] *= Math.Exp(-dt * 5);
        }
    }
}

/// <summary>The keys typed stay lit, and Backspace puts out the last one, then the one before it.</summary>
public sealed class Eraser : ReactiveEffect
{
    const int Remembered = 30;
    const double Stay = 20, Fade = 4;
    readonly List<(int Key, double Time)> typed = new();
    readonly double[] shown = new double[Keys.Count], erased = new double[Keys.Count], touched = new double[Keys.Count];

    public override string Id => "eraser";
    public override string Name => Lang.T("Eraser", "Ștergere");
    public override string About => Lang.T("The keys you type stay lit. Backspace puts out the last one, then the one before it.",
        "Tastele pe care scrii rămân aprinse. Backspace o stinge pe ultima, apoi pe cea dinaintea ei.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Typed", "Scrise"), new Rgb(0, 230, 120)), (Lang.T("Erased", "Șterse"), new Rgb(255, 20, 20)), (Lang.T("Background", "Fundal"), new Rgb(2, 4, 12)) };

    protected override void Clear()
    {
        typed.Clear();
        Array.Clear(shown);
        Array.Clear(erased);
        Array.Clear(touched);
    }

    protected override void Pressed(int key, double time)
    {
        touched[key] = 1;
        if (key == Typing.Backspace)
        {
            erased[key] = 1;
            if (typed.Count == 0) return;
            erased[typed[^1].Key] = 1;
            typed.RemoveAt(typed.Count - 1);
        }
        else if (Typing.IsCharacter(key) || key == Typing.Space)
        {
            typed.Add((key, time));
            if (typed.Count > Remembered) typed.RemoveAt(0);
        }
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        typed.RemoveAll(t => time - t.Time > Stay + Fade);
        for (int i = 0; i < keys.Length; i++)
        {
            double wanted = 0;
            foreach (var t in typed) if (t.Key == i) wanted = Math.Max(wanted, .75 * Math.Clamp((Stay + Fade - (time - t.Time)) / Fade, 0, 1));
            shown[i] += (wanted - shown[i]) * (1 - Math.Exp(-dt * 14));
            keys[i] = Rgb.Lerp(Rgb.Lerp(Colors[2], Colors[0], Math.Max(shown[i], touched[i])), Colors[1], erased[i]);
            touched[i] *= Math.Exp(-dt * 5);
            erased[i] *= Math.Exp(-dt * 4.5);
        }
    }
}

/// <summary>Keys glow a little when pressed; Enter sets off an explosion that sweeps over the whole keyboard.</summary>
public sealed class ExplosiveEnter : ReactiveEffect
{
    const double Pace = 13;
    readonly double X = Typing.Enter < 0 ? Keys.Width : Keys.All[Typing.Enter].CenterX, Y = Typing.Enter < 0 ? Keys.Height / 2 : Keys.All[Typing.Enter].CenterY;
    readonly double[] glow = new double[Keys.Count];
    readonly List<double> blasts = new(); // when each one started

    public override string Id => "enter";
    public override string Name => Lang.T("Explosive Enter", "Enter exploziv");
    public override string About => Lang.T("Keys glow a little when you press them. Enter sets off a big wave that sweeps over the whole keyboard.",
        "Tastele se luminează puțin când le apeși. Enter pornește o undă mare care trece peste toată tastatura.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Keys", "Taste"), new Rgb(90, 60, 255)), (Lang.T("Explosion", "Explozie"), new Rgb(255, 90, 0)), (Lang.T("Background", "Fundal"), new Rgb(3, 1, 12)) };

    protected override void Clear()
    {
        Array.Clear(glow);
        blasts.Clear();
    }

    protected override void Pressed(int key, double time)
    {
        glow[key] = 1;
        if (key != Typing.Enter) return;
        if (blasts.Count >= 5) blasts.RemoveAt(0);
        blasts.Add(time);
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        blasts.RemoveAll(b => time - b > 3.5);
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            var c = Rgb.Lerp(Colors[2], Colors[0], glow[i] * .8);
            glow[i] *= Math.Exp(-dt * 2.6);
            double far = Typing.Distance(k, X, Y);
            foreach (double start in blasts)
            {
                double age = time - start, behind = age * Pace - far; // how far the front has gone past this key
                double heat = behind < 0 ? Math.Max(0, 1 + behind / .9) : Math.Exp(-behind / 3.6) * (.8 + .2 * Noise.At(k.CenterX * 1.3 + age * 3, k.CenterY * 1.3)); // embers glow unevenly behind it
                double white = Math.Max(Math.Max(0, 1 - Math.Abs(behind) / 1.1) * .75, Math.Exp(-age * 7) * Math.Max(0, 1 - far / 5)); // the front, and the flash at Enter
                c = Rgb.Lerp(Rgb.Lerp(c, Colors[1], heat), new Rgb(255, 240, 190), white);
            }
            keys[i] = c;
        }
    }
}

/// <summary>A line of light joins the letters of the word being typed. Space or Enter wipes it away.</summary>
public sealed class WordTrail : ReactiveEffect
{
    const int Longest = 24;
    const double DrawIn = .13, Wipe = .55, Stay = 20;
    readonly List<(int Key, double Time)> word = new();
    readonly List<(int Key, double Time)> old = new(); // the word that is being wiped away
    readonly double[] touched = new double[Keys.Count];
    double wiped, last;

    public override string Id => "word";
    public override string Name => Lang.T("Word trail", "Urma cuvântului");
    public override string About => Lang.T("A line of light joins the letters of the word you type. Space or Enter wipes it away, Backspace takes back the last letter.",
        "O linie de lumină leagă literele cuvântului pe care îl scrii. Space sau Enter o șterge, iar Backspace ia înapoi ultima literă.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("First letters", "Primele litere"), new Rgb(0, 210, 255)), (Lang.T("Last letters", "Ultimele litere"), new Rgb(255, 0, 170)), (Lang.T("Background", "Fundal"), new Rgb(3, 2, 14)) };

    protected override void Clear()
    {
        word.Clear();
        old.Clear();
        Array.Clear(touched);
    }

    protected override void Pressed(int key, double time)
    {
        touched[key] = 1;
        last = time;
        if (key == Typing.Space || key == Typing.Enter) End(time);
        else if (key == Typing.Backspace) { if (word.Count > 0) word.RemoveAt(word.Count - 1); }
        else if (Typing.IsCharacter(key))
        {
            word.Add((key, time));
            if (word.Count > Longest) word.RemoveAt(0);
        }
    }

    void End(double time)
    {
        if (word.Count == 0) return;
        old.Clear();
        old.AddRange(word);
        word.Clear();
        wiped = time;
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        if (word.Count > 0 && time - last > Stay) End(time); // left alone, it goes too
        if (time - wiped > Wipe) old.Clear();
        for (int i = 0; i < keys.Length; i++)
        {
            var c = Trail(old, i, time, Colors[2], Math.Clamp((time - wiped) / Wipe, 0, 1));
            c = Trail(word, i, time, c, 0);
            keys[i] = Rgb.Lerp(c, new Rgb(255, 255, 255), touched[i] * .7);
            touched[i] *= Math.Exp(-dt * 6);
        }
    }

    /// <summary>The line as it looks on one key; gone is the part already wiped away, starting with the first letter.</summary>
    Rgb Trail(List<(int Key, double Time)> letters, int key, double time, Rgb under, double gone)
    {
        var k = Keys.All[key];
        double best = 0, where = 0;
        for (int n = 0; n < letters.Count; n++)
        {
            var to = Keys.All[letters[n].Key];
            var from = n == 0 ? to : Keys.All[letters[n - 1].Key];
            double drawn = Math.Clamp((time - letters[n].Time) / DrawIn, 0, 1); // the line runs quickly to the new letter
            double dx = (to.CenterX - from.CenterX) * drawn, dy = (to.CenterY - from.CenterY) * drawn, length = dx * dx + dy * dy;
            double along = length < 1e-6 ? 0 : Math.Clamp(((k.CenterX - from.CenterX) * dx + (k.CenterY - from.CenterY) * dy) / length, 0, 1);
            double light = 1 - Typing.Distance(k, from.CenterX + dx * along, from.CenterY + dy * along) / .85;
            double at = letters.Count < 2 ? 0 : Math.Max(0, n - 1 + along) / (letters.Count - 1);
            if (key == letters[n].Key && drawn > .7) light = 1;
            light *= Math.Clamp((at - gone) * 4 + 1 - gone, 0, 1);
            if (light > best) (best, where) = (light, at);
        }
        return best <= 0 ? under : Rgb.Lerp(under, Rgb.Lerp(Colors[0], Colors[1], where), best);
    }
}

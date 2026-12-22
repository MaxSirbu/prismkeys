using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace PrismKeys;

/// <summary>A city the user picked, with what Open-Meteo needs to know about it.</summary>
public sealed record WeatherPlace(string Name, double Latitude, double Longitude);

public enum Sky { Clear, PartlyCloudy, Cloudy, Fog, Drizzle, Rain, Snow, Storm }

/// <summary>The weather at the place right now. Strength is how hard it rains or snows, from 0 to 1.</summary>
public sealed record WeatherNow(Sky Sky, double Strength, bool Day, double Temperature, double Wind, DateTime Fetched)
{
    public string Describe()
    {
        string light = Strength < .4 ? Lang.T("Light ", "") : Strength > .8 ? Lang.T("Heavy ", "") : "";
        string strong = Strength < .4 ? Lang.T("", " slabă") : Strength > .8 ? Lang.T("", " puternică") : "";
        string what = Sky switch
        {
            Sky.Clear => Day ? Lang.T("Clear sky", "Senin") : Lang.T("Clear night", "Noapte senină"),
            Sky.PartlyCloudy => Lang.T("Partly cloudy", "Parțial înnorat"),
            Sky.Cloudy => Lang.T("Cloudy", "Înnorat"),
            Sky.Fog => Lang.T("Fog", "Ceață"),
            Sky.Drizzle => Lang.T("Drizzle", "Burniță"),
            Sky.Rain => light + Lang.T("rain", "Ploaie") + strong,
            Sky.Snow => light + Lang.T("snow", "Ninsoare") + strong,
            _ => Lang.T("Thunderstorm", "Furtună cu fulgere"),
        };
        what = char.ToUpper(what[0]) + what[1..];
        return string.Format(CultureInfo.CurrentCulture, "{0}, {1:0} °C", what, Temperature);
    }
}

/// <summary>
/// Asks Open-Meteo (open-meteo.com: free, no account, no key) for the weather at the user's city. It only asks while the
/// Weather effect plays, at most every 15 minutes, and sends nothing but the city's coordinates.
/// </summary>
sealed class WeatherSource
{
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);
    const int RetryMs = 2 * 60 * 1000;

    public static readonly WeatherSource Shared = new();
    static readonly HttpClient http = CreateClient();

    /// <summary>How pages are fetched. Tests answer for Open-Meteo.</summary>
    internal static Func<string, Task<string>> Get = url => http.GetStringAsync(url);

    readonly object gate = new();
    WeatherPlace? place;
    WeatherNow? latest;
    bool fetching;
    long retryAt;

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PrismKeys");
        return client;
    }

    public WeatherPlace? Place
    {
        get { lock (gate) return place; }
        set
        {
            lock (gate)
            {
                if (place == value) return;
                (place, latest, Problem, retryAt) = (value, null, null, 0);
            }
        }
    }

    /// <summary>Why the last try failed, or null.</summary>
    public string? Problem { get; private set; }

    public bool Fetching { get { lock (gate) return fetching; } }

    /// <summary>The weather as last fetched; asks again in the background when it is old. Called by the effect, on the player's thread.</summary>
    public WeatherNow? Latest()
    {
        lock (gate)
        {
            if (place == null) return null;
            bool old = latest == null || DateTime.UtcNow - latest.Fetched > Fresh;
            if (old && !fetching && Environment.TickCount64 >= retryAt)
            {
                fetching = true;
                var asked = place;
                Task.Run(() => Fetch(asked));
            }
            return latest;
        }
    }

    /// <summary>The weather as last fetched, without asking for more. For the window's status line.</summary>
    public WeatherNow? Known { get { lock (gate) return latest; } }

    async Task Fetch(WeatherPlace asked)
    {
        try
        {
            var url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0:0.####}&longitude={1:0.####}&current=weather_code,is_day,temperature_2m,wind_speed_10m",
                asked.Latitude, asked.Longitude);
            using var json = JsonDocument.Parse(await Get(url));
            var now = Read(json.RootElement.GetProperty("current"));
            lock (gate) if (place == asked) (latest, Problem) = (now, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            lock (gate)
            {
                if (place == asked) Problem = Lang.T("Could not reach Open-Meteo, trying again in 2 minutes.", "Nu am putut ajunge la Open-Meteo, încerc din nou peste 2 minute.");
                retryAt = Environment.TickCount64 + RetryMs;
            }
        }
        finally { lock (gate) fetching = false; }
    }

    internal static WeatherNow Read(JsonElement current)
    {
        var (sky, strength) = FromCode(current.GetProperty("weather_code").GetInt32());
        return new(sky, strength, current.GetProperty("is_day").GetInt32() == 1, current.GetProperty("temperature_2m").GetDouble(),
            current.GetProperty("wind_speed_10m").GetDouble(), DateTime.UtcNow);
    }

    /// <summary>The weather codes Open-Meteo uses (WMO), as a sky and a strength.</summary>
    internal static (Sky, double) FromCode(int code) => code switch
    {
        0 => (Sky.Clear, 0),
        1 => (Sky.Clear, 0),
        2 => (Sky.PartlyCloudy, 0),
        3 => (Sky.Cloudy, 0),
        45 or 48 => (Sky.Fog, 0),
        51 or 56 => (Sky.Drizzle, .3),
        53 => (Sky.Drizzle, .6),
        55 or 57 => (Sky.Drizzle, 1),
        61 or 66 or 80 => (Sky.Rain, .3),
        63 or 81 => (Sky.Rain, .6),
        65 or 67 or 82 => (Sky.Rain, 1),
        71 or 77 or 85 => (Sky.Snow, .3),
        73 => (Sky.Snow, .6),
        75 or 86 => (Sky.Snow, 1),
        >= 95 and <= 99 => (Sky.Storm, 1),
        _ => (Sky.Cloudy, 0),
    };

    /// <summary>Cities with this name, best match first. Only the name typed is sent.</summary>
    public static async Task<List<WeatherPlace>> Search(string name)
    {
        var url = "https://geocoding-api.open-meteo.com/v1/search?count=6&format=json&language=" + (Lang.Current.Romanian ? "ro" : "en")
            + "&name=" + Uri.EscapeDataString(name.Trim());
        using var json = JsonDocument.Parse(await Get(url));
        var found = new List<WeatherPlace>();
        if (!json.RootElement.TryGetProperty("results", out var results)) return found;
        foreach (var r in results.EnumerateArray())
        {
            var parts = new List<string> { r.GetProperty("name").GetString() ?? "" };
            foreach (var extra in new[] { "admin1", "country" })
                if (r.TryGetProperty(extra, out var v) && v.GetString() is { Length: > 0 } s && !parts.Contains(s)) parts.Add(s);
            found.Add(new(string.Join(", ", parts), r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble()));
        }
        return found;
    }
}

/// <summary>
/// The keyboard shows the weather outside: sun or stars, clouds drifting with the wind, rain, snow, fog or a thunderstorm.
/// Every part fades in and out on its own, so a change of weather is a slow change on the keyboard too.
/// </summary>
public sealed class Weather : SteppedEffect
{
    /// <summary>Where the weather comes from. Previews and tests put their own here.</summary>
    internal Func<WeatherNow?> Look = WeatherSource.Shared.Latest;

    readonly Random random = new();
    readonly List<(double X, double Y, double Speed, double Sway)> drops = new(), flakes = new();
    readonly double[] bolt = new double[Keys.Count];
    Scene now, target;
    double nextDrop, nextFlake, flash, nextFlash, drift;

    /// <summary>Everything that makes up the picture, so that one weather can glide into the next.</summary>
    internal record struct Scene(Rgb Top, Rgb Bottom, double Sun, double Stars, double Clouds, Rgb Cloud, double Fog, double Rain, double Snow, double Storm, double Waiting)
    {
        public static Scene Toward(Scene a, Scene b, double t) => new(
            Rgb.Lerp(a.Top, b.Top, t), Rgb.Lerp(a.Bottom, b.Bottom, t), a.Sun + (b.Sun - a.Sun) * t, a.Stars + (b.Stars - a.Stars) * t,
            a.Clouds + (b.Clouds - a.Clouds) * t, Rgb.Lerp(a.Cloud, b.Cloud, t), a.Fog + (b.Fog - a.Fog) * t, a.Rain + (b.Rain - a.Rain) * t,
            a.Snow + (b.Snow - a.Snow) * t, a.Storm + (b.Storm - a.Storm) * t, a.Waiting + (b.Waiting - a.Waiting) * t);
    }

    public override string Id => "weather";
    public override string Name => Lang.T("Weather", "Meteo");
    public override string About => Lang.T(
        "The keyboard shows the weather in your city: sun or stars, clouds, rain, snow, fog or a thunderstorm. Only the coordinates of the city you type are sent to Open-Meteo, every 15 minutes while this effect plays.",
        "Tastatura arată vremea din orașul tău: soare sau stele, nori, ploaie, ninsoare, ceață sau furtună. Doar coordonatele orașului pe care îl scrii se trimit la Open-Meteo, o dată la 15 minute, cât timp merge efectul.");

    internal static Scene For(WeatherNow? w)
    {
        if (w == null) return new(new(14, 22, 48), new(26, 40, 80), 0, 0, 0, Rgb.Black, 0, 0, 0, 0, 1);
        bool day = w.Day;
        Rgb D(Rgb a, Rgb b) => day ? a : b;
        double s = w.Strength;
        return w.Sky switch
        {
            Sky.Clear => new(D(new(10, 95, 255), new(0, 2, 22)), D(new(90, 180, 255), new(4, 10, 48)), day ? 1 : 0, day ? 0 : 1, 0, Rgb.Black, 0, 0, 0, 0, 0),
            Sky.PartlyCloudy => new(D(new(15, 100, 245), new(0, 2, 22)), D(new(95, 175, 250), new(4, 10, 45)), day ? .8 : 0, day ? 0 : .7, .45, D(new(235, 240, 250), new(60, 66, 90)), 0, 0, 0, 0, 0),
            Sky.Cloudy => new(D(new(62, 70, 90), new(10, 12, 22)), D(new(92, 100, 120), new(20, 22, 36)), 0, 0, .6, D(new(185, 190, 202), new(52, 56, 74)), 0, 0, 0, 0, 0),
            Sky.Fog => new(D(new(150, 155, 165), new(34, 36, 44)), D(new(175, 178, 186), new(44, 46, 54)), 0, 0, 0, Rgb.Black, 1, 0, 0, 0, 0),
            Sky.Drizzle => new(D(new(55, 65, 88), new(8, 10, 20)), D(new(90, 98, 118), new(16, 18, 30)), 0, 0, .7, D(new(140, 146, 160), new(38, 42, 56)), 0, 3 + 6 * s, 0, 0, 0),
            Sky.Rain => new(D(new(35, 45, 70), new(5, 7, 18)), D(new(60, 70, 95), new(12, 14, 28)), 0, 0, .6, D(new(110, 118, 135), new(30, 34, 48)), 0, 8 + 22 * s, 0, 0, 0),
            Sky.Snow => new(D(new(55, 68, 100), new(6, 9, 28)), D(new(95, 108, 140), new(14, 18, 42)), 0, 0, .4, D(new(170, 178, 196), new(42, 46, 64)), 0, 0, 3 + 7 * s, 0, 0),
            _ => new(D(new(14, 14, 32), new(3, 3, 12)), D(new(28, 28, 52), new(8, 8, 22)), 0, 0, .5, D(new(70, 72, 96), new(22, 22, 36)), 0, 30, 0, 1, 0),
        };
    }

    protected override void Restart()
    {
        drops.Clear();
        flakes.Clear();
        Array.Clear(bolt);
        var w = Look();
        now = target = For(w);
        (flash, nextFlash, drift) = (0, 2, 0);
        for (int i = 0; i < now.Snow * 1.6 * Keys.Current.Across; i++) flakes.Add((random.NextDouble() * Keys.Width, random.NextDouble() * Keys.Height, .8 + random.NextDouble() * .7, random.NextDouble() * 6.3)); // snow is already falling
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        var w = Look();
        target = For(w);
        now = Scene.Toward(now, target, 1 - Math.Exp(-dt * .5)); // a new weather takes a few seconds to settle in
        drift += dt * (.25 + (w?.Wind ?? 8) / 45); // clouds and slanted rain follow the wind

        for (nextDrop -= dt * now.Rain * Keys.Current.Across; nextDrop <= 0; nextDrop += .4 + random.NextDouble() * 1.2)
            drops.Add((random.NextDouble() * (Keys.Width + 2) - 1, -.6, 7 + random.NextDouble() * 4, 0));
        for (nextFlake -= dt * now.Snow * Keys.Current.Across; nextFlake <= 0; nextFlake += .4 + random.NextDouble() * 1.2)
            flakes.Add((random.NextDouble() * Keys.Width, -.6, .8 + random.NextDouble() * .7, random.NextDouble() * 6.3));
        Move(drops, dt, 3.2);
        Move(flakes, dt, .6);

        flash *= Math.Exp(-dt * 6);
        for (int i = 0; i < bolt.Length; i++) bolt[i] *= Math.Exp(-dt * 5);
        if (now.Storm > .5 && (nextFlash -= dt) <= 0)
        {
            flash = 1;
            nextFlash = 3 + random.NextDouble() * 6;
            double x = 1 + random.NextDouble() * (Keys.Width - 2);
            for (int i = 0; i < bolt.Length; i++) // a jagged bolt from the top down
            {
                var k = Keys.All[i];
                double path = x + Math.Sin(k.CenterY * 2.3 + x) * .9;
                if (Math.Abs(k.CenterX - path) < k.W / 2 + .35) bolt[i] = 1;
            }
        }

        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double down = k.CenterY / Keys.Height;
            var c = Rgb.Lerp(now.Top, now.Bottom, down);
            if (now.Waiting > 0) c = c.Scale(1 - now.Waiting * .35 * (.5 + .5 * Math.Cos(time * 2 * Math.PI / 4)));

            if (now.Sun > 0) // the sun sits above the top right corner
            {
                double dx = k.CenterX - (Keys.Width - 1.8), dy = k.CenterY + .6;
                double glow = Math.Min(1, 1.3 * Math.Exp(-(dx * dx + dy * dy) / 18)) * (.9 + .1 * Math.Sin(time * 1.3));
                c = Rgb.Lerp(c, new Rgb(255, 205, 60), glow * now.Sun * (1 - now.Clouds * .6));
            }
            if (now.Stars > 0)
            {
                double h = Noise.Hash(i, 7);
                if (h > .8) c = Rgb.Lerp(c, new Rgb(235, 235, 255), now.Stars * (1 - now.Clouds) * (.25 + .75 * Math.Pow(.5 + .5 * Math.Sin(time * (.8 + h * 1.5) + h * 40), 3)));
            }
            if (now.Clouds > 0)
            {
                double n = .75 * Noise.At(k.CenterX * .17 - drift * .6, k.CenterY * .28 + 3) + .25 * Noise.At(k.CenterX * .45 - drift, k.CenterY * .6 + 9); // big soft clouds
                double edge = 1 - now.Clouds;
                double cover = Noise.Smooth(Math.Clamp((n - edge + .18) / .36, 0, 1));
                c = Rgb.Lerp(c, now.Cloud, cover * Math.Min(1, now.Clouds * 1.5));
            }
            if (now.Fog > 0)
            {
                double haze = .3 + .6 * Noise.At(k.CenterX * .2 - time * .15, k.CenterY * .3 + time * .06); // banks of fog that roll past slowly
                c = Rgb.Lerp(c, Rgb.Lerp(now.Bottom, new Rgb(255, 255, 255), .6), haze * now.Fog);
            }

            double rain = 0, snow = 0;
            foreach (var d in drops)
            {
                double across = Math.Max(0, Math.Abs(k.CenterX - d.X) - k.W / 2 + .45), above = d.Y - k.CenterY;
                if (across > .6 || above < -.6 || above > 3.2) continue;
                rain = Math.Max(rain, (1 - across / .6) * (above < 0 ? 1 + above / .6 : 1 - above / 3.2));
            }
            foreach (var f in flakes)
            {
                double fx = f.X + Math.Sin(time * 1.1 + f.Sway) * .6;
                double across = Math.Max(0, Math.Abs(k.CenterX - fx) - k.W / 2 + .5), dy = k.CenterY - f.Y;
                snow = Math.Max(snow, 1 - Math.Sqrt(across * across + dy * dy) / 1.0);
            }
            if (rain > 0) c = Rgb.Lerp(c, w?.Day == false ? new Rgb(60, 120, 235) : new Rgb(110, 175, 255), rain);
            if (snow > 0) c = Rgb.Lerp(c, new Rgb(240, 245, 255), snow);
            if (flash > .01 || bolt[i] > .01) c = Rgb.Lerp(c, new Rgb(215, 220, 255), Math.Max(flash * .55, bolt[i]));
            keys[i] = c;
        }
    }

    static void Move(List<(double X, double Y, double Speed, double Sway)> list, double dt, double tail)
    {
        for (int n = list.Count - 1; n >= 0; n--)
        {
            var p = list[n];
            p.Y += p.Speed * dt;
            if (p.Y > Keys.Height + tail) list.RemoveAt(n); else list[n] = p;
        }
    }
}

using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PrismKeys;

/// <summary>A user-drawn animation. Frames are replaced, never changed in place, so the player can read them safely.</summary>
public sealed class Animation : ILightSource
{
    public const int MinFrameMs = 40, MaxFrameMs = 2000, MaxFrames = 1000;

    readonly object gate = new();
    List<Rgb[]> frames = new() { new Rgb[Keys.Count] };
    int frameMs = 150;

    public string Name { get; set; } = Lang.T("New animation", "Animație nouă"); // a property, so the list can bind to it
    public string? Path;
    public bool Smooth;
    public int FrameMs { get => frameMs; set => frameMs = Math.Clamp(value, MinFrameMs, MaxFrameMs); }

    /// <summary>When set, this frame is shown instead of playing (used while drawing).</summary>
    public int? HeldFrame;

    public int FrameCount { get { lock (gate) return frames.Count; } }
    public Rgb[] Frame(int i) { lock (gate) return frames[i]; }
    public Rgb[][] Snapshot() { lock (gate) return frames.ToArray(); }
    public void Restore(Rgb[][] snapshot) { lock (gate) frames = snapshot.ToList(); }
    public void SetFrame(int i, Rgb[] colors) { lock (gate) frames[i] = colors; }
    public void Insert(int i, Rgb[] colors) { lock (gate) frames.Insert(i, colors); }
    public void Remove(int i) { lock (gate) if (frames.Count > 1) frames.RemoveAt(i); }
    public void Swap(int a, int b) { lock (gate) (frames[a], frames[b]) = (frames[b], frames[a]); }

    public int FrameAt(double time) { lock (gate) return (int)(time * 1000 / FrameMs) % frames.Count; }

    public void Render(double time, Span<Rgb> keys) => Render(time, keys, HeldFrame);

    /// <summary>Plays it through, whatever frame the editor holds.</summary>
    public void Play(double time, Span<Rgb> keys) => Render(time, keys, null);

    void Render(double time, Span<Rgb> keys, int? hold)
    {
        Rgb[] now, next;
        double part = 0;
        lock (gate)
        {
            if (hold is int held) now = next = frames[Math.Clamp(held, 0, frames.Count - 1)];
            else
            {
                double position = time * 1000 / FrameMs % frames.Count;
                now = frames[(int)position];
                next = frames[((int)position + 1) % frames.Count];
                part = Smooth ? position - (int)position : 0;
            }
        }
        for (int i = 0; i < keys.Length; i++) keys[i] = part == 0 ? now[i] : Rgb.Lerp(now[i], next[i], part);
    }

    public static Animation FromFrames(List<Rgb[]> frames, int frameMs, bool smooth)
    {
        if (frames.Count is 0 or > MaxFrames) throw new ArgumentOutOfRangeException(nameof(frames));
        return new Animation { frames = frames, FrameMs = frameMs, Smooth = smooth };
    }

    // ---- files: { "name", "frameMs", "smooth", "frames": [ { "Esc": "#FF0000", ... } ] }, unlit keys are left out

    sealed record FileData(string? Name, int FrameMs, bool Smooth, List<Dictionary<string, string>?>? Frames);
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(new FileData(Name, FrameMs, Smooth, Snapshot().Select(f =>
        Enumerable.Range(0, f.Length).Where(i => !f[i].IsBlack).ToDictionary(i => Keys.All[i].Id, i => f[i].ToString())).ToList<Dictionary<string, string>?>()), Json);

    public static Animation FromJson(string text)
    {
        var data = JsonSerializer.Deserialize<FileData>(text, Json);
        if (data?.Frames is not { Count: > 0 }) throw new InvalidDataException(Lang.T("The file has no frames.", "Fișierul nu conține cadre."));
        if (data.Frames.Count > MaxFrames) throw new InvalidDataException(Lang.T($"The file has more than {MaxFrames} frames.", $"Fișierul are peste {MaxFrames} de cadre."));
        var frames = data.Frames.Select(f =>
        {
            var colors = new Rgb[Keys.Count];
            foreach (var (id, color) in f ?? new())
                if (Keys.IndexOf(id) is >= 0 and var i && Rgb.TryParse(color, out var c)) colors[i] = c;
            return colors;
        }).ToList();
        var name = string.IsNullOrWhiteSpace(data.Name) ? Lang.T("Animation", "Animație") : data.Name.Trim();
        return new Animation { Name = name.Length > 60 ? name[..60] : name, FrameMs = data.FrameMs, Smooth = data.Smooth, frames = frames };
    }
}

public sealed class Settings
{
    public string Selected { get; set; } = "christmas";
    public double Brightness { get; set; } = 1;
    public string Color { get; set; } = "#FF0000";
    public string Language { get; set; } = "en"; // or "ro"
    public bool CloseToTray { get; set; } = true;
    public bool StartInTray { get; set; } = true;
    public bool TrayExplained { get; set; }
    public bool ShowVolume { get; set; } = true;
    public string EffectView { get; set; } = "cards"; // or "list"
    public string EffectSort { get; set; } = "mine"; // or "name", "recent", "most"
    public Dictionary<string, EffectUse> Used { get; set; } = new(); // by effect id: only when it was last started and how often
    public bool BrightnessKeys { get; set; } = true; // Ctrl+Alt+Up and Down
    public List<string> Favorites { get; set; } = new(); // effect ids; they keep their place in the list
    public List<string> Order { get; set; } = new(); // all effect ids once the user has moved one; empty means the usual order
    public Dictionary<string, EffectSettings> Effects { get; set; } = new();
    public WeatherPlace? WeatherPlace { get; set; } // the city the Weather effect shows, as the user picked it
    public sealed record EffectSettings(double Speed, string[] Colors);
    public sealed record EffectUse(DateTime Last, int Count);
}

/// <summary>Animations live in Documents\PrismKeys, one shareable file each; settings sit next to them.</summary>
public sealed class Store
{
    internal const string FolderName = "PrismKeys", SettingsName = "settings.config";
    readonly string folder, settingsPath;

    public Store(string? folder = null)
    {
        this.folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), FolderName);
        Directory.CreateDirectory(this.folder);
        settingsPath = Path.Combine(this.folder, SettingsName);
    }

    public List<Animation> LoadAll(out List<string> unreadable)
    {
        unreadable = new();
        var list = new List<Animation>();
        foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
            try { list.Add(Load(file)); }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException) { unreadable.Add(Path.GetFileName(file)); }
        return list;
    }

    static Animation Load(string file)
    {
        var a = Animation.FromJson(File.ReadAllText(file));
        a.Path = file;
        return a;
    }

    /// <summary>Copies someone else's file in as a new animation; the original is left alone.</summary>
    public Animation Import(string file)
    {
        var a = Animation.FromJson(File.ReadAllText(file));
        Save(a);
        return a;
    }

    /// <summary>Writes the animation; the file name follows the animation's name.</summary>
    public void Save(Animation a)
    {
        var target = FreePath(a);
        Write(target, a.ToJson());
        if (a.Path != null && !a.Path.Equals(target, StringComparison.OrdinalIgnoreCase)) File.Delete(a.Path);
        a.Path = target;
    }

    public void Delete(Animation a)
    {
        if (a.Path == null || !File.Exists(a.Path)) return;
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(a.Path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    string FreePath(Animation a)
    {
        var clean = string.Concat(a.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        if (clean.Length == 0 || IsReserved(clean)) clean = "Animation " + clean;
        for (int n = 1; ; n++)
        {
            var path = Path.Combine(folder, n == 1 ? clean + ".json" : $"{clean} ({n}).json");
            if (!File.Exists(path) || path.Equals(a.Path, StringComparison.OrdinalIgnoreCase)) return path;
        }
    }

    static bool IsReserved(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public Settings LoadSettings()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath)) ?? new();
            s.Effects ??= new();
            return s;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void SaveSettings(Settings s) => Write(settingsPath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));

    static void Write(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }
}

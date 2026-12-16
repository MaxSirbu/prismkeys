using System.IO;
using Microsoft.Win32;

namespace PrismKeys;

/// <summary>The app used to be called Aula F75 Studio. Its animations, settings and start with Windows carry over once.</summary>
public static class EarlierName
{
    const string Name = "Aula F75 Studio", Program = "AulaF75Studio.exe";

    internal static void TakeOver()
    {
        try
        {
            MoveFiles(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            MoveAutostart();
            var old = Path.Combine(AppContext.BaseDirectory, Program);
            if (File.Exists(old)) File.Delete(old); // only next to this program, where it was updated in place
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    internal static void MoveFiles(string documents)
    {
        string from = Path.Combine(documents, Name), to = Path.Combine(documents, Store.FolderName);
        if (!Directory.Exists(from) || Directory.Exists(to)) return;
        Directory.Move(from, to);
        var settings = Path.Combine(to, "setari.config");
        if (File.Exists(settings)) File.Move(settings, Path.Combine(to, Store.SettingsName));
    }

    internal static void MoveAutostart()
    {
        using var run = Registry.CurrentUser.OpenSubKey(Autostart.Root + @"\Run", true);
        if (run?.GetValue(Name) == null) return;
        bool on = Autostart.Allowed(Name);
        run.DeleteValue(Name, false);
        if (on) Autostart.Set(true);
    }
}

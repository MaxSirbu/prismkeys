using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace PrismKeys;

/// <summary>The icon next to the clock, with its menu and messages.</summary>
public sealed class Tray : IDisposable
{
    readonly Forms.NotifyIcon icon;
    readonly Forms.ToolStripMenuItem first, toggle, last;

    public Tray(Action open, Action toggleLive, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        first = new Forms.ToolStripMenuItem("", null, (_, _) => open());
        first.Font = new System.Drawing.Font(first.Font, System.Drawing.FontStyle.Bold);
        toggle = new Forms.ToolStripMenuItem("", null, (_, _) => toggleLive());
        last = new Forms.ToolStripMenuItem("", null, (_, _) => exit());
        menu.Items.AddRange(new Forms.ToolStripItem[] { first, toggle, new Forms.ToolStripSeparator(), last });

        using var picture = Application.GetResourceStream(new Uri("/PrismKeys;component/app.ico", UriKind.Relative)).Stream;
        icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(picture, Forms.SystemInformation.SmallIconSize),
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        icon.BalloonTipClicked += (_, _) => open();
    }

    public void Update(bool live, string status)
    {
        first.Text = Lang.T("Open", "Deschide");
        toggle.Text = live ? Lang.T("Stop on keyboard", "Oprește pe tastatură") : Lang.T("Start on keyboard", "Pornește pe tastatură");
        last.Text = Lang.T("Exit", "Ieșire");
        var text = "PrismKeys: " + status;
        icon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void Tell(string text) => icon.ShowBalloonTip(6000, "PrismKeys", text, Forms.ToolTipIcon.None);

    public void Dispose()
    {
        icon.Visible = false; // otherwise the icon lingers until the mouse passes over it
        icon.ContextMenuStrip?.Dispose();
        icon.Dispose();
    }
}

/// <summary>Starting with Windows, through the current user's Run key. Windows' own on/off switch for it is respected.</summary>
public static class Autostart
{
    public const string Argument = "--startup";
    const string Name = "PrismKeys";
    internal static string Root = @"Software\Microsoft\Windows\CurrentVersion"; // tests point this elsewhere

    static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    public static bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Root + @"\Run");
            return run?.GetValue(Name) as string == Command && Allowed(Name);
        }
    }

    /// <summary>Task Manager and Settings record "disabled" here as an odd first byte.</summary>
    internal static bool Allowed(string name)
    {
        using var approved = Registry.CurrentUser.OpenSubKey(Root + @"\Explorer\StartupApproved\Run");
        return approved?.GetValue(name) is not byte[] { Length: > 0 } state || state[0] % 2 == 0;
    }

    public static void Set(bool on)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Root + @"\Run");
        if (on) run.SetValue(Name, Command); else run.DeleteValue(Name, false);
        using var approved = Registry.CurrentUser.OpenSubKey(Root + @"\Explorer\StartupApproved\Run", true);
        approved?.DeleteValue(Name, false);
    }
}

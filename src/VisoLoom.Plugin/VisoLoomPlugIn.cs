using System.Runtime.InteropServices;
using Rhino.PlugIns;
using Rhino.UI;

[assembly: Guid("a0c5a7cc-5b34-4f65-95c7-d6ed7c309e52")]
namespace VisoLoom.Plugin;

public sealed class VisoLoomPlugIn : PlugIn
{
    internal static VisoLoomPlugIn Instance { get; private set; } = null!;
    public VisoLoomPlugIn() => Instance = this;

    protected override void OptionsDialogPages(List<OptionsDialogPage> pages) => pages.Add(new ConnectionSettingsPage());

    protected override LoadReturnCode OnLoad(ref string errorMessage)
    {
        if (Rhino.RhinoApp.Version.Major != 8)
        {
            errorMessage = "VisoLoom targets Rhino 8 on macOS and Windows.";
            return LoadReturnCode.ErrorShowDialog;
        }

        // Headless-diagnosis marker: proves the plug-in assembly loaded in
        // this Rhino session and names the time, even when no command ran.
        try
        {
            var folder = System.IO.Path.Combine(System.IO.Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "VisoLoom"), "plugin-load.log");
            System.IO.File.AppendAllText(folder, $"loaded {System.DateTime.Now:HH:mm:ss} pid={System.Diagnostics.Process.GetCurrentProcess().Id}\r\n");
        }
        catch (Exception) { }

        // Headless diagnosis without Rhino's scripting: when the session is
        // started with VISOLOOM_SELFTEST set, run the self test once on the
        // first idle event - after the whole plug-in has loaded - instead of
        // waiting for a command nobody can type.
        if (System.Environment.GetEnvironmentVariable("VISOLOOM_SELFTEST") == "1")
        {
            void RunOnce(object? sender, System.EventArgs e)
            {
                Rhino.RhinoApp.Idle -= RunOnce;
                try { SelfTest.Run(Rhino.RhinoDoc.ActiveDoc); }
                catch (Exception) { }
            }
            Rhino.RhinoApp.Idle += RunOnce;
        }

        ConnectionSettings.Load();
        // A session starts with each connected provider's current model list;
        // the persisted lists serve until the background refresh lands.
        AccountListRefresh.RunOnce();
        Panels.RegisterPanel(this, typeof(VisoLoomPanel), "VisoLoom", typeof(VisoLoomPlugIn).Assembly, "VisoLoom.Plugin.Resources.VisoLoom.png", PanelType.PerDoc);
        return LoadReturnCode.Success;
    }

    protected override void OnShutdown()
    {
        // Rhino is quitting: a session download stops here so its staged
        // bytes are removed before the process exits.
        ModelDownloadService.Instance.Shutdown();
        ConnectionSettings.ClearSession();
        CaptureCoordinator.Shutdown();
    }
}

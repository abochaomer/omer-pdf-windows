using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OmerPDF.App.Services;

/// <summary>
/// Registers Omer PDF as a handler for .pdf for the current user (no admin rights needed) and opens the
/// Windows "Default apps" page so the user can confirm. Windows 10/11 do not allow apps to silently take over
/// a file type, so this final confirmation is always the user's.
/// </summary>
public static class FileAssociation
{
    private const string ProgId = "OmerPDF.Document";
    private const string AppName = "Omer PDF";

    public static void RegisterAndOpenDefaults()
    {
        var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
        using (var prog = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            prog.SetValue("", "PDF Document (Omer PDF)");
            prog.SetValue("FriendlyTypeName", "PDF Document");
            using var icon = prog.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{exe}\",0");
            using var cmd = prog.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", $"\"{exe}\" \"%1\"");
        }
        using (var ext = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.pdf\OpenWithProgids"))
            ext.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        using (var app = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\OmerPDF.exe"))
        {
            app.SetValue("FriendlyAppName", AppName);
            using var st = app.CreateSubKey("SupportedTypes"); st.SetValue(".pdf", "");
            using var cmd = app.CreateSubKey(@"shell\open\command"); cmd.SetValue("", $"\"{exe}\" \"%1\"");
        }
        using (var cap = Registry.CurrentUser.CreateSubKey(@"Software\OmerPDF\Capabilities"))
        {
            cap.SetValue("ApplicationName", AppName);
            cap.SetValue("ApplicationDescription", "Fast offline PDF reader, annotator and toolkit");
            using var fa = cap.CreateSubKey("FileAssociations"); fa.SetValue(".pdf", ProgId);
        }
        using (var reg = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            reg.SetValue(AppName, @"Software\OmerPDF\Capabilities");

        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
        try { Process.Start(new ProcessStartInfo($"ms-settings:defaultapps?registeredAppUser={Uri.EscapeDataString(AppName)}") { UseShellExecute = true }); }
        catch { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}

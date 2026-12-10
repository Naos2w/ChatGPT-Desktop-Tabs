using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WorkspaceNative;

public sealed record NativeWindow(nint Handle,int Pid,long StartTicks,string Title)
{
    public override string ToString() => $"{Title} · PID {Pid} · {Handle.ToInt64():X}";
}
public sealed record OpenResult(bool Routed,string Message);
public static partial class DesktopBridge
{
    [GeneratedRegex(@"\Acodex://threads/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z",RegexOptions.CultureInvariant)]
    private static partial Regex LocalLinkRegex();
    public static bool IsLocalThreadLink(string? value) => value is not null && LocalLinkRegex().IsMatch(value)
        && Guid.TryParse(value["codex://threads/".Length..],out var id) && id!=Guid.Empty;
    public static IReadOnlyList<NativeWindow> Windows()
    {
        var list = new List<NativeWindow>();
        foreach(var name in new[]{"ChatGPT","Codex"})
        foreach(var p in Process.GetProcessesByName(name))
        {
            using(p) try
            {
                var handle = p.MainWindowHandle;
                if(handle == 0 || !IsWindow(handle) || p.SessionId != Process.GetCurrentProcess().SessionId) continue;
                var title = p.MainWindowTitle;
                if(!title.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase) && !title.Equals("Codex",StringComparison.OrdinalIgnoreCase) && !title.StartsWith("ChatGPT ",StringComparison.OrdinalIgnoreCase) && !title.StartsWith("Codex ",StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new(handle,p.Id,p.StartTime.ToUniversalTime().Ticks,title));
            }
            catch (Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) {}
        }
        return list.DistinctBy(w=>w.Handle).ToList();
    }
    public static bool HasProtocol()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"codex");
            return key is not null && (key.GetValue("URL Protocol") is not null || key.OpenSubKey(@"shell\open\command") is not null);
        }
        catch { return false; }
    }
    public static OpenResult Open(WorkspaceTab tab)
    {
        if(IsLocalThreadLink(tab.DeepLink))
        {
            try
            {
                Process.Start(new ProcessStartInfo(tab.DeepLink){UseShellExecute=true});
                return new(true,"Local thread link dispatched to Windows; target conversation is not independently verified.");
            }
            catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return new(false,"Windows could not open the codex protocol. Check the official desktop app association."); }
        }
        var windows = Windows();
        if(tab.WindowHandle!=0)
        {
            var bound=windows.FirstOrDefault(w=>w.Handle==tab.WindowHandle && w.Pid==tab.WindowPid && w.StartTicks==tab.WindowStartTicks);
            if(bound is null) return new(false,"Bound native window is no longer available. Rebind it from the editor.");
            return Focus(bound) ? new(true,"Native window focused. Its current conversation is not independently verified.") : new(false,"Windows did not grant foreground focus; select the official window from the taskbar.");
        }
        return new(false,$"Manual navigation: open {tab.Section} in the official desktop app and find this title. Cloud conversation switching is not verified.");
    }
    public static bool Focus(NativeWindow w)
    {
        if(!Windows().Any(x=>x.Handle==w.Handle && x.Pid==w.Pid && x.StartTicks==w.StartTicks)) return false;
        if(IsIconic(w.Handle)) ShowWindowAsync(w.Handle,9);
        return SetForegroundWindow(w.Handle);
    }
    public static string Probe() => $"Official-window candidates: {Windows().Count}\nRegistered codex protocol: {HasProtocol()}\nNo conversation content inspected.\n";
    [DllImport("user32.dll")] private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint handle,int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
}

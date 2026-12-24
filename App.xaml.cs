using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

namespace WorkspaceNative;

public partial class App : Application
{
    private System.Threading.Mutex? _railMutex;
    private bool _railMutexOwned;
    protected override void OnExit(ExitEventArgs e)
    {
        if(_railMutexOwned)_railMutex?.ReleaseMutex();
        _railMutex?.Dispose();
        base.OnExit(e);
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--self-test") || e.Args.Contains("--probe"))
        {
            var output = e.Args.SkipWhile(x => x != "--output").Skip(1).FirstOrDefault();
            try
            {
                var report = e.Args.Contains("--probe") ? DesktopBridge.Probe() : SmokeTests.Run() + $"UI PASS {new MainWindow(WorkspaceStore.Preview(),true).RunUiChecks()} checks\n";
                if (output is not null) File.WriteAllText(output, report);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                if (output is not null) File.WriteAllText(output, ex.ToString());
                Shutdown(1);
            }
            return;
        }
        if (e.Args.Contains("--render-preview"))
        {
            var path = e.Args.SkipWhile(x => x != "--output").Skip(1).FirstOrDefault() ?? "preview.png";
            try
            {
                var dark = e.Args.Contains("--dark");
                var window = new MainWindow(WorkspaceStore.Preview(), true);
                window.SetTheme(dark);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1050, 610));
                root.Arrange(new Rect(0,0,1050,610));
                root.UpdateLayout();
                var bitmap = new RenderTargetBitmap(1050,610,96,96,PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var fs = File.Create(path);
                encoder.Save(fs);
                Shutdown(0);
            }
            catch { Shutdown(1); }
            return;
        }
        if(e.Args.Contains("--probe-tabs") || e.Args.Contains("--verify-switch") || e.Args.Contains("--rail-self-test") || e.Args.Contains("--rail-preview"))
        {
            var output=e.Args.SkipWhile(x=>x!="--output").Skip(1).FirstOrDefault() ?? "rail-report.txt";
            try
            {
                if(e.Args.Contains("--rail-preview"))
                {
                    var overflow=e.Args.Contains("--overflow");
                    var s=NativeTabRail.PreviewState(overflow);s.Dark=!e.Args.Contains("--light");
                    var window=new NativeTabRail(s,true);
                    var root=(FrameworkElement)window.Content;
                    int width=overflow?640:840;
                    window.PrepareRailFixture(width,e.Args.Contains("--at-end"));
                    var bitmap=new RenderTargetBitmap(width,34,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var fs=File.Create(output);encoder.Save(fs);
                }
                else
                {
                    var report=e.Args.Contains("--probe-tabs")?NativeSidebar.Probe():
                        e.Args.Contains("--verify-switch")?NativeSidebar.VerifySwitch():
                        $"RAIL UI PASS {new NativeTabRail(NativeTabRail.PreviewState(),true).RunChecks()} checks\nACTIVITY PASS {ActivityChecks.Run()} checks\nSCROLL MODEL PASS {RailScrollChecks.Run()} checks\nSCROLL UI PASS {new NativeTabRail(NativeTabRail.PreviewState(true),true).RunScrollUiChecks()} checks\nCOMPATIBILITY PASS {CompatibilityMonitor.RunChecks()} checks";
                    File.WriteAllText(output,report);
                }
                Shutdown(0);
            }
            catch(Exception ex){File.WriteAllText(output,ex.ToString());Shutdown(1);}
            return;
        }
        // All normal UI entry points and releases share the same Windows
        // session-scoped lock. Diagnostic modes above never open a live overlay.
        try
        {
            _railMutex=new System.Threading.Mutex(false,@"Local\ChatGPTWorkspaceNative.TabRail.Singleton");
            try{_railMutexOwned=_railMutex.WaitOne(0);}
            catch(System.Threading.AbandonedMutexException){_railMutexOwned=true;}
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or System.Threading.WaitHandleCannotBeOpenedException or IOException)
        {Shutdown(2);return;} // fail closed rather than open another rail
        if(!_railMutexOwned){Shutdown(0);return;}
        if(e.Args.Contains("--manager"))
        {
            var main=new MainWindow(WorkspaceStore.Load(),false);
            MainWindow=main;main.Closed+=(_,_)=>Shutdown();main.Show();return;
        }
        var rail=TabRailStore.Load();
        if(!File.Exists(TabRailStore.Pathname))rail.Dark=NativeTabRail.SystemDark();
        var overlay=new NativeTabRail(rail);
        MainWindow=overlay;overlay.Closed+=(_,_)=>Shutdown();
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Runtime.InteropServices;

namespace WorkspaceNative;

public sealed record ChatKey(string Title, string Section);
public sealed record ChatRow(ChatKey Key, AutomationElement Element, bool OnScreen);
public sealed record SidebarSnapshot(IReadOnlyList<ChatRow> Rows, string? CurrentTitle, int LeftInset, int RightInset, int Height, int Width)
{
    internal ActivitySnapshot Activities {get;init;}=ActivitySnapshot.Unavailable;
    public bool Ready => LeftInset > 0 && RightInset > 0 && Height > 0 && Width > 0;
    public IEnumerable<ChatRow> UniqueRows => Rows.GroupBy(r=>r.Key).Where(g=>g.Count()==1).Select(g=>g.Single());
}
public static class NativeSidebar
{
    private static bool Token(string cls,string token) => cls.Split(' ',StringSplitOptions.RemoveEmptyEntries).Contains(token,StringComparer.Ordinal);
    public static SidebarSnapshot Read(nint hwnd)
    {
        var root=AutomationElement.FromHandle(hwnd);
        var bounds=root.Current.BoundingRectangle;
        var sidebar=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"app-shell-sidebar"));
        if(sidebar is null) sidebar=FindTop(root,"app-shell-left-panel",0,bounds.Top+110);
        var rows=new List<ChatRow>();
        if(sidebar is not null)
        {
            var cache=new CacheRequest();
            cache.Add(AutomationElement.ClassNameProperty);
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.TreeScope=TreeScope.Element;
            cache.TreeFilter=Automation.RawViewCondition;
            using(cache.Activate())
            {
                var buttons=sidebar.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button));
                string section="";
                foreach(AutomationElement button in buttons)
                {
                    var c=button.Cached;
                    if(Token(c.ClassName,"group/section-toggle")){section=c.Name;continue;}
                    if(!Token(c.ClassName,"sidebar-item") || !c.ClassName.Contains("app-action-sidebar-thread-selected",StringComparison.Ordinal) || !c.IsEnabled || string.IsNullOrWhiteSpace(c.Name))continue;
                    // Only public accessibility controls explicitly identified as conversation rows.
                    if(button.TryGetCurrentPattern(InvokePattern.Pattern,out _))
                        rows.Add(new(new(c.Name,section),button,!c.IsOffscreen));
                }
            }
        }
        int left=0,right=0,height=0;
        if(!bounds.IsEmpty)
        {
            // Discover actual native menu and window-caption rectangles; never cover them.
            var top=TopControls(root,bounds.Top+Math.Max(45,50*Dpi(hwnd)/96d),0).ToList();
            var menu=top.Where(x=>x.Current.ControlType==ControlType.MenuBar && !x.Current.IsOffscreen).Select(x=>x.Current.BoundingRectangle).Where(x=>!x.IsEmpty&&x.Width>0).ToList();
            var captions=top.Where(x=>x.Current.ClassName=="ChromeNodeCaptionButton" && !x.Current.IsOffscreen).Select(x=>x.Current.BoundingRectangle).Where(x=>!x.IsEmpty&&x.Width>0).ToList();
            if(menu.Count>0&&captions.Count>=2)
            {
                left=(int)Math.Ceiling(menu.Max(x=>x.Right)-bounds.Left)+6;
                right=(int)Math.Ceiling(bounds.Right-captions.Min(x=>x.Left))+6;
                height=(int)Math.Floor(captions.Min(x=>x.Bottom)-bounds.Top)-3;
                // Also reserve any other actual actionable top-row control in the proposed space.
                foreach(var el in top)
                {
                    var c=el.Current;var b=c.BoundingRectangle;
                    if(c.IsOffscreen||b.IsEmpty||b.Height<=0||b.Width<=0||b.Top>=bounds.Top+height||b.Bottom<=bounds.Top+2||c.ControlType==ControlType.MenuBar)continue;
                    if(b.Left>=bounds.Left+left&&b.Right<=bounds.Right-right)
                    {
                        // Keep the larger continuous region, not a region with a control underneath.
                        var leftSpace=b.Left-(bounds.Left+left);var rightSpace=(bounds.Right-right)-b.Right;
                        if(leftSpace>=rightSpace)right=(int)Math.Ceiling(bounds.Right-b.Left)+6;else left=(int)Math.Ceiling(b.Right-bounds.Left)+6;
                    }
                }
            }
        }
        var current=ReadHeader(root,bounds,rows.Select(x=>x.Key.Title));
        return new(rows,current,left,right,height,(int)bounds.Width)
        {
            Activities=NativeActivity.Read(root,sidebar,rows,current,()=>ReadHeader(root,bounds,rows.Select(x=>x.Key.Title)))
        };
    }
    private static AutomationElement? FindTop(AutomationElement e,string token,int depth,double maxY)
    {
        if(depth>24)return null;
        var c=e.Current;
        if(Token(c.ClassName,token))return e;
        var b=c.BoundingRectangle;
        if(!b.IsEmpty && b.Height>0 && b.Top>maxY)return null;
        var walker=TreeWalker.RawViewWalker;
        for(var child=walker.GetFirstChild(e);child is not null;child=walker.GetNextSibling(child))
        {
            var result=FindTop(child,token,depth+1,maxY);
            if(result is not null)return result;
        }
        return null;
    }
    private static IEnumerable<AutomationElement> TopControls(AutomationElement e,double maxY,int depth)
    {
        if(depth>20)yield break;
        var c=e.Current;var b=c.BoundingRectangle;
        if(!b.IsEmpty&&b.Height>0&&b.Top>maxY)yield break;
        if(Token(c.ClassName,"app-shell-left-panel")||Token(c.ClassName,"shell-header-controls"))yield break;
        if(c.ControlType==ControlType.MenuBar||c.ControlType==ControlType.Button||c.ControlType==ControlType.Hyperlink||c.ControlType==ControlType.MenuItem)
        {yield return e;yield break;}
        var walker=TreeWalker.RawViewWalker;
        for(var child=walker.GetFirstChild(e);child is not null;child=walker.GetNextSibling(child))
            foreach(var x in TopControls(child,maxY,depth+1))yield return x;
    }
    private static string? ReadHeader(AutomationElement root,Rect bounds,IEnumerable<string> titles)
    {
        var header=FindTop(root,"shell-header-controls",0,bounds.Top+110);
        if(header is null)return null;
        var set=titles.ToHashSet(StringComparer.Ordinal);
        var matches=new HashSet<string>(StringComparer.Ordinal);
        foreach(AutomationElement e in header.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text)))
        {
            var c=e.Current;
            if(!c.IsOffscreen&&set.Contains(c.Name))matches.Add(c.Name);
        }
        return matches.Count==1?matches.Single():null;
    }
    public static string? CurrentTitle(nint hwnd,IEnumerable<string> titles)
    {
        var root=AutomationElement.FromHandle(hwnd);
        return ReadHeader(root,root.Current.BoundingRectangle,titles);
    }
    public static bool Invoke(SidebarSnapshot snapshot,ChatKey key)
    {
        var matches=snapshot.Rows.Where(x=>x.Key==key).ToList();
        if(matches.Count!=1)return false;
        if(!matches[0].Element.TryGetCurrentPattern(InvokePattern.Pattern,out var pattern))return false;
        ((InvokePattern)pattern).Invoke();
        return true;
    }
    public static bool IsForeground(nint hwnd)=>GetForegroundWindow()==hwnd;
    // Fall back to the public UIA clickable point only when the exact verified
    // row is visible, foreground and the hit-test resolves to it (not an action button).
    public static bool ClickVisible(nint hwnd,SidebarSnapshot snapshot,ChatKey key)
    {
        if(!IsForeground(hwnd))return false;
        var matches=snapshot.Rows.Where(r=>r.Key==key&&r.OnScreen).ToList();
        if(matches.Count!=1)return false;
        var row=matches[0].Element;
        if(!row.TryGetClickablePoint(out var point))return false;
        var hit=AutomationElement.FromPoint(point);
        var walker=TreeWalker.RawViewWalker;
        bool found=false;
        for(int i=0;i<10&&hit is not null;i++)
        {
            if(Automation.Compare(hit,row)){found=true;break;}
            var c=hit.Current;
            if(c.ControlType==ControlType.Button||c.ControlType==ControlType.Hyperlink||c.ControlType==ControlType.MenuItem)return false;
            hit=walker.GetParent(hit);
        }
        if(!found||!IsForeground(hwnd))return false;
        // One absolute movement + left click; no keyboard events or arbitrary coordinates.
        var x=GetSystemMetrics(76);var y=GetSystemMetrics(77);
        var width=GetSystemMetrics(78);var height=GetSystemMetrics(79);
        if(width<2||height<2)return false;
        var dx=(int)Math.Round((point.X-x)*65535/(width-1));
        var dy=(int)Math.Round((point.Y-y)*65535/(height-1));
        if(dx<0||dx>65535||dy<0||dy>65535)return false;
        var inputs=new INPUT[]{new(){Type=0,Mouse=new(){Dx=dx,Dy=dy,Flags=0x8000|0x4000|1}},new(){Type=0,Mouse=new(){Flags=2}},new(){Type=0,Mouse=new(){Flags=4}}};
        return SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<INPUT>())==inputs.Length;
    }
    public static bool Navigate(nint hwnd,SidebarSnapshot snapshot,ChatKey key,out bool verified)
    {
        verified=false;
        if(!IsForeground(hwnd))return false;
        if(snapshot.Rows.Count(r=>r.Key==key)!=1)return false;
        var canVerify=snapshot.Rows.Count(r=>r.Key.Title==key.Title)==1;
        var titles=snapshot.Rows.Select(r=>r.Key.Title).Distinct().ToArray();
        if(canVerify&&snapshot.CurrentTitle==key.Title){verified=true;return true;}
        var invoked=Invoke(snapshot,key);
        if(invoked&&canVerify)verified=WaitForTitle(hwnd,key.Title,titles);
        if(verified)return true;
        // Do not send a second click if the title changed or the target is ambiguous.
        if(canVerify && IsForeground(hwnd))
        {
            var fresh=Read(hwnd);
            if(fresh.CurrentTitle==key.Title){verified=true;return true;}
            if(fresh.CurrentTitle==snapshot.CurrentTitle && ClickVisible(hwnd,fresh,key))
            {
                invoked=true;verified=WaitForTitle(hwnd,key.Title,titles);
            }
        }
        return invoked;
    }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT{public uint Type;public MOUSEINPUT Mouse;}
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT{public int Dx,Dy;public uint Data,Flags,Time;public nuint ExtraInfo;}
    [DllImport("user32.dll")] private static extern uint SendInput(uint n,INPUT[] inputs,int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    public static string Probe()
    {
        var target=DesktopBridge.Windows().FirstOrDefault()??throw new InvalidOperationException("No official window");
        var s=Read(target.Handle);
        var counts=s.Activities.Rows.Values.GroupBy(x=>x.Evidence).OrderBy(g=>g.Key).Select(g=>$"{g.Key}: {g.Count()}");
        return $"Native sidebar rows: {s.Rows.Count}\nUnique keys: {s.UniqueRows.Count()}\nHeader matched: {s.CurrentTitle is not null}\nTitlebar slot: {s.Ready}, width {s.Width-s.LeftInset-s.RightInset}px, height {s.Height}px\nActivity scan: {s.Activities.Available}; {string.Join(", ",counts)}\n";
    }
    public static string VerifySwitch()
    {
        var target=DesktopBridge.Windows().FirstOrDefault()??throw new InvalidOperationException("No official window");
        if(!IsForeground(target.Handle))throw new InvalidOperationException("Bring the official desktop window to the foreground before running the switch test. No action taken.");
        var s=Read(target.Handle);
        if(s.CurrentTitle is null)throw new InvalidOperationException("Current title not identifiable; no action taken.");
        var current=s.Rows.Where(r=>r.Key.Title==s.CurrentTitle).ToList();
        if(current.Count!=1)throw new InvalidOperationException("Current title ambiguous; no action taken.");
        var other=s.UniqueRows.FirstOrDefault(r=>r.OnScreen&&r.Key.Title!=s.CurrentTitle&&s.Rows.Count(x=>x.Key.Title==r.Key.Title)==1);
        if(other is null)throw new InvalidOperationException("No unambiguous alternate visible conversation.");
        var original=current[0].Key;
        bool switched=false,restored=false;
        try
        {
            if(!Navigate(target.Handle,s,other.Key,out switched))throw new InvalidOperationException("Alternate invocation failed.");
        }
        finally
        {
            // Re-read the actual native UI rather than replaying coordinates or stale element handles.
            var after=Read(target.Handle);
            if(after.CurrentTitle==original.Title)restored=true;
            else if(IsForeground(target.Handle))Navigate(target.Handle,after,original,out restored);
        }
        if(!switched||!restored)throw new InvalidOperationException($"Alternate verified={switched}; original restored={restored}");
        return "PASS: alternate native conversation header verified; original conversation restored and verified. No prompts submitted.\n";
    }
    public static bool WaitForTitle(nint hwnd,string expected,IEnumerable<string> titles)
    {
        for(int i=0;i<14;i++)
        {
            try {if(CurrentTitle(hwnd,titles)==expected)return true;}
            catch(ElementNotAvailableException){}
            Thread.Sleep(160);
        }
        return false;
    }
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint hwnd);
    public static double Dpi(nint hwnd)=>Math.Max(96u,GetDpiForWindow(hwnd));
}

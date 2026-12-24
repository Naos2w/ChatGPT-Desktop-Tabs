using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;

namespace WorkspaceNative;
public partial class NativeTabRail : Window
{
    private readonly RailState _state;
    private readonly CompatibilityMonitor _compatibility;
    private readonly bool _preview;
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(180)};
    private readonly RailVisibility _visibility=new();
    private readonly TabActivityTracker _activity=new();
    private readonly RailScrollMotion _motion=new();
    private readonly DispatcherTimer _scrollTimer=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(16)};
    private readonly Stopwatch _scrollClock=new();
    private HwndSource? _railSource;
    private bool _scrollLayoutReady;
    private DateTime _lastStatusPaint=DateTime.MinValue;
    private RailSlot? _slot;
    private RailPlacement? _placement;
    private Task? _refreshTask;
    private bool _menuOpen;
    private DateTime _lastLayoutRead=DateTime.MinValue;
    private NativeWindow? _target;
    private SidebarSnapshot? _snapshot;
    private DateTime _lastRead=DateTime.MinValue;
    private bool _busy;
    private bool _closing;
    private nint _handle;
    private string? _currentTitle;
    private string? _lastStatus;
    private static readonly string[] Keys=["Bg","Panel","Hover","Selected","Line","Ink","Muted","Accent","AccentText"];
    private static readonly string[] Dark=["#17191D","#202328","#292D33","#343940","#373D46","#F3F4F6","#A9B1BE","#76C9B6","#122622"];
    private static readonly string[] Light=["#F7F7F8","#FFFFFF","#F0F1F3","#E5E7EB","#D9DCE0","#202124","#68717E","#087A66","#FFFFFF"];
    public NativeTabRail(RailState state,bool preview=false)
    {
        _state=state;_preview=preview;
        _compatibility=new(preview?null:CompatibilityMonitor.Pathname);
        InitializeComponent();
        if(_preview)SeedPreviewActivity();
        ApplyTheme();
        Rebuild();
        _scrollLayoutReady=true;
        _scrollTimer.Tick+=ScrollFrame;
        _timer.Tick+=Tick;
        IsVisibleChanged+=(_,_)=>{if(!_closing)UpdateActive();};
        Closed+=(_,_)=>{_closing=true;_timer.Stop();StopMotion();StopStatusAnimations();_railSource?.RemoveHook(RailHwndHook);};
        if(!_preview)
        {
            _handle=new WindowInteropHelper(this).EnsureHandle();
            _railSource=HwndSource.FromHwnd(_handle);
            _railSource?.AddHook(RailHwndHook);
            _timer.Start();
        }
    }
    public static bool SystemDark()
    {
        try{using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");return (key?.GetValue("AppsUseLightTheme") as int? ?? 0)==0;}catch{return true;}
    }
    private void ApplyTheme()
    {
        for(int i=0;i<Keys.Length;i++)Application.Current.Resources[Keys[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString((_state.Dark?Dark:Light)[i]));
        var bg=(Color)ColorConverter.ConvertFromString((_state.Dark?Dark:Light)[0]);
        var clear=Color.FromArgb(0,bg.R,bg.G,bg.B);
        LeftFade.Background=new LinearGradientBrush(bg,clear,0);
        RightFade.Background=new LinearGradientBrush(clear,bg,0);
    }
    private void Persist()
    {
        if(_preview)return;
        try{TabRailStore.Save(_state);}catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException){Notice("分頁設定暫時無法儲存，目前只保留在記憶體中。");}
    }
    private void Rebuild()
    {
        StopMotion();
        StopStatusAnimations();
        Tabs.Children.Clear();
        var uniqueCurrent=_currentTitle is not null&&_state.Tabs.Count(t=>t.Title==_currentTitle)==1&&(_preview||_snapshot?.Rows.Count(r=>r.Key.Title==_currentTitle)==1);
        foreach(var key in _state.Tabs)
        {
            var active=uniqueCurrent&&key.Title==_currentTitle;
            var tab=new Border{Margin=new Thickness(2,2,2,2),CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),Padding=new Thickness(0),MaxWidth=218,SnapsToDevicePixels=true};
            tab.Tag=key;
            tab.SetResourceReference(Border.BackgroundProperty,active?"Panel":"Bg");
            tab.SetResourceReference(Border.BorderBrushProperty,active?"Accent":"Line");
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            // Reserve the semibold width even for inactive tabs so the whole
            // strip stays still when background status or selection changes.
            var textMeasure=new FormattedText(key.Title,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
                new Typeface(FontFamily,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal),12,Brushes.Black,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var label=new TextBlock{Text=key.Title,FontSize=12,Width=Math.Clamp(Math.Ceiling(textMeasure.WidthIncludingTrailingWhitespace)+3,48,132),
                TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center,FontWeight=active?FontWeights.SemiBold:FontWeights.Normal};
            var icons=new RailStatusIcons{Margin=new Thickness(0,0,3,0)};
            var content=new StackPanel{Orientation=Orientation.Horizontal};
            content.Children.Add(icons);content.Children.Add(label);
            var open=new Button{Style=(Style)FindResource("RailButton"),Content=content,Padding=new Thickness(6,0,2,0),Background=Brushes.Transparent,ToolTip=key.Title+" · "+key.Section};
            AutomationProperties.SetName(open,"切換至 "+key.Title);
            open.Click+=async (_,_)=>await Navigate(key);
            var close=new Button{Style=(Style)FindResource("RailButton"),Content="×",Width=24,FontSize=14,Padding=new Thickness(0),Background=Brushes.Transparent,ToolTip="關閉分頁（不刪除官方對話）"};
            AutomationProperties.SetName(close,"關閉分頁 "+key.Title);
            close.Click+=(_,_)=>{_state.Tabs.Remove(key);_activity.Forget(key);Persist();Rebuild();};
            row.Children.Add(open);row.Children.Add(close);tab.Child=row;Tabs.Children.Add(tab);
        }
        if(_state.Tabs.Count==0)
        {
            var empty=new TextBlock{Text="＋ 加入目前對話",Margin=new Thickness(9,0,8,0),VerticalAlignment=VerticalAlignment.Center};
            empty.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Tabs.Children.Add(empty);
        }
        UpdateActive();
        UpdateOverflow();
        Dispatcher.BeginInvoke(UpdateOverflow,DispatcherPriority.Loaded);
    }
    private void UpdateOverflow()
    {
        if(Scroller is null||PrevButton is null||NextButton is null||LeftFade is null||RightFade is null)return;
        var overflow=Scroller.ScrollableWidth>1;
        // Always reserve both arrow slots: no viewport resize/visibility loop.
        var visibility=overflow?Visibility.Visible:Visibility.Hidden;
        if(PrevButton.Visibility!=visibility)PrevButton.Visibility=NextButton.Visibility=visibility;
        var left=overflow&&Scroller.HorizontalOffset>.5;
        var right=overflow&&Scroller.HorizontalOffset<Scroller.ScrollableWidth-.5;
        if(PrevButton.IsEnabled!=left)PrevButton.IsEnabled=left;
        if(NextButton.IsEnabled!=right)NextButton.IsEnabled=right;
        LeftFade.Visibility=left?Visibility.Visible:Visibility.Collapsed;
        RightFade.Visibility=right?Visibility.Visible:Visibility.Collapsed;
    }
    private void Tick(object? sender,EventArgs e)
    {
        if(_preview||_closing)return;
        var now=DateTime.UtcNow;
        if(now-_lastStatusPaint>TimeSpan.FromSeconds(1)){UpdateActive();_lastStatusPaint=now;}
        var fg=GetForegroundWindow();
        var own=IsOwnForeground(fg);
        var targetValid=_target is not null&&IsWindow(_target.Handle);
        var targetForeground=targetValid&&(fg==_target!.Handle||OwnedBy(fg,_target.Handle));
        // Keep the same target while the rail or any of its popup HWNDs has focus.
        if(now-_lastLayoutRead>TimeSpan.FromSeconds(1)&&(!targetValid||(!own&&!targetForeground)))
        {
            _lastLayoutRead=now;
            var candidates=DesktopBridge.Windows();
            var found=candidates.FirstOrDefault(w=>w.Handle==fg||OwnedBy(fg,w.Handle));
            // On startup, attach to the sole official window even when it is
            // behind another app. Never choose arbitrarily among many windows.
            if(found is null&&!targetValid&&candidates.Count==1)found=candidates[0];
            if(found is not null&&(_target is null||found.Handle!=_target.Handle||found.Pid!=_target.Pid||found.StartTicks!=_target.StartTicks))
            {
                _target=found;_snapshot=null;_slot=null;_placement=null;_currentTitle=null;
                _compatibility.Begin(CompatibilityMonitor.ReadVersion(found),now);
                _activity.Clear();_lastRead=DateTime.MinValue;UpdateActive();
            }
        }
        var targetExists=_target is not null&&IsWindow(_target.Handle);
        targetValid=targetExists&&!IsIconic(_target!.Handle);
        targetForeground=targetValid&&(fg==_target!.Handle||OwnedBy(fg,_target.Handle));
        var related=targetForeground||own;
        if(!_visibility.ShouldShow(now,targetValid,related))
        {
            if(Picker.IsOpen)Picker.IsOpen=false;
            if(NoticePopup.IsOpen)NoticePopup.IsOpen=false;
            if(IsVisible){StopMotion();Hide();}
            _placement=null;
            // Read-only monitoring while another app is foreground, so we can
            // observe completion without focusing or changing ChatGPT.
            if(RailPolling.ShouldRefresh(now,_lastRead,targetExists,false,_state.Tabs.Count>0,_busy,false))
                _=RefreshAsync(_target!);
            return;
        }
        if(!targetValid||!GetWindowRect(_target!.Handle,out var r))return;
        var width=r.Right-r.Left;
        var dpi=NativeSidebar.GetDpiForWindow(_target.Handle);
        // Last known-good slot is independent of transient sidebar reads.
        // A failed scan must never tear down the interactive window.
        var placement=_slot?.Place(r.Left,r.Top,width,dpi);
        if(placement is RailPlacement next)
        {
            if(!IsVisible)
            {
                Position(next);
                Show();
                Position(next);
                _placement=next;
                UpdateOverflow();
            }
            else if(_placement!=next)
            {
                Position(next);
                _placement=next;
                UpdateOverflow();
            }
        }
        else if(IsVisible&&_slot is not null&&(_slot.Dpi!=dpi||width-_slot.LeftInset-_slot.RightInset<160))
        {
            // Only confirmed geometry constraints may hide the strip.
            // Do not hide for a failed accessibility read.
            StopMotion();Hide();_placement=null;
        }
        if(_compatibility.WarningPending&&IsVisible&&targetForeground&&!own&&!Picker.IsOpen&&!_menuOpen&&!NoticePopup.IsOpen)
        {
            _compatibility.Acknowledge();
            Notice("ChatGPT 介面相容性需要確認。請展開官方側欄並重新檢查；不會自動切換對話或修改官方程式。");
        }
        bool geometryChanged=(_slot is null||Math.Abs(_slot.Width-width)>20||_slot.Dpi!=dpi)
            &&!Picker.IsOpen&&!_menuOpen&&!NoticePopup.IsOpen;
        if(RailPolling.ShouldRefresh(now,_lastRead,targetExists,related,_state.Tabs.Count>0,_busy,geometryChanged))
            _=RefreshAsync(_target);
    }
    private void Position(RailPlacement p)
    {
        const uint SWP_NOZORDER=0x0004,SWP_NOACTIVATE=0x0010,SWP_NOOWNERZORDER=0x0200;
        SetWindowPos(_handle,0,p.X,p.Y,p.Width,p.Height,SWP_NOZORDER|SWP_NOACTIVATE|SWP_NOOWNERZORDER);
    }
    private bool IsOwnForeground(nint fg)
    {
        if(fg==0)return false;
        if(fg==_handle||OwnedBy(fg,_handle))return true;
        GetWindowThreadProcessId(fg,out uint pid);
        return pid==(uint)Environment.ProcessId;
    }
    private Task RefreshAsync(NativeWindow target)
    {
        if(_refreshTask is {IsCompleted:false})return _refreshTask;
        return _refreshTask=RefreshCoreAsync(target);
    }
    private async Task RefreshCoreAsync(NativeWindow target)
    {
        try
        {
            if(!_compatibility.VersionKnown)_compatibility.Begin(CompatibilityMonitor.ReadVersion(target),DateTime.UtcNow);
            var s=await Task.Run(()=>NativeSidebar.Read(target.Handle));
            if(_closing||_target!=target)return;
            AcceptSnapshot(s,target.Handle);
            _compatibility.Observe(s,CompatibilityEligible(target),_state.Tabs.Count>0,DateTime.UtcNow);
        }
        catch(Exception ex) when(ex is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
        {
            if(!_closing&&_target?.Handle==target.Handle)
                _compatibility.Observe(null,CompatibilityEligible(target),_state.Tabs.Count>0,DateTime.UtcNow);
            // Keep the last valid slot and cached picker data. A transient UIA
            // provider failure is not a window visibility event.
        }
        finally{if(_target?.Handle==target.Handle)_lastRead=DateTime.UtcNow;}
    }
    private static bool CompatibilityEligible(NativeWindow target)=>
        NativeSidebar.IsForeground(target.Handle)&&!IsIconic(target.Handle)&&GetWindowRect(target.Handle,out var r)&&
        (r.Right-r.Left)*96d/Math.Max(96u,NativeSidebar.GetDpiForWindow(target.Handle))>=900;
    private void AcceptSnapshot(SidebarSnapshot s,nint handle)
    {
        // Keep the last usable catalog during temporary provider failures.
        // Status observations are always applied independently below.
        if(s.Rows.Count>0)_snapshot=s;
        if(s.Ready&&!IsIconic(handle)&&!Picker.IsOpen&&!_menuOpen&&!NoticePopup.IsOpen)
        {
            var dpi=NativeSidebar.GetDpiForWindow(handle);
            _slot=new(s.LeftInset,s.RightInset,s.Height,s.Width,dpi);
        }
        _currentTitle=s.CurrentKey?.Title;
        _activity.Observe(s.Activities,_state.Tabs,DateTime.UtcNow);
        UpdateActive();
    }
    private void UpdateActive()
    {
        var uniqueCurrent=_currentTitle is not null&&_state.Tabs.Count(t=>t.Title==_currentTitle)==1&&(_preview||_snapshot?.Rows.Count(r=>r.Key.Title==_currentTitle)==1);
        foreach(var tab in Tabs.Children.OfType<Border>())
        {
            if(tab.Tag is not ChatKey key)continue;
            var active=uniqueCurrent&&key.Title==_currentTitle;
            if(tab.Child is StackPanel row&&row.Children.Count>0&&row.Children[0] is Button open&&open.Content is StackPanel content&&content.Children.Count==2&&content.Children[0] is RailStatusIcons icons&&content.Children[1] is TextBlock label)
            {
                var weight=active?FontWeights.SemiBold:FontWeights.Normal;
                if(label.FontWeight!=weight)
                {
                    label.FontWeight=weight;
                    tab.SetResourceReference(Border.BackgroundProperty,active?"Panel":"Bg");
                    tab.SetResourceReference(Border.BorderBrushProperty,active?"Accent":"Line");
                }
                var now=DateTime.UtcNow;
                var state=_activity.Get(key,now);
                var hasUnread=_activity.IsUnread(key,now);
                var visual=TabActivityTracker.Visual(state,_state.Dark);
                icons.Set(state,hasUnread,_state.Dark,!_preview&&IsVisible&&SystemParameters.ClientAreaAnimation);
                var showUnread=hasUnread&&state!=TabActivity.Unread;
                var description=visual.Text+(showUnread?"；另有未讀更新":"");
                var tooltip=key.Title+" · "+key.Section+"\n"+description;
                if(!Equals(open.ToolTip,tooltip))open.ToolTip=tooltip;
                if(AutomationProperties.GetHelpText(open)!=description)AutomationProperties.SetHelpText(open,description);
            }
        }
    }
    private void StopStatusAnimations()
    {
        foreach(var tab in Tabs.Children.OfType<Border>())
            if(tab.Child is StackPanel row&&row.Children.Count>0&&row.Children[0] is Button open&&open.Content is StackPanel content&&content.Children[0] is RailStatusIcons icons)
                icons.Stop();
    }
    private static bool OwnedBy(nint window,nint owner)
    {
        if(window==0||owner==0)return false;
        for(int i=0;i<6;i++){window=GetWindow(window,4);if(window==0)return false;if(window==owner)return true;}
        return false;
    }
    private async void Add_Click(object sender,RoutedEventArgs e)=>await AddCurrent();
    private async Task AddCurrent()
    {
        Picker.IsOpen=NoticePopup.IsOpen=false;
        if(_preview)
        {
            var previewKey=SidebarSnapshot.MatchCurrentKey(_currentTitle,Available());
            if(previewKey is not null)AddShortcut(previewKey);
            else Notice("目前沒有可加入的對話。");
            return;
        }
        var snapshot=await ReadForUserAction(verifyCurrent:true);
        if(snapshot is null)return;
        var key=snapshot.CurrentKey;
        if(key is null)
        {
            Notice("無法唯一辨識目前的對話。請先開啟已建立的對話，並展開它所在的官方側欄區段。");
            return;
        }
        if(AddShortcut(key))
        {
            _activity.Observe(snapshot.Activities,_state.Tabs,DateTime.UtcNow);
            UpdateActive();
        }
    }
    private async Task OpenPicker()
    {
        NoticePopup.IsOpen=false;
        if(Picker.IsOpen){Picker.IsOpen=false;return;}
        if(!_preview)
        {
            // Refresh before displaying choices; never replace the list while
            // the user is selecting an item, or rely on a stale nonempty list.
            var snapshot=await ReadForUserAction(verifyCurrent:false);
            if(snapshot is null)return;
            if(snapshot.Rows.Count==0){Notice("目前無法讀取官方側欄，請先展開對話清單。");return;}
        }
        FindBox.Text="";
        RenderChoices();
        Picker.IsOpen=true;
    }
    private bool RelatedTo(NativeWindow target)
    {
        if(_closing||_target?.Handle!=target.Handle||!IsWindow(target.Handle))return false;
        var fg=GetForegroundWindow();
        return fg==target.Handle||IsOwnForeground(fg)||OwnedBy(fg,target.Handle);
    }
    private async Task<SidebarSnapshot?> ReadForUserAction(bool verifyCurrent)
    {
        if(_busy){Notice("正在同步對話，請稍候再試。");return null;}
        if(_target is not NativeWindow target||!IsWindow(target.Handle))
        {Notice("請先開啟官方 ChatGPT 桌面版。");return null;}
        _busy=true;
        try
        {
            if(_refreshTask is {IsCompleted:false})await _refreshTask;
            if(!RelatedTo(target))return null;
            var snapshot=await Task.Run(()=>{
                var s=NativeSidebar.Read(target.Handle);
                // Do not add a different conversation if the header changed
                // while the accessibility snapshot was being collected.
                if(verifyCurrent&&s.CurrentKey is ChatKey key&&NativeSidebar.ReadCurrentKey(target.Handle)!=key)
                    return s with {CurrentTitle=null,AllowSelectionFallback=false};
                return s;
            });
            if(!RelatedTo(target))return null;
            AcceptSnapshot(snapshot,target.Handle);
            return snapshot;
        }
        catch(Exception ex) when(ex is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
        {Notice("官方介面暫時無法讀取，請重新展開側欄後再試。");return null;}
        finally{_busy=false;_lastRead=DateTime.UtcNow;}
    }
    private void Picker_Opened(object? sender,EventArgs e){FindBox.Focus();Keyboard.Focus(FindBox);}
    private void Find_Changed(object sender,TextChangedEventArgs e){if(Choices is not null)RenderChoices();}
    private IEnumerable<ChatKey> Available()
    {
        if(_preview)return new ChatKey[]{new("產品規劃","已釘選"),new("每週研究","最近"),new("桌面原型","專案"),new("介面設計","專案")};
        return _snapshot?.UniqueRows.Select(r=>r.Key)??[];
    }
    private void RenderChoices()
    {
        var q=FindBox.Text.Trim();
        var available=Available().Where(k=>!_state.Tabs.Contains(k)).OrderByDescending(k=>k.Title==_currentTitle).ToList();
        var list=available.Where(k=>q.Length==0||(k.Title+" "+k.Section).Contains(q,StringComparison.CurrentCultureIgnoreCase)).ToList();
        Choices.ItemsSource=list;
        if(list.Count>0)Choices.SelectedIndex=0;
        PickerInfo.Text=list.Count==0?"沒有符合的可加入對話；請展開官方側欄或調整搜尋。":$"{list.Count} 個對話可加入 · 保留原有區段";
    }
    private bool AddShortcut(ChatKey key)
    {
        if(_state.Tabs.Contains(key)){RevealTab(key);return true;}
        if(_state.Tabs.Count>=50){Notice("最多保留 50 個分頁，請先關閉不用的分頁。");return false;}
        _state.Tabs.Add(key);Persist();Rebuild();RevealTab(key);
        return true;
    }
    private async Task Add(ChatKey key)
    {
        Picker.IsOpen=false;
        if(AddShortcut(key))await Navigate(key);
    }
    private async void Choice_Click(object sender,RoutedEventArgs e){e.Handled=true;if(sender is Button{Tag:ChatKey k})await Add(k);}
    private async void Choice_DoubleClick(object sender,MouseButtonEventArgs e){if(Choices.SelectedItem is ChatKey k)await Add(k);}
    private async void Choice_KeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Enter&&Choices.SelectedItem is ChatKey k){e.Handled=true;await Add(k);}}
    private async Task Navigate(ChatKey key)
    {
        if(_preview){_currentTitle=key.Title;UpdateActive();RevealTab(key);return;}
        if(_busy){Notice("正在切換對話，請稍後再試。");return;}
        RevealTab(key);
        if(_target is null||!IsWindow(_target.Handle)){Notice("請先開啟官方 ChatGPT 桌面版。");return;}
        var target=_target;_busy=true;
        try
        {
            if(_refreshTask is {IsCompleted:false})await _refreshTask;
            if(_closing||_target?.Handle!=target.Handle)return;
            // Never steal focus if the user has left both our rail and ChatGPT.
            var fg=GetForegroundWindow();
            if(fg!=target.Handle&&!IsOwnForeground(fg)&&!OwnedBy(fg,target.Handle))return;
            if(!NativeSidebar.IsForeground(target.Handle)&&!DesktopBridge.Focus(target))
            {Notice("請先將官方 ChatGPT 視窗切換到前景，再點選分頁。");return;}
            var result=await Task.Run(()=>{
                var s=NativeSidebar.Read(target.Handle);
                var routed=NativeSidebar.Navigate(target.Handle,s,key,out var verified);
                return (routed,verified,NativeSidebar.Read(target.Handle));
            });
            AcceptSnapshot(result.Item3,target.Handle);
            if(!result.Item1){Notice("無法唯一辨識此對話。請在官方側欄展開原本的區段，或重新加入這個分頁。");return;}
            if(!result.Item2){Notice("已要求官方程式開啟對話，但目前無法獨立確認目標。");}
            else{_lastStatus=null;}
            DesktopBridge.Focus(target);
        }
        catch(Exception ex) when(ex is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
        {Notice("官方介面暫時無法操作，請重新展開側欄後再試。");}
        finally{_busy=false;_lastRead=DateTime.UtcNow;}
    }
    private void Notice(string message)
    {
        _lastStatus=message;Picker.IsOpen=false;NoticeText.Text=message;
        if(IsVisible)NoticePopup.IsOpen=true;
    }
    private void More_Click(object sender,RoutedEventArgs e)
    {
        var menu=new ContextMenu();
        var search=new MenuItem{Header="搜尋並加入既有對話…"};search.Click+=async (_,_)=>await OpenPicker();
        var theme=new MenuItem{Header=_state.Dark?"切換淺色":"切換深色"};theme.Click+=(_,_)=>{_state.Dark=!_state.Dark;ApplyTheme();Rebuild();Persist();};
        var refresh=new MenuItem{Header="重新連接官方桌面版"};refresh.Click+=(_,_)=>{_lastRead=DateTime.MinValue;};
        var quit=new MenuItem{Header="離開分頁列"};quit.Click+=(_,_)=>Close();
        var report=_compatibility.VersionKnown?_compatibility.Report:null;
        var status=report?.Status switch{"Healthy"=>"正常","NeedsAttention"=>"需要確認",_=>"等待檢查"};
        var compatibility=new MenuItem{Header=$"相容性：{status}（{report?.Version??"版本待確認"}） · 重新檢查"};
        compatibility.Click+=(_,_)=>{_compatibility.Recheck(DateTime.UtcNow);_lastRead=DateTime.MinValue;};
        menu.Items.Add(search);menu.Items.Add(new Separator());menu.Items.Add(theme);menu.Items.Add(refresh);menu.Items.Add(compatibility);menu.Items.Add(new Separator());menu.Items.Add(quit);
        menu.PlacementTarget=(UIElement)sender;
        _menuOpen=true;menu.Closed+=(_,_)=>_menuOpen=false;menu.IsOpen=true;
    }
    private void Prev_Click(object sender,RoutedEventArgs e)=>ScrollBy(-RailScrollMotion.PageDistance(Scroller.ViewportWidth));
    private void Next_Click(object sender,RoutedEventArgs e)=>ScrollBy(RailScrollMotion.PageDistance(Scroller.ViewportWidth));
    private void Scroll_Wheel(object sender,MouseWheelEventArgs e)
    {
        // Vertical wheel up = left, down = right. Preserve fractional deltas.
        ScrollBy(RailScrollMotion.WheelDistance(e.Delta,false));
        e.Handled=true;
    }
    private nint RailHwndHook(nint hwnd,int msg,nint wParam,nint lParam,ref bool handled)
    {
        const int WM_MOUSEHWHEEL=0x020E;
        if(msg!=WM_MOUSEHWHEEL||_closing||!IsVisible)return 0;
        // Only handle native horizontal-wheel input delivered to this HWND.
        // No global hook or forwarding into the ChatGPT conversation.
        var delta=unchecked((short)((long)wParam>>16));
        if(delta!=0){ScrollBy(RailScrollMotion.WheelDistance(delta,true));handled=true;}
        return 0;
    }
    private bool AnimateScroll=>_preview||SystemParameters.ClientAreaAnimation;
    private void ScrollBy(double distance)
    {
        if(!_scrollLayoutReady||_closing)return;
        _motion.Nudge(distance,Scroller.HorizontalOffset,Scroller.ScrollableWidth,AnimateScroll);
        StartMotion();
    }
    private void StartMotion()
    {
        if(!_motion.Active)
        {
            Scroller.ScrollToHorizontalOffset(_motion.Position);
            _scrollTimer.Stop();_scrollClock.Reset();
            return;
        }
        // The existing motion is retargeted, not restarted.
        if(!_scrollTimer.IsEnabled&&!_preview)
        {
            _scrollClock.Restart();
            _scrollTimer.Start();
        }
    }
    private void ScrollFrame(object? sender,EventArgs e)
    {
        if(_closing||!IsVisible){StopMotion();return;}
        var elapsed=_scrollClock.Elapsed.TotalSeconds;_scrollClock.Restart();
        AdvanceScroll(elapsed);
    }
    private void AdvanceScroll(double elapsed)
    {
        var offset=_motion.Advance(elapsed,Scroller.ScrollableWidth);
        Scroller.ScrollToHorizontalOffset(offset);
        if(!_motion.Active){_scrollTimer.Stop();_scrollClock.Reset();}
    }
    private void StopMotion()
    {
        _scrollTimer.Stop();_scrollClock.Reset();
        if(Scroller is not null)_motion.Reset(Scroller.HorizontalOffset,Scroller.ScrollableWidth);
    }
    private void Scroller_Changed(object sender,ScrollChangedEventArgs e)
    {
        if(!_scrollLayoutReady)return;
        if(e.ExtentWidthChange!=0||e.ViewportWidthChange!=0)
        {
            if(_motion.Active)_motion.Constrain(Scroller.ScrollableWidth);
            else _motion.Reset(Scroller.HorizontalOffset,Scroller.ScrollableWidth);
        }
        UpdateOverflow();
    }
    private void RevealTab(ChatKey key)
    {
        // Only on explicit navigation/add, never when polling status or when
        // the user has intentionally scrolled away from the current tab.
        Dispatcher.BeginInvoke(new Action(()=>
        {
            if(_closing)return;
            var tab=Tabs.Children.OfType<Border>().FirstOrDefault(t=>Equals(t.Tag,key));
            if(tab is null||Scroller.ViewportWidth<=0)return;
            var start=tab.TranslatePoint(new Point(0,0),Tabs).X;
            var end=start+tab.ActualWidth;
            var offset=RailScrollMotion.RevealTarget(Scroller.HorizontalOffset,Scroller.ViewportWidth,start,end,Scroller.ScrollableWidth);
            _motion.GoTo(offset,Scroller.HorizontalOffset,Scroller.ScrollableWidth,AnimateScroll);
            StartMotion();
        }),DispatcherPriority.Loaded);
    }
    private async void Rail_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){Picker.IsOpen=NoticePopup.IsOpen=false;return;}
        if((Keyboard.Modifiers&ModifierKeys.Control)==0)return;
        if(e.Key==Key.T){Add_Click(this,new RoutedEventArgs());e.Handled=true;}
        else if(e.Key>=Key.D1&&e.Key<=Key.D9){var i=e.Key-Key.D1;if(i<_state.Tabs.Count){e.Handled=true;await Navigate(_state.Tabs[i]);}}
    }
    public static RailState PreviewState(bool overflow=false)
    {
        var state=new RailState{Tabs=[new("產品規劃","已釘選"),new("每週研究","最近"),new("桌面原型","專案"),new("介面設計","專案")],Dark=true};
        if(overflow)state.Tabs.AddRange(new[]{"使用者體驗研究","測試與驗收","專案開發進度","工作日誌","旅行計畫","投資分析","版本發布","設計規範"}.Select(x=>new ChatKey(x,"最近")));
        return state;
    }
    internal void PrepareRailFixture(double width,bool end=false)
    {
        RailRoot.Measure(new Size(width,34));
        RailRoot.Arrange(new Rect(0,0,width,34));
        RailRoot.UpdateLayout();
        if(end)Scroller.ScrollToHorizontalOffset(Scroller.ScrollableWidth);
        Dispatcher.Invoke(()=>RailRoot.UpdateLayout(),DispatcherPriority.Background);
        UpdateOverflow();
    }
    internal int RunScrollUiChecks()
    {
        if(!_preview)throw new InvalidOperationException();
        int count=0;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException("Scroll UI FAIL: "+label);count++;}
        void Flush()=>Dispatcher.Invoke(()=>RailRoot.UpdateLayout(),DispatcherPriority.Background);
        void Wheel(UIElement sender,int delta)
        {
            var args=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){RoutedEvent=Mouse.PreviewMouseWheelEvent};
            sender.RaiseEvent(args);
            Check(args.Handled,"wheel consumed by rail");
        }
        void Finish()
        {
            for(int i=0;i<60&&_motion.Active;i++){AdvanceScroll(.016);Flush();}
            Flush();
        }
        PrepareRailFixture(520);
        Check(Scroller.ScrollableWidth>500,"real WPF horizontal overflow");
        Check(!PrevButton.IsEnabled&&NextButton.IsEnabled,"start arrows");
        var first=Tabs.Children.OfType<Border>().First();
        var width=first.ActualWidth;
        Wheel(first,-120);
        Check(_motion.Active&&_motion.Target>0,"routed wheel schedules animation");
        AdvanceScroll(.016);Flush();
        var intermediate=Scroller.HorizontalOffset;
        Check(intermediate>0&&intermediate<112,"intermediate WPF offset");
        Wheel(RailActions,-120);
        Check(_motion.Target>=223,"wheel over action area accumulates");
        AdvanceScroll(.016);Flush();
        Check(Scroller.HorizontalOffset>intermediate,"second frame moves right");
        Finish();
        Check(Math.Abs(Scroller.HorizontalOffset-224)<1.1,"exact accumulated end");
        Check(PrevButton.IsEnabled&&NextButton.IsEnabled,"middle arrows");
        var before=Scroller.HorizontalOffset;
        _currentTitle=_state.Tabs[1].Title;UpdateActive();Flush();
        Check(Math.Abs(first.ActualWidth-width)<.1,"active change preserves tab width");
        Check(Math.Abs(Scroller.HorizontalOffset-before)<1.1,"status refresh preserves scroll");
        Wheel(first,120);AdvanceScroll(.016);Flush();
        Check(Scroller.HorizontalOffset<before,"wheel up reverses left");
        Finish();
        Check(Math.Abs(Scroller.HorizontalOffset-112)<1.1,"left movement ends exactly");
        ScrollBy(100000);Finish();
        Check(Math.Abs(Scroller.HorizontalOffset-Scroller.ScrollableWidth)<1.1&&!NextButton.IsEnabled&&PrevButton.IsEnabled,"right edge stops");
        Check(LeftFade.Visibility==Visibility.Visible&&RightFade.Visibility==Visibility.Collapsed,"right edge hint");
        ScrollBy(-100000);Finish();
        Check(Scroller.HorizontalOffset<1.1&&!PrevButton.IsEnabled&&NextButton.IsEnabled,"left edge stops");
        Check(LeftFade.Visibility==Visibility.Collapsed&&RightFade.Visibility==Visibility.Visible,"left edge hint");
        return count;
    }
    private void SeedPreviewActivity()
    {
        var evidence=new[]{ActivityEvidence.Running,ActivityEvidence.Completed,ActivityEvidence.Unread,ActivityEvidence.NoMarker,ActivityEvidence.Error,ActivityEvidence.Attention,ActivityEvidence.Unknown};
        var observations=_state.Tabs.Select((key,i)=>(key,obs:new ActivityObservation(evidence[i%evidence.Length],i%evidence.Length is 1 or 2))).ToDictionary(x=>x.key,x=>x.obs);
        _activity.Observe(new(true,observations),_state.Tabs,DateTime.UtcNow);
        _currentTitle=_state.Tabs.FirstOrDefault()?.Title;
    }
    internal int RunChecks()
    {
        if(!_preview)throw new InvalidOperationException();
        var count=0;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);count++;}
        Check(Tabs.Children.Count==4,"rendered four tabs");
        var icons=Tabs.Children.OfType<Border>().Select(t=>((StackPanel)((Button)((StackPanel)t.Child).Children[0]).Content).Children[0]).OfType<RailStatusIcons>().ToList();
        Check(icons.Select(i=>i.State).SequenceEqual(new[]{TabActivity.Running,TabActivity.Finished,TabActivity.Unread,TabActivity.Idle}),"distinct icon states rendered");
        Check(icons.All(i=>i.Width==RailStatusIcons.SlotWidth&&i.Children.Count==2&&i.Children.OfType<TextBlock>().Count()==0),"fixed vector-only status slots");
        Check(icons[1].UnreadVisible,"completion and unread shown simultaneously");
        Check(!icons[2].UnreadVisible,"unread-only ring is not duplicated");
        icons[0].Set(TabActivity.Running,false,_state.Dark,true);
        Check(icons[0].IsSpinning,"running icon rotates");
        icons[0].Stop();
        Check(!icons[0].IsSpinning,"hidden animation stops");
        var secondKey=_state.Tabs[1];_activity.Observe(new(true,new Dictionary<ChatKey,ActivityObservation>{[secondKey]=new(ActivityEvidence.NoMarker)}),_state.Tabs,DateTime.UtcNow);UpdateActive();
        Check(!icons[1].UnreadVisible&&icons[1].State==TabActivity.Finished,"clearing unread preserves completion");
        Check(Available().Count()==4,"picker source");
        var currentKey=_state.Tabs[0];
        _state.Tabs.RemoveAt(0);Rebuild();Check(Tabs.Children.Count==3,"remove shortcut");
        _currentTitle=currentKey.Title;
        AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(_state.Tabs.Count==4&&_state.Tabs.Contains(currentKey)&&!Picker.IsOpen,"plus adds current conversation directly");
        AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(_state.Tabs.Count==4,"plus does not duplicate an existing shortcut");
        _currentTitle=null;AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(_state.Tabs.Count==4,"unidentified current conversation adds nothing");
        Check(SidebarSnapshot.MatchCurrentKey("A",[new("A","Recent"),new("A","Project")]) is null,"ambiguous current title is not guessed");
        Check(SidebarSnapshot.MatchCurrentKey("A",[new("A","Recent"),new("B","Project")])==new ChatKey("A","Recent"),"unique current title retains exact section");
        Check(SidebarSnapshot.MatchCurrentKey("A",[new("A","Recent"),new("A","Recent")]) is null,"duplicate rows are not guessed");
        var a=new ChatKey("A","Recent");var b=new ChatKey("B","Project");
        Check(SidebarSnapshot.MatchCurrentKey(null,[a,b],[a],true)==a,"unique marked row identifies hidden header");
        Check(SidebarSnapshot.MatchCurrentKey(null,[a,b],[a],false) is null,"unmatched visible header forbids fallback");
        Check(SidebarSnapshot.MatchCurrentKey("B",[a,b],[a],true) is null,"conflicting header and marker rejected");
        Check(SidebarSnapshot.MatchCurrentKey(null,[a,b],[a,b],true) is null,"multiple marked rows rejected");
        Check(SidebarSnapshot.MatchCurrentKey(null,[a,a],[a],true) is null,"duplicate selected key rejected");
        _state.Tabs.Remove(currentKey);Rebuild();
        FindBox.Text="產品";RenderChoices();Check(Choices.Items.Count==1,"search actual title");
        var key=(ChatKey)Choices.Items[0];_state.Tabs.Add(key);Rebuild();Check(Tabs.Children.Count==4,"add shortcut");
        var existing=Tabs.Children.OfType<Border>().First(x=>Equals(x.Tag,key));
        _currentTitle=key.Title;UpdateActive();Check(Tabs.Children.Count==4,"active title");
        Check(ReferenceEquals(existing,Tabs.Children.OfType<Border>().First(x=>Equals(x.Tag,key))),"background refresh preserves clickable controls");
        var now=DateTime.UtcNow;var visibility=new RailVisibility();
        Check(RailPolling.ShouldRefresh(now,now.AddSeconds(-3),true,true,true,false,false),"foreground status polling");
        Check(!RailPolling.ShouldRefresh(now,now.AddSeconds(-2),true,true,true,false,false),"foreground interval throttled");
        Check(RailPolling.ShouldRefresh(now,now.AddSeconds(-5),true,false,true,false,false),"background and minimized status polling");
        Check(!RailPolling.ShouldRefresh(now,now.AddSeconds(-4),true,false,true,false,false),"background interval throttled");
        Check(!RailPolling.ShouldRefresh(now,DateTime.MinValue,false,false,true,false,false),"no polling after app closes");
        Check(!RailPolling.ShouldRefresh(now,DateTime.MinValue,true,true,true,true,false),"no competing scan while navigating");
        Check(!RailPolling.ShouldRefresh(now,DateTime.MinValue,true,false,false,false,false),"no unnecessary background scan without tabs");
        Check(RailPolling.ShouldRefresh(now,now.AddMilliseconds(-500),true,true,true,false,true),"resize refresh cadence");
        Check(!visibility.ShouldShow(now,true,false),"unrelated foreground initially hidden");
        Check(visibility.ShouldShow(now,true,true),"related foreground visible");
        Check(visibility.ShouldShow(now.AddMilliseconds(180),true,false),"one transient foreground loss");
        Check(visibility.ShouldShow(now.AddMilliseconds(360),true,true),"popup focus remains related");
        Check(visibility.ShouldShow(now.AddMilliseconds(900),true,false),"short focus transition tolerated");
        Check(!visibility.ShouldShow(now.AddMilliseconds(1200),true,false),"unrelated app hides after grace");
        Check(visibility.ShouldShow(now.AddMilliseconds(1300),true,true),"returns on foreground");
        Check(!visibility.ShouldShow(now.AddMilliseconds(1310),false,true),"minimized or closed target hides");
        var slot=new RailSlot(320,140,33,1713,96);
        var first=slot.Place(97,89,1713,96);
        Check(first==new RailPlacement(417,91,1253,33),"verified safe placement");
        Check(slot.Place(97,89,1713,96)==first,"unchanged geometry is stable");
        Check(slot.Place(107,99,1713,96)==new RailPlacement(427,101,1253,33),"follows target move");
        Check(slot.Place(107,99,1200,96)==new RailPlacement(427,101,740,33),"conservative resize");
        Check(slot.Place(97,89,500,96)==null,"too narrow is safely hidden");
        Check(slot.Place(97,89,1713,144)==null,"DPI change requires fresh measurement");
        _state.Dark=false;ApplyTheme();Rebuild();Check(_state.Tabs.Count==4,"theme");
        return count;
    }
    [StructLayout(LayoutKind.Sequential)] private struct RECT{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out RECT r);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd,uint command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint insertAfter,int x,int y,int cx,int cy,uint flags);
}

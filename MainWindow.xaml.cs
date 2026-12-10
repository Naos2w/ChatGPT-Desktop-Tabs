using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;

namespace WorkspaceNative;

public partial class MainWindow : Window
{
    private sealed record Filter(string Label,string Key,int Count);
    private sealed record WindowOption(string Label,NativeWindow? Value) { public override string ToString()=>Label; }
    private readonly WorkspaceState _state;
    private readonly bool _preview;
    private Guid? _editing;
    private string _filter="All";
    private bool _refreshing;
    private bool _compact;
    private double _expandedHeight=650;
    private IReadOnlyList<NativeWindow> _windows=[];
    public MainWindow(WorkspaceState state,bool preview)
    {
        _state=state; _preview=preview;
        InitializeComponent();
        CategoryBox.ItemsSource=Enum.GetValues<Section>();
        Topmost=state.AlwaysOnTop;
        SetTheme(state.Dark);
        RefreshWindows();
        if(_preview && _state.Tabs.Count>0) _state.ActiveId=_state.Tabs[0].Id;
        Rebuild();
        Edit(_state.Tabs.FirstOrDefault(t=>t.Id==_state.ActiveId));
    }
    private void RefreshWindows()
    {
        _windows=_preview?[]:DesktopBridge.Windows();
        Connection.Text=_preview?"Preview · sample data":_windows.Count>0 ? $"Official desktop detected · {_windows.Count} native window(s)" : "Official desktop not detected · open ChatGPT first";
        var old=(WindowBox.SelectedItem as WindowOption)?.Value;
        WindowBox.ItemsSource=new[]{new WindowOption("Not bound",null)}.Concat(_windows.Select(w=>new WindowOption(w.ToString(),w))).ToList();
        WindowBox.SelectedItem=((IEnumerable<WindowOption>)WindowBox.ItemsSource).FirstOrDefault(x=>x.Value?.Handle==old?.Handle);
        if(WindowBox.SelectedIndex<0) WindowBox.SelectedIndex=0;
    }
    private void Rebuild()
    {
        _refreshing=true;
        try
        {
            var keys=new[]{"All","Chat","Work","Codex","Projects","Pinned","Recents"};
            SectionList.ItemsSource=keys.Select(k=>new Filter(k=="All"?"All tabs":k,k,WorkspaceStore.Visible(_state,k,"").Count())).ToList();
            SectionList.SelectedItem=((IEnumerable<Filter>)SectionList.ItemsSource).FirstOrDefault(x=>x.Key==_filter);
            var q=SearchBox.Text;
            var visible=WorkspaceStore.Visible(_state,_filter,q).ToList();
            Entries.ItemsSource=visible;
            Entries.SelectedItem=visible.FirstOrDefault(t=>t.Id==_editing);
            Empty.Visibility=visible.Count==0?Visibility.Visible:Visibility.Collapsed;
            SectionHeading.Text=_filter=="All"?"All tabs":_filter;
            SectionSubtitle.Text=$"{visible.Count} saved shortcut(s) · select to edit, Open to navigate";
            SearchHint.Visibility=string.IsNullOrEmpty(q)?Visibility.Visible:Visibility.Collapsed;
            TabRail.Children.Clear();
            foreach(var t in WorkspaceStore.Visible(_state,"All",""))
            {
                var button=new Button{Content=$"{t.PinLabel}{t.Section}  ·  {t.Title}",Tag=t,Margin=new Thickness(0,0,5,0),Padding=new Thickness(11,7,11,7),MaxWidth=222,ToolTip=$"{t.Title}\n{t.GroupLabel}\n{t.RouteLabel}"};
                var label=new TextBlock{Text=$"{t.PinLabel}{t.Section}  ·  {t.Title}",TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=194,Foreground=(Brush)Application.Current.Resources["Ink"]};
                button.Content=label;
                AutomationProperties.SetName(button,$"Open {t.Title}, {t.Section}");
                if(_state.ActiveId==t.Id)
                {
                    button.SetResourceReference(BackgroundProperty,"Selected");
                    button.SetResourceReference(BorderBrushProperty,"Accent");
                    label.FontWeight=FontWeights.SemiBold;
                }
                button.Click+=(_,_)=>Navigate(t);
                TabRail.Children.Add(button);
            }
            if(TabRail.Children.Count==0) TabRail.Children.Add(new TextBlock{Text="No open tabs · + to add",Margin=new Thickness(9,8,12,8),Foreground=(Brush)Application.Current.Resources["Muted"]});
            TopButton.Content=Topmost?"Unpin window":"Pin window";
        }
        finally{_refreshing=false;}
    }
    private void Edit(WorkspaceTab? tab)
    {
        _editing=tab?.Id;
        EditorHeading.Text=tab is null?"New tab":"Edit saved tab";
        TitleBox.Text=tab?.Title??"";
        CategoryBox.SelectedItem=tab?.Section??(Enum.TryParse<Section>(_filter,out var section)?section:Section.Chat);
        ProjectBox.Text=tab?.Project??"";
        LinkBox.Text=tab?.DeepLink??"";
        PinBox.IsChecked=tab?.Pinned??false;
        WindowBox.SelectedItem=((IEnumerable<WindowOption>)WindowBox.ItemsSource).FirstOrDefault(x=>x.Value?.Handle==tab?.WindowHandle && x.Value?.Pid==tab?.WindowPid);
        if(WindowBox.SelectedIndex<0) WindowBox.SelectedIndex=0;
        EditorMessage.Text=tab?.RouteLabel??"Save a named shortcut. A native link or bound window is optional.";
        RemoveButton.IsEnabled=MoveLeft.IsEnabled=MoveRight.IsEnabled=tab is not null;
    }
    private void Save_Click(object sender,RoutedEventArgs e)
    {
        var title=TitleBox.Text.Trim();var link=LinkBox.Text.Trim();
        if(title.Length==0){EditorMessage.Text="Enter a tab name.";TitleBox.Focus();return;}
        if(link.Length>0&&!DesktopBridge.IsLocalThreadLink(link)){EditorMessage.Text="Only an exact codex://threads/<UUID> local link is accepted.";LinkBox.Focus();return;}
        var option=(WindowBox.SelectedItem as WindowOption)?.Value;
        if(option is not null && _state.Tabs.Any(t=>t.Id!=_editing&&t.WindowHandle==option.Handle&&t.WindowPid==option.Pid&&t.WindowStartTicks==option.StartTicks))
        {EditorMessage.Text="This native window is already bound to another tab.";return;}
        var tab=_state.Tabs.FirstOrDefault(t=>t.Id==_editing);
        if(tab is null){tab=new();_state.Tabs.Add(tab);}
        tab.Title=title;tab.Section=(Section)(CategoryBox.SelectedItem??Section.Chat);tab.Project=ProjectBox.Text.Trim();tab.DeepLink=link;tab.Pinned=PinBox.IsChecked==true;
        tab.WindowHandle=option?.Handle??0;tab.WindowPid=option?.Pid??0;tab.WindowStartTicks=option?.StartTicks??0;
        _state.ActiveId=tab.Id;_editing=tab.Id;
        if(!WorkspaceStore.Visible(_state,_filter,SearchBox.Text).Any(t=>t.Id==tab.Id)){_filter="All";SearchBox.Clear();}
        Persist("Shortcut saved · official conversation unchanged");Rebuild();Edit(tab);
    }
    private void Persist(string message)
    {
        try{if(!_preview)WorkspaceStore.Save(_state);Status.Text=message;}
        catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException){Status.Text="Could not save local workspace. Changes are in memory only.";}
    }
    private void Navigate(WorkspaceTab tab)
    {
        _state.ActiveId=tab.Id;tab.LastOpened=DateTimeOffset.UtcNow;_editing=tab.Id;
        Rebuild();Edit(tab);
        if(_preview){Status.Text="Preview · no official action performed";return;}
        var result=DesktopBridge.Open(tab);
        Persist(result.Message);
        if(_compact&&!result.Routed){SetCompact(false);EditorMessage.Text=result.Message;}
    }
    private void Section_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_refreshing||SectionList.SelectedItem is not Filter f)return;_filter=f.Key;Rebuild();
    }
    private void Search_Changed(object sender,TextChangedEventArgs e){if(IsInitialized&&!_refreshing&&SectionList is not null&&TabRail is not null)Rebuild();}
    private void Entry_Changed(object sender,SelectionChangedEventArgs e){if(!_refreshing&&Entries.SelectedItem is WorkspaceTab tab)Edit(tab);}
    private void Entry_DoubleClick(object sender,MouseButtonEventArgs e){if(Entries.SelectedItem is WorkspaceTab t&&e.OriginalSource is DependencyObject obj&&ItemsControl.ContainerFromElement(Entries,obj) is ListBoxItem)Navigate(t);}
    private void EntryOpen_Click(object sender,RoutedEventArgs e){e.Handled=true;if(sender is Button{Tag:WorkspaceTab t})Navigate(t);}
    private void New_Click(object sender,RoutedEventArgs e){if(_compact)SetCompact(false);_refreshing=true;Entries.SelectedItem=null;_refreshing=false;Edit(null);TitleBox.Focus();}
    private void Remove_Click(object sender,RoutedEventArgs e)
    {
        var tab=_state.Tabs.FirstOrDefault(t=>t.Id==_editing);if(tab is null)return;
        _state.Tabs.Remove(tab);if(_state.ActiveId==tab.Id)_state.ActiveId=null;Edit(null);Persist("Shortcut removed · official conversation unchanged");Rebuild();
    }
    private void Move(int direction)
    {
        var tab=_state.Tabs.FirstOrDefault(t=>t.Id==_editing);if(tab is null)return;
        var siblings=_state.Tabs.Where(t=>t.Pinned==tab.Pinned).ToList();var i=siblings.IndexOf(tab);var next=i+direction;
        if(next<0||next>=siblings.Count)return;
        var a=_state.Tabs.IndexOf(tab);var b=_state.Tabs.IndexOf(siblings[next]);
        (_state.Tabs[a],_state.Tabs[b])=(_state.Tabs[b],_state.Tabs[a]);Persist("Tab order saved");Rebuild();
    }
    private void Left_Click(object sender,RoutedEventArgs e)=>Move(-1);
    private void Right_Click(object sender,RoutedEventArgs e)=>Move(1);
    private void Refresh_Click(object sender,RoutedEventArgs e){RefreshWindows();Status.Text="Desktop windows refreshed";}
    private void Desktop_Click(object sender,RoutedEventArgs e)
    {
        RefreshWindows();var choice=(WindowBox.SelectedItem as WindowOption)?.Value??(_windows.Count==1?_windows[0]:null);
        Status.Text=choice is null?"Open official ChatGPT or select a native window in the editor.":DesktopBridge.Focus(choice)?"Official desktop focused.":"Windows denied focus; use the taskbar.";
    }
    private void Theme_Click(object sender,RoutedEventArgs e){SetTheme(!_state.Dark);Persist("Theme saved");}
    public void SetTheme(bool dark)
    {
        _state.Dark=dark;
        string[] keys=["Bg","Panel","Hover","Selected","Line","Ink","Muted","Accent","AccentText"];
        string[] colors=dark?["#17191D","#202328","#2A2E35","#333941","#373D46","#F3F4F6","#A9B1BE","#76C9B6","#122622"]:["#F7F7F8","#FFFFFF","#F0F1F3","#E5E7EB","#E2E4E8","#202124","#68717E","#087A66","#FFFFFF"];
        for(int i=0;i<keys.Length;i++)Application.Current.Resources[keys[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        ThemeButton.Content=dark?"Light":"Dark";
        Rebuild();
    }
    private void Top_Click(object sender,RoutedEventArgs e){Topmost=!Topmost;_state.AlwaysOnTop=Topmost;Rebuild();Persist(Topmost?"Companion stays above other windows":"Normal window stacking restored");}
    private void Compact_Click(object sender,RoutedEventArgs e)=>SetCompact(!_compact);
    private void SetCompact(bool compact)
    {
        if(compact==_compact)return;
        if(compact)
        {
            _expandedHeight=Height; if(WindowState==WindowState.Maximized)WindowState=WindowState.Normal;
            Body.Visibility=StatusBar.Visibility=Visibility.Collapsed;
            MinHeight=140;Height=158;CompactButton.Content="Expand";
        }
        else{Body.Visibility=StatusBar.Visibility=Visibility.Visible;MinHeight=480;Height=Math.Max(480,_expandedHeight);CompactButton.Content="Collapse";}
        _compact=compact;
    }
    private void Window_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        if(NavColumn is null || EditorColumn is null) return;
        NavColumn.Width=new GridLength(e.NewSize.Width<900?156:205);
        EditorColumn.Width=new GridLength(e.NewSize.Width<900?282:320);
    }
    internal int RunUiChecks()
    {
        if(!_preview)throw new InvalidOperationException("UI checks require explicit preview state.");
        int passed=0;
        void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("UI FAIL: "+name);passed++;}
        var args=new RoutedEventArgs();
        Check(TabRail.Children.Count==5,"initial rail");
        Check(Entries.Items.Count==5,"initial library");
        SectionList.SelectedItem=((IEnumerable<Filter>)SectionList.ItemsSource).First(x=>x.Key=="Work");
        Check(Entries.Items.Count==2,"section selection event");
        SearchBox.Text="weekly";
        Check(Entries.Items.Count==1,"search event");
        SearchBox.Text="nothing matches";
        Check(Entries.Items.Count==0&&Empty.Visibility==Visibility.Visible,"empty state");
        New_Click(this,args);
        TitleBox.Text="UI smoke fixture";
        CategoryBox.SelectedItem=Section.Codex;
        LinkBox.Text="https://chatgpt.com/c/invalid";
        SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(_state.Tabs.Count==5&&EditorMessage.Text.Contains("Only an exact"),"invalid route blocked");
        LinkBox.Text="codex://threads/11111111-1111-4111-8111-111111111111";
        PinBox.IsChecked=true;
        ProjectBox.Text="Test";
        SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var added=_state.Tabs.Single(t=>t.Title=="UI smoke fixture");
        Check(_state.Tabs.Count==6&&added.Pinned&&added.Section==Section.Codex,"save and classify");
        Check(TabRail.Children.Count==6&&_filter=="All"&&SearchBox.Text=="","saved tab revealed");
        Check(_state.ActiveId==added.Id&&_editing==added.Id,"active tab");
        var railButton=TabRail.Children.OfType<Button>().Single(b=>ReferenceEquals(b.Tag,added));
        railButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(added.LastOpened!=default&&Status.Text.Contains("Preview"),"tab activation event");
        Move(-1);
        Check(WorkspaceStore.Visible(_state,"All","").First().Id==added.Id,"tab reorder");
        SetTheme(true);
        Check(ThemeButton.Content?.ToString()=="Light"&&_state.Dark,"dark theme");
        SetCompact(true);
        Check(Body.Visibility==Visibility.Collapsed&&CompactButton.Content?.ToString()=="Expand","compact mode");
        SetCompact(false);
        Check(Body.Visibility==Visibility.Visible&&CompactButton.Content?.ToString()=="Collapse","expanded mode");
        RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(_state.Tabs.Count==5&&_state.Tabs.All(t=>t.Id!=added.Id),"remove shortcut");
        return passed;
    }
    private void OnKeyDown(object sender,KeyEventArgs e)
    {
        if((Keyboard.Modifiers&ModifierKeys.Control)==0)return;
        var tabs=WorkspaceStore.Visible(_state,"All","").ToList();
        if(e.Key==Key.T){New_Click(this,new RoutedEventArgs());e.Handled=true;}
        else if(e.Key==Key.K){if(_compact)SetCompact(false);SearchBox.Focus();SearchBox.SelectAll();e.Handled=true;}
        else if(e.Key==Key.Tab&&tabs.Count>0){var i=tabs.FindIndex(t=>t.Id==_state.ActiveId);var back=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;var next=i<0?(back?tabs.Count-1:0):(i+(back?-1:1)+tabs.Count)%tabs.Count;Navigate(tabs[next]);e.Handled=true;}
        else if(e.Key>=Key.D1&&e.Key<=Key.D9){var i=e.Key-Key.D1;if(i<tabs.Count){Navigate(tabs[i]);e.Handled=true;}}
    }
}

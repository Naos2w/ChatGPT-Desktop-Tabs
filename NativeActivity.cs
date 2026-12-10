using System.Windows.Automation;

namespace WorkspaceNative;

internal enum ActivityEvidence { Unknown, NoMarker, Running, Unread, Ready, Completed, Attention, Error }
internal enum TabActivity { Unknown, Idle, Running, Unread, Finished, Attention, Error }
internal readonly record struct ActivityObservation(ActivityEvidence Evidence,bool HasUnread=false);
internal sealed record ActivitySnapshot(bool Available,IReadOnlyDictionary<ChatKey,ActivityObservation> Rows)
{
    internal static ActivitySnapshot Unavailable {get;}=new(false,new Dictionary<ChatKey,ActivityObservation>());
}

// Consume only explicit public accessibility status controls. Conversation text,
// ordinary "loading" CSS, button count and missing rows are not status evidence.
internal static class NativeActivity
{
    private static readonly string[] Running=["處理中","執行中","進行中","正在處理","Processing","Running","In progress","Working","Generating"];
    private static readonly string[] Completed=["已完成","Completed","Finished"];
    private static readonly string[] Attention=["等待核准","需要核准","需要注意","Awaiting approval","Needs attention","Waiting for approval"];
    private static readonly string[] Error=["執行失敗","發生錯誤","Failed","Error"];
    private static readonly string[] Unread=["未讀","Unread"];
    private static readonly string[] Ready=["開始語音對話","Start voice conversation","Start voice mode","傳送訊息","Send message"];
    private static readonly string[] Stop=["停止回覆","停止生成","停止產生","停止回答","停止回應","停止執行","Stop generating","Stop response","Stop"];
    private static bool Has(string[] names,string? value)=>names.Contains(value??"",StringComparer.OrdinalIgnoreCase);
    internal static ActivityEvidence StatusLabel(string name) =>
        Has(Running,name)?ActivityEvidence.Running:Has(Completed,name)?ActivityEvidence.Completed:
        Has(Attention,name)?ActivityEvidence.Attention:Has(Error,name)?ActivityEvidence.Error:ActivityEvidence.Unknown;
    internal static ActivityEvidence ComposerLabel(string name)=>Has(Ready,name)?ActivityEvidence.Ready:Has(Stop,name)?ActivityEvidence.Running:ActivityEvidence.Unknown;
    internal static ActivitySnapshot Read(AutomationElement root,AutomationElement? sidebar,IReadOnlyList<ChatRow> rows,string? currentTitle,Func<string?> readCurrentTitle)
    {
        if(sidebar is null||rows.Count==0)return ActivitySnapshot.Unavailable;
        try
        {
            var unique=rows.GroupBy(x=>x.Key).Where(g=>g.Count()==1).Select(g=>g.Single()).ToList();
            var result=new Dictionary<ChatKey,ActivityObservation>();
            var rowIds=new Dictionary<string,ChatKey>(StringComparer.Ordinal);
            foreach(var row in unique)rowIds[RuntimeKey(row.Element)]=row.Key;
            // A raw-view cached subtree includes the official sr-only unread
            // marker which normal control-view FindAll can omit.
            var cache=new CacheRequest {TreeScope=TreeScope.Subtree,TreeFilter=Automation.RawViewCondition};
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.ClassNameProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.RuntimeIdProperty);
            var cached=sidebar.GetUpdatedCache(cache);
            ScanCached(cached,null,"",rowIds,result);
            // A visible official composer ready/stop button is extra evidence for
            // the uniquely identifiable current conversation only.
            if(currentTitle is not null)
            {
                var current=unique.Where(r=>r.Key.Title==currentTitle).ToList();
                if(current.Count==1&&rows.Count(r=>r.Key.Title==currentTitle)==1&&result.ContainsKey(current[0].Key))
                {
                    var names=Ready.Concat(Stop).Select(n=>(Condition)new PropertyCondition(AutomationElement.NameProperty,n,PropertyConditionFlags.IgnoreCase)).ToArray();
                    var composer=root.FindAll(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new OrCondition(names)));
                    var explicitStates=new HashSet<ActivityEvidence>();
                    foreach(AutomationElement button in composer)
                    {
                        var c=button.Current;
                        if(c.IsOffscreen||!c.IsEnabled||!c.ClassName.Split(' ').Contains("bg-composer-primary",StringComparer.Ordinal))continue;
                        var evidence=ComposerLabel(c.Name);
                        if(evidence!=ActivityEvidence.Unknown)explicitStates.Add(evidence);
                    }
                    if(explicitStates.Count==1&&string.Equals(readCurrentTitle(),currentTitle,StringComparison.Ordinal))
                    {
                        var key=current[0].Key;
                        var evidence=explicitStates.Single();
                        // Do not turn a positive sidebar running signal into idle.
                        if(evidence==ActivityEvidence.Running||result[key].Evidence==ActivityEvidence.NoMarker)
                            result[key]=Merge(result[key],evidence);
                    }
                }
            }
            return new(true,result);
        }
        catch(Exception ex) when(ex is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {return ActivitySnapshot.Unavailable;}
    }
    private static string RuntimeKey(AutomationElement e)=>string.Join(",",e.GetRuntimeId());
    private static void ScanCached(AutomationElement element,ChatKey? key,string parentClass,
        Dictionary<string,ChatKey> rowIds,Dictionary<ChatKey,ActivityObservation> result)
    {
        var c=element.Cached;
        if(c.ControlType==ControlType.Button)
        {
            var runtime=element.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) as int[];
            key=runtime is not null&&rowIds.TryGetValue(string.Join(",",runtime),out var row)?row:null;
            if(key is not null)result[key]=new(ActivityEvidence.NoMarker);
        }
        if(key is not null)
        {
            var evidence=c.ControlType==ControlType.StatusBar?StatusLabel(c.Name):
                c.ControlType==ControlType.Text&&Has(Unread,c.Name)&&parentClass.Split(' ').Contains("sr-only",StringComparer.Ordinal)?ActivityEvidence.Unread:ActivityEvidence.Unknown;
            if(evidence!=ActivityEvidence.Unknown)result[key]=Merge(result[key],evidence);
        }
        foreach(AutomationElement child in element.CachedChildren)ScanCached(child,key,c.ClassName??"",rowIds,result);
    }
    internal static ActivityObservation Merge(ActivityObservation old,ActivityEvidence next)
    {
        var unread=old.HasUnread||next==ActivityEvidence.Unread;
        static int Priority(ActivityEvidence e)=>e switch {
            ActivityEvidence.Running=>7,ActivityEvidence.Error=>6,ActivityEvidence.Attention=>5,
            ActivityEvidence.Completed=>4,ActivityEvidence.Unread=>3,ActivityEvidence.Ready=>2,
            ActivityEvidence.NoMarker=>1,_=>0};
        return new(Priority(next)>Priority(old.Evidence)?next:old.Evidence,unread);
    }
}

// Results are per uniquely identified tab and intentionally not persisted. An
// unseen or stale thread never becomes completed solely because its spinner vanished.
internal sealed class TabActivityTracker
{
    private sealed class Entry
    {
        internal TabActivity State;
        internal DateTime LastSeen;
        internal bool SawRunning;
        internal bool HasUnread;
        internal bool UnreadDuringLastRun;
        internal ActivityEvidence Pending;
        internal DateTime PendingSince;
        internal int Samples;
    }
    private readonly Dictionary<ChatKey,Entry> _entries=[];
    internal void Clear()=>_entries.Clear();
    internal void Forget(ChatKey key)=>_entries.Remove(key);
    internal void Observe(ActivitySnapshot snapshot,IEnumerable<ChatKey> keys,DateTime now)
    {
        var wanted=keys.ToHashSet();
        foreach(var obsolete in _entries.Keys.Where(k=>!wanted.Contains(k)).ToList())_entries.Remove(obsolete);
        if(!snapshot.Available)return;
        foreach(var key in wanted)
        {
            if(!snapshot.Rows.TryGetValue(key,out var obs))continue;
            if(!_entries.TryGetValue(key,out var entry))_entries[key]=entry=new();
            // Never bridge a long unobserved interval into a completion inference.
            if(entry.LastSeen!=default&&now-entry.LastSeen>TimeSpan.FromSeconds(20))
            {entry.SawRunning=false;entry.Samples=0;entry.State=TabActivity.Unknown;}
            entry.LastSeen=now;
            entry.HasUnread=obs.HasUnread||obs.Evidence==ActivityEvidence.Unread;
            if(obs.Evidence==ActivityEvidence.Running)
            {
                entry.State=TabActivity.Running;entry.SawRunning=true;
                entry.UnreadDuringLastRun=obs.HasUnread;entry.Samples=0;entry.Pending=ActivityEvidence.Unknown;
                continue;
            }
            if(obs.Evidence==ActivityEvidence.Completed||obs.Evidence==ActivityEvidence.Error||obs.Evidence==ActivityEvidence.Attention)
            {
                entry.State=obs.Evidence==ActivityEvidence.Completed?TabActivity.Finished:obs.Evidence==ActivityEvidence.Error?TabActivity.Error:TabActivity.Attention;
                entry.SawRunning=false;entry.Samples=0;continue;
            }
            if(entry.Pending!=obs.Evidence){entry.Pending=obs.Evidence;entry.PendingSince=now;entry.Samples=1;}
            else entry.Samples++;
            bool stable=entry.Samples>=2&&now-entry.PendingSince>=TimeSpan.FromMilliseconds(1200);
            if(entry.SawRunning)
            {
                bool endEvidence=obs.Evidence==ActivityEvidence.Ready||
                    (obs.Evidence==ActivityEvidence.Unread&&!entry.UnreadDuringLastRun);
                if(stable&&endEvidence){entry.State=TabActivity.Finished;entry.SawRunning=false;}
                else if(stable)entry.State=TabActivity.Unknown;
                continue;
            }
            // An exposed row with no activity marker is idle by sidebar
            // evidence, not an unavailable row. Switching away removes the
            // current composer's Ready signal but must not reset that status.
            // A confirmed end stays until a new positive activity signal.
            if(entry.State==TabActivity.Finished)continue;
            if(obs.Evidence==ActivityEvidence.Unread)
            {
                entry.State=TabActivity.Unread;
                continue;
            }
            if(obs.Evidence==ActivityEvidence.NoMarker)
            {
                if(entry.State is TabActivity.Attention or TabActivity.Error)
                {
                    // Transient disappearance of an explicit issue is not a
                    // reliable recovery. Wait for a stable observation.
                    if(stable)entry.State=TabActivity.Idle;
                }
                else entry.State=TabActivity.Idle;
            }
            else entry.State=obs.Evidence==ActivityEvidence.Ready?TabActivity.Idle:TabActivity.Unknown;
        }
    }
    internal TabActivity Get(ChatKey key,DateTime now)
    {
        if(!_entries.TryGetValue(key,out var e)||now-e.LastSeen>TimeSpan.FromSeconds(20))return TabActivity.Unknown;
        return e.State;
    }
    internal bool IsUnread(ChatKey key,DateTime now) =>
        _entries.TryGetValue(key,out var entry)&&now-entry.LastSeen<=TimeSpan.FromSeconds(20)&&entry.HasUnread;
    internal static string ShortLabel(TabActivity state)=>state switch
    {
        TabActivity.Running=>"執行中",
        TabActivity.Finished=>"已完成",
        TabActivity.Unread=>"未讀",
        TabActivity.Attention=>"待處理",
        TabActivity.Error=>"錯誤",
        TabActivity.Idle=>"閒置",
        _=>"未確認"
    };
    internal static (string Glyph,string Text,string Color) Visual(TabActivity state,bool dark)=>state switch
    {
        TabActivity.Running=>("●","執行中（官方顯示處理中）",dark?"#91BCE5":"#497FAF"),
        TabActivity.Finished=>("✓","已完成／結束（結果未驗證）",dark?"#91BFA2":"#478365"),
        TabActivity.Unread=>("•","有未讀更新（未確認執行結束）",dark?"#BEADDE":"#8871AD"),
        TabActivity.Attention=>("!","需要操作或核准",dark?"#D9B378":"#A06C25"),
        TabActivity.Error=>("!","官方顯示執行錯誤",dark?"#E89090":"#BA4545"),
        TabActivity.Idle=>("○","閒置（側欄未顯示執行訊號）",dark?"#919AA7":"#7A8490"),
        _=>("·","狀態未確認：官方訊號不足或已過期",dark?"#747E8B":"#969CA5")
    };
}

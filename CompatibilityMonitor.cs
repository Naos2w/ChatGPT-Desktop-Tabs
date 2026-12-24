using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WorkspaceNative;

internal sealed record CompatibilityReport(string Version,string? PreviousVersion,string Status,DateTime CheckedUtc,
    int Rows,bool Titlebar,bool Activity,bool CurrentResolved);

internal sealed class CompatibilityMonitor
{
    internal static string Pathname=>Path.Combine(Path.GetDirectoryName(TabRailStore.Pathname)!,"compatibility.json");
    private readonly string? _path;
    private string? _version;
    private string? _previous;
    private int _failures;
    internal CompatibilityReport? Report {get;private set;}
    internal bool WarningPending {get;private set;}
    internal bool VersionKnown=>_version is not null;
    internal CompatibilityMonitor(string? path)
    {
        _path=path;
        if(path is null)return;
        try{if(File.Exists(path))Report=JsonSerializer.Deserialize<CompatibilityReport>(File.ReadAllText(path));}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){}
    }
    internal static string? PackageVersion(string? path)
    {
        if(path is null)return null;
        var match=Regex.Match(path,@"(?:^|[\\/])OpenAI\.(?:Codex|ChatGPT)_(\d+\.\d+\.\d+\.\d+)_[^\\/]+[\\/]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        return match.Success?match.Groups[1].Value:null;
    }
    internal static string? ReadVersion(NativeWindow target)
    {
        try
        {
            using var p=Process.GetProcessById(target.Pid);
            if(p.StartTime.ToUniversalTime().Ticks!=target.StartTicks)return null;
            var path=p.MainModule?.FileName;
            if(path is null)return null;
            return PackageVersion(path)??(FileVersionInfo.GetVersionInfo(path).ProductVersion is string v&&Version.TryParse(v,out _)?"exe "+v:null);
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException){return null;}
    }
    internal void Begin(string? version,DateTime now)
    {
        if(version is null){_version=null;_failures=0;WarningPending=false;return;}
        if(version==_version)return;
        _previous=Report?.Version!=version?Report?.Version:Report?.PreviousVersion;
        _version=version;_failures=0;WarningPending=false;
        Publish(new(version,_previous,"Pending",now,0,false,false,false));
    }
    internal void Observe(SidebarSnapshot? snapshot,bool eligible,bool hasSavedTabs,DateTime now)
    {
        if(_version is null)return;
        var rows=snapshot?.Rows.Count??0;
        var ready=snapshot?.Ready==true;
        var activity=snapshot?.Activities.Available==true;
        var identified=snapshot?.CurrentKey is not null;
        var narrow=ready&&snapshot!.Width-snapshot.LeftInset-snapshot.RightInset<160;
        if(ready&&!narrow&&rows>0&&activity)
        {
            _failures=0;WarningPending=false;
            if(Report?.Status!="Healthy")Publish(new(_version,_previous,"Healthy",now,rows,ready,activity,identified));
            return;
        }
        // Empty accounts, narrow/minimized/background windows are inconclusive.
        if(!eligible||narrow||(ready&&rows==0&&!hasSavedTabs))
        {_failures=0;return;}
        if(++_failures<3||Report?.Status=="NeedsAttention")return;
        WarningPending=true;
        Publish(new(_version,_previous,"NeedsAttention",now,rows,ready,activity,identified));
    }
    internal void Recheck(DateTime now)
    {
        if(_version is null)return;
        _failures=0;WarningPending=false;
        Publish(new(_version,_previous,"Pending",now,0,false,false,false));
    }
    internal void Acknowledge()=>WarningPending=false;
    private void Publish(CompatibilityReport report)
    {
        Report=report;
        if(_path is null)return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp=_path+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
            File.Move(temp,_path,true);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
    internal static int RunChecks()
    {
        int count=0;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException("Compatibility FAIL: "+label);count++;}
        var now=DateTime.UtcNow;
        var m=new CompatibilityMonitor(null);
        Check(PackageVersion(@"C:\Program Files\WindowsApps\OpenAI.Codex_26.1218.5643.0_x64__abc\app\ChatGPT.exe")=="26.1218.5643.0","package version");
        Check(PackageVersion(@"C:\Other\ChatGPT.exe") is null,"unpackaged path");
        m.Begin("1.0.0.0",now);
        Check(m.Report?.Status=="Pending","first version pending");
        m.Observe(null,false,true,now);m.Observe(null,false,true,now);m.Observe(null,false,true,now);
        Check(m.Report?.Status=="Pending","background failures ignored");
        m.Observe(null,true,true,now);m.Observe(null,true,true,now);
        Check(!m.WarningPending,"transient failures ignored");
        m.Observe(null,true,true,now);
        Check(m.WarningPending&&m.Report?.Status=="NeedsAttention","three failures warn");
        m.Acknowledge();m.Observe(null,true,true,now);
        Check(!m.WarningPending,"no repeated warning");
        var key=new ChatKey("fixture","Recent");
        var good=new SidebarSnapshot([new(key,null!,true)],null,100,100,33,1000){Activities=new(true,new Dictionary<ChatKey,ActivityObservation>())};
        m.Observe(good,true,true,now);
        Check(m.Report?.Status=="Healthy"&&!m.WarningPending,"recovery and unnamed current allowed");
        m.Begin("1.0.0.0",now);
        Check(m.Report?.Status=="Healthy","same version no reset");
        m.Begin("2.0.0.0",now);
        Check(m.Report?.Status=="Pending"&&m.Report.PreviousVersion=="1.0.0.0","version change rechecks");
        var empty=new SidebarSnapshot([],null,100,100,33,1000);
        for(int i=0;i<3;i++)m.Observe(empty,true,false,now);
        Check(m.Report?.Status=="Pending","empty account inconclusive");
        m.Recheck(now);Check(m.Report?.Status=="Pending","manual recheck");
        return count;
    }
}

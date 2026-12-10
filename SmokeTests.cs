using System.IO;
namespace WorkspaceNative;
public static class SmokeTests
{
    public static string Run()
    {
        int count=0;
        void Assert(bool ok,string name){if(!ok)throw new InvalidOperationException("FAIL: "+name);count++;}
        var valid="codex://threads/01234567-89ab-4cde-8fab-0123456789ab";
        Assert(DesktopBridge.IsLocalThreadLink(valid),"canonical local link");
        foreach(var invalid in new[]{"https://chatgpt.com/c/123","codex://threads/new","codex://settings","codex://threads/00000000-0000-0000-0000-000000000000",valid+"?prompt=hello",valid+"#fragment",valid+"/extra",valid+"\n","file:///C:/Windows"})
            Assert(!DesktopBridge.IsLocalThreadLink(invalid),"reject "+invalid);
        var s=WorkspaceStore.Preview();
        Assert(WorkspaceStore.Visible(s,"Chat","").Count()==1,"Chat filter");
        Assert(WorkspaceStore.Visible(s,"Work","").Count()==2,"Work filter");
        Assert(WorkspaceStore.Visible(s,"Codex","").Count()==1,"Codex filter");
        Assert(WorkspaceStore.Visible(s,"Pinned","").Count()==1,"Pinned filter");
        Assert(WorkspaceStore.Visible(s,"Projects","").Count()==5,"Projects group");
        Assert(WorkspaceStore.Visible(s,"All","development").Count()==2,"Project search");
        Assert(!WorkspaceStore.Visible(s,"All","unmatched").Any(),"Empty search");
        Assert(WorkspaceStore.Visible(s,"All","").First().Pinned,"Pin order");
        s.Tabs[1].LastOpened=DateTimeOffset.UtcNow;
        Assert(WorkspaceStore.Visible(s,"Recents","").Count()==1,"Recents filter");
        var path=Path.Combine(Path.GetTempPath(),"workspace-native-test-"+Guid.NewGuid(),"state.json");
        try
        {
            s.Tabs[0].WindowHandle=456;s.Tabs[0].WindowPid=12;s.Tabs[0].WindowStartTicks=34;s.ActiveId=s.Tabs[0].Id;s.Dark=true;
            WorkspaceStore.Save(s,path);
            var loaded=WorkspaceStore.Load(path);
            Assert(loaded.Tabs.Count==5,"Persistence");
            Assert(loaded.ActiveId==s.ActiveId&&loaded.Dark,"State restore");
            Assert(loaded.Tabs[0].WindowHandle==0&&loaded.Tabs[0].WindowPid==0,"Transient native window binding");
            Assert(loaded.Tabs[2].DeepLink==s.Tabs[2].DeepLink,"Local link persistence");
            File.WriteAllText(path,"{bad");
            Assert(WorkspaceStore.Load(path).Tabs.Count==0,"Malformed file handling");
        }
        finally {if(Directory.Exists(Path.GetDirectoryName(path)))Directory.Delete(Path.GetDirectoryName(path)!,true);}
        Assert(!DesktopBridge.Open(new WorkspaceTab{Title="manual"}).Routed,"No fabricated cloud navigation");
        return $"PASS {count} checks\n"+DesktopBridge.Probe();
    }
}

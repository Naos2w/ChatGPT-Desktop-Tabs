using System.IO;
using System.Text.Json;

namespace WorkspaceNative;
public sealed class RailState
{
    public List<ChatKey> Tabs {get;set;}=[];
    public bool Dark {get;set;}=true;
}
public static class TabRailStore
{
    public static string Pathname=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ChatGPTWorkspaceNative","rail.json");
    public static RailState Load(string? path=null)
    {
        try
        {
            path??=Pathname;
            if(!File.Exists(path))return new();
            var s=JsonSerializer.Deserialize<RailState>(File.ReadAllText(path))??new();
            s.Tabs=(s.Tabs??[]).Where(x=>x is not null&&!string.IsNullOrWhiteSpace(x.Title)&&x.Section is not null).Distinct().Take(50).ToList();
            return s;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){return new();}
    }
    public static void Save(RailState state,string? path=null)
    {
        path??=Pathname;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp=path+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(state,new JsonSerializerOptions{WriteIndented=true}));
        File.Move(temp,path,true);
    }
}

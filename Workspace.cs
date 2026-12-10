using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorkspaceNative;

public enum Section { Chat, Work, Codex, Projects }
public sealed class WorkspaceTab
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public Section Section { get; set; }
    public string Project { get; set; } = "";
    public string DeepLink { get; set; } = "";
    public bool Pinned { get; set; }
    public DateTimeOffset LastOpened { get; set; }
    [JsonIgnore] public nint WindowHandle { get; set; }
    [JsonIgnore] public int WindowPid { get; set; }
    [JsonIgnore] public long WindowStartTicks { get; set; }
    [JsonIgnore] public string RouteLabel => DesktopBridge.IsLocalThreadLink(DeepLink) ? "Local deep link" : WindowHandle != 0 ? "Native window · this session" : "Manual navigation";
    [JsonIgnore] public string GroupLabel => string.IsNullOrWhiteSpace(Project) ? Section.ToString() : $"{Section} / {Project}";
    [JsonIgnore] public string PinLabel => Pinned ? "◆ " : "";
}
public sealed class WorkspaceState
{
    public List<WorkspaceTab> Tabs { get; set; } = [];
    public Guid? ActiveId { get; set; }
    public bool Dark { get; set; }
    public bool AlwaysOnTop { get; set; }
}
public static class WorkspaceStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ChatGPTWorkspaceNative","workspace.json");
    public static WorkspaceState Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path)) return new();
        try
        {
            var state = JsonSerializer.Deserialize<WorkspaceState>(File.ReadAllText(path), Options) ?? new();
            state.Tabs ??= [];
            state.Tabs = state.Tabs.Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Title) && Enum.IsDefined(t.Section))
                .GroupBy(t=>t.Id).Select(g=>g.First()).ToList();
            foreach(var t in state.Tabs) { t.Project ??= ""; t.DeepLink ??= ""; if (!DesktopBridge.IsLocalThreadLink(t.DeepLink)) t.DeepLink = ""; }
            if (!state.Tabs.Any(t=>t.Id==state.ActiveId)) state.ActiveId = null;
            return state;
        }
        catch (JsonException) { return new(); }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
    }
    public static void Save(WorkspaceState state,string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Atomic same-directory replacement; window handles are never persisted.
        var temp = path + ".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(state,Options));
        File.Move(temp,path,true);
    }
    public static IEnumerable<WorkspaceTab> Visible(WorkspaceState state,string section,string query)
    {
        var q = query.Trim();
        return state.Tabs.Where(t => section switch {
            "All" => true, "Pinned" => t.Pinned, "Recents" => t.LastOpened != default,
            "Projects" => t.Section == Section.Projects || !string.IsNullOrWhiteSpace(t.Project),
            _ => t.Section.ToString() == section
        }).Where(t=>q.Length==0 || (t.Title+" "+t.Project+" "+t.Section).Contains(q,StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(t=>t.Pinned).ThenByDescending(t=>section=="Recents"?t.LastOpened:default);
    }
    public static WorkspaceState Preview() => new() {
        Tabs = [
          new() {Title="Product planning",Section=Section.Chat,Pinned=true,Project="Design"},
          new() {Title="Weekly research",Section=Section.Work,Project="Research"},
          new() {Title="Desktop prototype",Section=Section.Codex,Project="Development",DeepLink="codex://threads/00000000-0000-4000-8000-000000000001"},
          new() {Title="Home project",Section=Section.Projects,Project="Personal"},
          new() {Title="Release review",Section=Section.Work,Project="Development"}
        ]
    };
}

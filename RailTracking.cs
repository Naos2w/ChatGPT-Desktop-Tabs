namespace WorkspaceNative;

// Visibility is derived only from target existence and foreground ownership.
// An accessibility scan, window redraw, or popup focus transition cannot hide it.
internal sealed class RailVisibility
{
    private DateTime? _lastRelated;
    internal bool ShouldShow(DateTime now,bool targetUsable,bool related)
    {
        if(!targetUsable){_lastRelated=null;return false;}
        if(related){_lastRelated=now;return true;}
        return _lastRelated is DateTime last&&now-last<TimeSpan.FromMilliseconds(750);
    }
}
internal static class RailPolling
{
    internal static bool ShouldRefresh(DateTime now,DateTime lastRead,bool targetExists,bool foreground,bool hasTabs,bool navigationBusy,bool geometryChanged)
    {
        if(!targetExists||navigationBusy||(!foreground&&!hasTabs))return false;
        var interval=foreground?(geometryChanged?TimeSpan.FromMilliseconds(500):TimeSpan.FromSeconds(3)):TimeSpan.FromSeconds(5);
        return now-lastRead>=interval;
    }
}
internal readonly record struct RailPlacement(int X,int Y,int Width,int Height);
internal sealed record RailSlot(int LeftInset,int RightInset,int Height,int Width,uint Dpi)
{
    internal RailPlacement? Place(int left,int top,int currentWidth,uint currentDpi)
    {
        if(Dpi!=currentDpi||Height<20||LeftInset<=0||RightInset<=0)return null;
        // Preserve the last measured safe insets. On resize, use the narrower
        // of the old and current safe spans until the next successful scan.
        var usable=Math.Min(currentWidth,Width)-LeftInset-RightInset;
        if(usable<160)return null;
        return new(left+LeftInset,top+2,usable,Height);
    }
}

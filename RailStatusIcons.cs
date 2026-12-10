using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Path = System.Windows.Shapes.Path;

namespace WorkspaceNative;

// Vector paths instead of font glyphs: consistent weight at small sizes and
// distinct shapes for color-blind users. Both slots retain their geometry.
internal sealed class RailStatusIcons : Grid
{
    private readonly Path _primary;
    private readonly Path _unread;
    private readonly RotateTransform _rotation=new();
    private TabActivity? _state;
    private bool _dark;
    private bool _spinning;
    internal TabActivity State=>_state??TabActivity.Unknown;
    internal bool UnreadVisible=>_unread.Visibility==Visibility.Visible;
    internal bool IsSpinning=>_spinning;
    internal const double SlotWidth=31;
    private static readonly IReadOnlyDictionary<TabActivity,Geometry> Shapes=
        new Dictionary<TabActivity,Geometry>
        {
            [TabActivity.Running]=Shape("M 8,2.2 A 5.8,5.8 0 1 1 2.2,8"),
            [TabActivity.Finished]=Shape("M 3.1,8 L 6.4,11.2 L 12.9,4.6"),
            [TabActivity.Unread]=Shape("M 8,2.7 A 5.3,5.3 0 1 1 8,13.3 A 5.3,5.3 0 1 1 8,2.7"),
            [TabActivity.Idle]=Shape("M 8,2.6 A 5.4,5.4 0 1 1 8,13.4 A 5.4,5.4 0 1 1 8,2.6 M 5.5,8 L 10.5,8"),
            [TabActivity.Attention]=Shape("M 8,2 L 14,13 L 2,13 Z M 8,6 L 8,9 M 8,11 L 8,11.2"),
            [TabActivity.Error]=Shape("M 8,2.4 A 5.6,5.6 0 1 1 8,13.6 A 5.6,5.6 0 1 1 8,2.4 M 5.8,5.8 L 10.2,10.2 M 10.2,5.8 L 5.8,10.2"),
            [TabActivity.Unknown]=Shape("M 5.2,8 L 10.8,8")
        };
    internal RailStatusIcons()
    {
        Width=SlotWidth;Height=18;VerticalAlignment=VerticalAlignment.Center;
        IsHitTestVisible=false;
        _primary=MakePath(16,1.75);
        _primary.RenderTransform=_rotation;
        _primary.RenderTransformOrigin=new Point(.5,.5);
        _primary.HorizontalAlignment=HorizontalAlignment.Left;
        _unread=MakePath(12,1.6);
        _unread.Data=Shape("M 6,1.8 A 4.2,4.2 0 1 1 6,10.2 A 4.2,4.2 0 1 1 6,1.8");
        _unread.HorizontalAlignment=HorizontalAlignment.Right;
        _unread.Visibility=Visibility.Hidden;
        Children.Add(_primary);Children.Add(_unread);
    }
    private static Geometry Shape(string data)
    {
        var g=Geometry.Parse(data);g.Freeze();return g;
    }
    private static Path MakePath(double size,double thickness)=>new()
    {
        Width=size,Height=size,Stretch=Stretch.None,StrokeThickness=thickness,
        StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
        StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center
    };
    private static SolidColorBrush BrushFor(TabActivity state,bool dark)
    {
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(TabActivityTracker.Visual(state,dark).Color));
        brush.Freeze();return brush;
    }
    internal void Set(TabActivity state,bool hasUnread,bool dark,bool animate)
    {
        if(_state!=state||_dark!=dark)
        {
            _state=state;_dark=dark;
            _primary.Data=Shapes[state];
            _primary.Stroke=BrushFor(state,dark);
            _unread.Stroke=BrushFor(TabActivity.Unread,dark);
        }
        _unread.Visibility=hasUnread&&state!=TabActivity.Unread?Visibility.Visible:Visibility.Hidden;
        var spin=state==TabActivity.Running&&animate;
        if(spin==_spinning)return;
        _spinning=spin;
        _rotation.BeginAnimation(RotateTransform.AngleProperty,null);
        _rotation.Angle=0;
        if(spin)
            _rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(950))
            {RepeatBehavior=RepeatBehavior.Forever},HandoffBehavior.SnapshotAndReplace);
    }
    internal void Stop()
    {
        if(!_spinning)return;
        _spinning=false;
        _rotation.BeginAnimation(RotateTransform.AngleProperty,null);
        _rotation.Angle=0;
    }
}

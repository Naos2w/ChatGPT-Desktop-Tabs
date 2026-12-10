namespace WorkspaceNative;

// Physical DIP offsets, not logical item indexes. One target accumulates wheel
// deltas, so a rapid wheel or precision device never starts competing animations.
internal sealed class RailScrollMotion
{
    internal const double WheelStep=112;
    internal const double SettleDistance=.35;
    internal double Position {get;private set;}
    internal double Target {get;private set;}
    internal bool Active {get;private set;}
    private int _direction;
    private static double Clamp(double value,double max)=>Math.Clamp(value,0,Math.Max(0,max));

    internal static double WheelDistance(int delta,bool horizontal) =>
        (horizontal?1d:-1d)*delta/120d*WheelStep;
    internal static double PageDistance(double viewport)=>Math.Max(WheelStep,viewport*.72);
    internal static double RevealTarget(double current,double viewport,double start,double end,double max)
    {
        if(viewport<=0)return Clamp(current,max);
        double padding=8;
        if(end-start>Math.Max(0,viewport-2*padding))return Clamp(start-padding,max);
        if(start<current+padding)return Clamp(start-padding,max);
        if(end>current+viewport-padding)return Clamp(end-viewport+padding,max);
        return Clamp(current,max);
    }
    internal void Reset(double current,double max)
    {
        Position=Target=Clamp(current,max);Active=false;_direction=0;
    }
    internal void Nudge(double distance,double actual,double max,bool animated)
    {
        if(!Active)Reset(actual,max);
        Constrain(max);
        if(distance==0)return;
        int direction=Math.Sign(distance);
        // Reversing a wheel gesture cancels any remaining travel in the old
        // direction rather than forcing the user to undo queued wheel ticks.
        if(_direction!=0&&direction!=_direction)Target=Position;
        _direction=direction;
        SetTarget(Target+distance,max,animated);
    }
    internal void GoTo(double offset,double actual,double max,bool animated)
    {
        if(!Active)Reset(actual,max);
        Constrain(max);
        SetTarget(offset,max,animated);
        _direction=Math.Sign(Target-Position);
    }
    private void SetTarget(double offset,double max,bool animated)
    {
        Target=Clamp(offset,max);
        Active=animated&&Math.Abs(Target-Position)>SettleDistance;
        if(!Active){Position=Target;_direction=0;}
    }
    internal void Constrain(double max)
    {
        Position=Clamp(Position,max);Target=Clamp(Target,max);
        if(Math.Abs(Target-Position)<=SettleDistance)
        {Position=Target;Active=false;_direction=0;}
    }
    internal double Advance(double elapsedSeconds,double max)
    {
        Constrain(max);
        if(!Active)return Position;
        // Frame-rate-independent critically damped ease-out, no overshoot.
        // Typical motion settles in about 0.25–0.35 seconds.
        var fraction=1-Math.Exp(-Math.Clamp(elapsedSeconds,0,.10)/.048);
        Position=Clamp(Position+(Target-Position)*fraction,max);
        if(Math.Abs(Target-Position)<=SettleDistance)
        {Position=Target;Active=false;_direction=0;}
        return Position;
    }
}

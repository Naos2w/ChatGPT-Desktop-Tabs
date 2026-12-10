namespace WorkspaceNative;

internal static class RailScrollChecks
{
    internal static int Run()
    {
        int count=0;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException("Scroll FAIL: "+label);count++;}
        bool Near(double a,double b)=>Math.Abs(a-b)<.001;
        Check(Near(RailScrollMotion.WheelDistance(120,false),-112),"wheel up goes left");
        Check(Near(RailScrollMotion.WheelDistance(-120,false),112),"wheel down goes right");
        Check(Near(RailScrollMotion.WheelDistance(120,true),112),"native horizontal right");
        Check(Near(RailScrollMotion.WheelDistance(-120,true),-112),"native horizontal left");
        Check(Near(RailScrollMotion.WheelDistance(-15,false),14),"fractional wheel preserved");
        var m=new RailScrollMotion();
        m.Nudge(112,0,1000,true);
        Check(m.Active&&Near(m.Position,0)&&Near(m.Target,112),"animate instead of jump");
        double first=m.Advance(.016,1000);
        Check(first>0&&first<112,"intermediate offset");
        m.Nudge(112,first,1000,true);
        Check(Near(m.Target,224),"rapid ticks accumulate");
        double second=m.Advance(.016,1000);
        Check(second>first&&second<224,"forward motion continuous");
        m.Nudge(-14,second,1000,true);
        Check(Near(m.Target,second-14),"reverse cancels pending travel");
        double reverse=m.Advance(.016,1000);
        Check(reverse<second&&reverse>m.Target,"reverse moves immediately");
        for(int i=0;i<60&&m.Active;i++)m.Advance(.016,1000);
        Check(!m.Active&&Near(m.Position,m.Target),"settles exactly");
        m.Reset(950,1000);m.Nudge(600,950,1000,true);
        Check(Near(m.Target,1000),"right boundary clamped");
        for(int i=0;i<60&&m.Active;i++)m.Advance(.016,1000);
        Check(Near(m.Position,1000)&&!m.Active,"no right overshoot");
        m.Nudge(-2000,1000,1000,true);
        Check(Near(m.Target,0),"left boundary clamped");
        m.Constrain(0);
        Check(!m.Active&&Near(m.Position,0)&&Near(m.Target,0),"no overflow stops motion");
        m.Nudge(50,20,1000,false);
        Check(!m.Active&&Near(m.Position,70),"reduced motion immediate");
        m.Nudge(300,70,1000,true);m.Constrain(100);
        Check(Near(m.Target,100)&&m.Position<=100,"resize clamps pending motion");
        m.Reset(100,1000);
        Check(!m.Active&&Near(m.Position,100),"hide or rebuild resets");
        Check(Near(RailScrollMotion.PageDistance(500),360),"arrow follows viewport");
        Check(Near(RailScrollMotion.RevealTarget(100,300,150,240,1000),100),"visible tab does not scroll");
        Check(Near(RailScrollMotion.RevealTarget(100,300,420,520,1000),228),"reveal right tab");
        Check(Near(RailScrollMotion.RevealTarget(200,300,30,80,1000),22),"reveal left tab");
        Check(Near(RailScrollMotion.RevealTarget(0,200,300,600,1000),292),"oversized tab aligns start");
        return count;
    }
}

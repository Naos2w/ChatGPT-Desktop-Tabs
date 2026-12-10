namespace WorkspaceNative;
internal static class ActivityChecks
{
    internal static int Run()
    {
        var count=0;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException("Activity FAIL: "+label);count++;}
        var a=new ChatKey("A","Recent");var b=new ChatKey("B","Pinned");var now=DateTime.UtcNow;
        var tracker=new TabActivityTracker();
        DateTime T(double seconds)=>now.AddSeconds(seconds);
        void Put(double seconds,ActivityEvidence evidence,bool unread=false)=>tracker.Observe(new(true,new Dictionary<ChatKey,ActivityObservation>{[a]=new(evidence,unread)}),[a,b],T(seconds));
        TabActivity Get(double seconds)=>tracker.Get(a,T(seconds));
        Check(NativeActivity.StatusLabel("處理中")==ActivityEvidence.Running,"official localized processing");
        Check(NativeActivity.StatusLabel("已完成")==ActivityEvidence.Completed,"explicit completion");
        Check(NativeActivity.StatusLabel("not processing")==ActivityEvidence.Unknown,"no substring guesses");
        Check(NativeActivity.ComposerLabel("開始語音對話")==ActivityEvidence.Ready,"observed ready composer");
        Check(NativeActivity.Merge(new(ActivityEvidence.Running),ActivityEvidence.Unread)==new ActivityObservation(ActivityEvidence.Running,true),"running wins over unread");
        Check(Get(0)==TabActivity.Unknown,"unknown on startup");
        Put(0,ActivityEvidence.Unread,true);Check(Get(0)==TabActivity.Unread,"unread alone not finished");
        Put(1,ActivityEvidence.Running);Check(Get(1)==TabActivity.Running,"run starts");
        Check(tracker.Get(b,T(1))==TabActivity.Unknown,"no cross-tab attribution");
        Put(2,ActivityEvidence.Unread,true);Check(Get(2)==TabActivity.Running,"one observation cannot end run");
        Put(4,ActivityEvidence.Unread,true);Check(Get(4)==TabActivity.Finished,"new unread after run");
        Check(tracker.IsUnread(a,T(4)),"finished and unread coexist");
        Put(5,ActivityEvidence.NoMarker);Check(Get(5)==TabActivity.Finished,"end survives clearing unread");
        Check(!tracker.IsUnread(a,T(5)),"read marker clears independently");
        Check(!tracker.IsUnread(b,T(5)),"unread not attributed to other tabs");
        Put(6,ActivityEvidence.Running);Check(Get(6)==TabActivity.Running,"new run replaces completed");
        Put(7,ActivityEvidence.NoMarker);Put(9,ActivityEvidence.NoMarker);
        Check(Get(9)==TabActivity.Unknown,"spinner absence is unknown");
        Put(10,ActivityEvidence.Ready);Put(12,ActivityEvidence.Ready);
        Check(Get(12)==TabActivity.Finished,"confirmed ready after known run");
        Put(13,ActivityEvidence.Running,true);Put(14,ActivityEvidence.Unread,true);Put(16,ActivityEvidence.Unread,true);
        Check(Get(16)==TabActivity.Unknown,"preexisting unread not completion");
        Put(17,ActivityEvidence.Error);Check(Get(17)==TabActivity.Error,"explicit error");
        Put(18,ActivityEvidence.Attention);Check(Get(18)==TabActivity.Attention,"explicit approval");
        Put(19,ActivityEvidence.Completed);Check(Get(19)==TabActivity.Finished,"explicit completion");
        Check(Get(40)==TabActivity.Unknown,"stale result unknown");
        Put(41,ActivityEvidence.Running);
        tracker.Observe(ActivitySnapshot.Unavailable,[a,b],T(42));
        Check(Get(42)==TabActivity.Running,"temporary scan failure preserves state");
        Check(Get(62)==TabActivity.Unknown,"missing signal expires");
        Put(63,ActivityEvidence.Unread,true);Check(Get(63)==TabActivity.Unread,"no completion across long gap");
        Check(tracker.IsUnread(a,T(63))&&!tracker.IsUnread(a,T(84)),"stale unread expires");
        tracker.Forget(a);Check(Get(64)==TabActivity.Unknown&&!tracker.IsUnread(a,T(64)),"removed tab not retained");
        return count;
    }
}

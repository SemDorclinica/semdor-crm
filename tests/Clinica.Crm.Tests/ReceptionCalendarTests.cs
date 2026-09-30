using Clinica.Crm;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class ReceptionCalendarTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-calendar-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    public ReceptionCalendarTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir,"crm.db"), Agents = [new("ana","Ana"),new("bia","Bia")], Inboxes = [new("sender","Fictício")] };
        store = new(settings); workspace = new(settings);
    }
    static DateTimeOffset At(int day, int hour, int minute=0) => new(2026,10,day,hour,minute,0,TimeSpan.FromHours(-3));
    static ReceptionCalendarRevision Week() => new() { From=At(1,0), HoursVersion=1, Enabled=true,
        Windows=Enumerable.Range(1,5).SelectMany(d=>new ReceptionWindow[]{new(d,480,720),new(d,780,1080)}).ToArray() };
    ReceptionHours Configure() { var h=store.Hours();h.Enabled=true;h.Windows=Week().Windows;return store.SaveHours(h,"ana",workspace); }
    [Fact] public void FridayEveningToMondayMorningExcludesNightAndWeekend() => Assert.Equal(600d,ReceptionCalendar.Seconds([Week()],At(2,17,55),At(5,8,5)));
    [Fact] public void LunchBreakDoesNotIncreaseTheReceptionClock() => Assert.Equal(600d,ReceptionCalendar.Seconds([Week()],At(5,11,55),At(5,13,5)));
    [Fact] public void ClosedDateExcludesAllOfThatDaysWindows() { var r=Week();r.ClosedDates=[new(2026,10,5)];Assert.Equal(600d,ReceptionCalendar.Seconds([r],At(2,17,55),At(6,8,5))); }
    [Fact] public void PartialSecondsAndWindowBoundariesArePreserved() {
        Assert.Equal(24.75d,ReceptionCalendar.Seconds([Week()],At(5,11,59).AddSeconds(45.5),At(5,13).AddSeconds(10.25)));
        Assert.Equal(0d,ReceptionCalendar.Seconds([Week()],At(5,12),At(5,13)));
    }
    [Fact] public void CalendarChangesApplyOnlyFromTheirRecordedTime() {
        var old=Week();var next=Week();next.From=At(5,9);next.HoursVersion=2;next.Windows=[new(1,780,1080)];
        Assert.Equal(3600d,ReceptionCalendar.Seconds([old,next],At(5,8,30),At(5,13,30)));
        Assert.Equal(900d,ReceptionCalendar.Seconds([old,next],At(5,8,30),At(5,8,45)));
    }
    [Fact] public void DisablingAndReenablingCannotManufactureAPartialMeasurement() {
        var old=Week();var off=Week();off.From=At(5,9);off.Enabled=false;off.HoursVersion=2;
        var on=Week();on.From=At(5,10);on.HoursVersion=3;
        Assert.Null(ReceptionCalendar.Seconds([old,off,on],At(5,8,30),At(5,10,30)));
        Assert.Equal(600d,ReceptionCalendar.Seconds([old,off,on],At(5,10,10),At(5,10,20)));
    }
    [Fact] public void UnknownHistoryIsExcludedRatherThanConvertedToZero() {
        var old=Week();var unknown=Week();unknown.From=At(5,9);unknown.Known=false;unknown.HoursVersion=2;
        Assert.Equal(600d,ReceptionCalendar.Seconds([old,unknown],At(5,8,10),At(5,8,20)));
        Assert.Null(ReceptionCalendar.Seconds([old,unknown],At(5,8,30),At(5,9,30)));
    }
    [Fact] public void AWaitBeginningBeforeObservationHasNoBusinessMeasurement() => Assert.Null(ReceptionCalendar.Seconds([Week()],At(1,0).AddSeconds(-1),At(2,9)));
    [Fact] public void ReversedTimesAreNotMeasured() => Assert.Null(ReceptionCalendar.Seconds([Week()],At(5,9),At(5,8)));
    [Fact] public void WholeWeeksAndClosedDatesAreCountedAcrossMultipleYears() {
        var r=Week();r.ClosedDates=[new(2026,12,25),new(2027,1,1),new(2027,1,2)];
        var start=new DateOnly(2026,10,1);var end=new DateOnly(2036,10,1);
        var days=Enumerable.Range(0,end.DayNumber-start.DayNumber).Select(start.AddDays)
            .Count(d=>d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !r.ClosedDates.Contains(d));
        Assert.Equal(days*9*3600d,ReceptionCalendar.Seconds([r],At(1,0),new(2036,10,1,0,0,0,TimeSpan.FromHours(-3))));
    }
    [Fact] public void MidnightEndAndUtcDatesUseBrasilia() {
        var r=Week();r.Windows=[new(6,0,1440),new(0,0,1440)];
        Assert.Equal(600d,ReceptionCalendar.Seconds([r],At(3,23,55).ToUniversalTime(),At(4,0,5).ToUniversalTime()));
    }
    [Fact] public void EqualTimestampsUseTheLaterHoursVersion() {
        var a=Week();var b=Week();b.Enabled=false;b.HoursVersion=2;
        Assert.Null(ReceptionCalendar.Seconds([b,a],At(1,8),At(1,9)));
    }
    [Fact] public void EmptyOrDisabledCalendarIsNotAZeroResponseTime() {
        Assert.Null(ReceptionCalendar.Seconds([],At(5,8),At(5,9)));
        var r=Week();r.Enabled=false;Assert.Null(ReceptionCalendar.Seconds([r],At(5,8),At(5,8)));
    }
    [Fact] public void BaselineAndRevisionsPersistWithoutPresumingHoursOrChangingOldRevisions() {
        var baseline=Assert.Single(store.CalendarHistory());Assert.False(baseline.Enabled);Assert.Empty(baseline.Windows);
        var h=Configure();var before=store.CalendarHistory();Assert.Equal(2,before.Length);
        h.Windows=[new(1,540,600)];store.SaveHours(h,"ana",workspace);
        var restarted=new Store(settings).CalendarHistory();Assert.Equal(3,restarted.Length);
        Assert.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(restarted.Take(2).ToArray()));
        Assert.All(restarted,r=>Assert.True(r.Known));
    }
    [Fact] public void StaleCalendarSaveDoesNotAddARevision() {
        Configure();Assert.Equal(409,Assert.Throws<CrmException>(()=>store.SaveHours(new(),"ana",workspace)).Status);
        Assert.Equal(2,store.CalendarHistory().Length);
    }
    [Fact] public async Task ConcurrentEditsRecordExactlyOneSuccessfulRevision() {
        var a=store.Hours();var b=store.Hours();a.Enabled=b.Enabled=true;a.Windows=b.Windows=Week().Windows;
        var second=new Store(settings);
        async Task<int> Save(Store s,ReceptionHours h)=>await Task.Run(()=>{try{s.SaveHours(h,"ana",workspace);return 200;}catch(CrmException e){return e.Status;}});
        var statuses=await Task.WhenAll(Save(store,a),Save(second,b));Assert.Equal(new[]{200,409},statuses.Order().ToArray());
        Assert.Equal(2,store.CalendarHistory().Length);
    }
    [Fact] public void UnrecordedEditByAnOlderApplicationInvalidatesTheUnprovenPeriod() {
        var h=Configure();var before=store.CalendarHistory();
        h.Version++;h.Windows=[new(1,600,660)];h.UpdatedAt=DateTimeOffset.UtcNow;
        using(var db=new SqliteConnection("Data Source="+settings.Database)) {
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE workspace SET data=$data WHERE kind='reception-hours' AND id='main'";
            cmd.Parameters.AddWithValue("$data",JsonSerializer.Serialize(h));Assert.Equal(1,cmd.ExecuteNonQuery());
        }
        Assert.False(store.CalendarHistory().Last().Known);
        var recovered=new Store(settings).CalendarHistory();Assert.Equal(3,recovered.Length);
        Assert.False(recovered[1].Known);Assert.True(recovered[2].Known);Assert.Equal(before[1].From,recovered[1].From);
    }
    [Fact] public void ServiceMetricsRetainElapsedTimeAuthorshipAndExcludeOldUnknownCalendar() {
        var c=new Conversation { AgentId="bia",Queue="Recepção" };var start=At(2,17,55);var reply=At(5,8,5);
        c.Messages.Add(new(){Direction="in",At=start});c.Messages.Add(new(){Direction="out",AgentId="ana",At=reply,Status="accepted"});
        c.ServiceClock.Starts.Add(new(start,c.Queue));
        var measured=Assert.Single(ServiceMetrics.Calculate(c,settings.Agents,[Week()]));
        Assert.Equal(600d,measured.BusinessResponseSeconds);Assert.Equal((reply-start).TotalSeconds,measured.ReceptionResponseSeconds);
        Assert.Equal("ana",measured.FirstReplyAgentId);Assert.Equal("bia",measured.AgentId);
        Assert.Null(Assert.Single(ServiceMetrics.Calculate(c,settings.Agents,store.CalendarHistory())).BusinessResponseSeconds);
    }
    [Fact] public void AwaitingMenuAndLegacyClockHaveNoInventedBusinessWait() {
        var c=new Conversation { Queue="Recepção",Menu=new(DateTimeOffset.UtcNow,[],"job") };
        c.Messages.Add(new(){Direction="in",At=At(2,17,55)});
        c.ServiceClock.Starts.Add(new(At(2,17,55),c.Queue));
        Assert.Null(store.BusinessWait(c,[Week()],At(5,8,5)));
        c.Menu=null;Assert.Equal(600d,store.BusinessWait(c,[Week()],At(5,8,5)));
        Assert.Null(store.BusinessWait(c,store.CalendarHistory(),DateTimeOffset.UtcNow));
        c.ServiceClock.Starts.Clear();Assert.Null(store.BusinessWait(c,[Week()],At(5,8,5)));
    }
    [Fact] public async Task ProjectionNeverMixesCalendarRowsAndConfigurationAcrossConcurrentCommits(){
        var reader=new Store(settings);using var gate=new ManualResetEventSlim(false);
        var read=Task.Run(()=>{gate.Wait();for(var i=0;i<200;i++)Assert.All(reader.MetricSnapshot().Calendar,r=>Assert.True(r.Known));});
        var write=Task.Run(()=>{gate.Wait();for(var i=0;i<30;i++){var h=store.Hours();h.Enabled=true;h.Windows=[new(1,480+i,720)];store.SaveHours(h,"ana",workspace);}});
        gate.Set();await Task.WhenAll(read,write);Assert.Equal(31,reader.CalendarHistory().Length);
    }
    public void Dispose(){SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}

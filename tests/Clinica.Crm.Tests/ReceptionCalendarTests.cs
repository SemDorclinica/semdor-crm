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
    public void Dispose(){SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}

using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class CleaningTests
{
    // Week 2 of 2027: Saturday 2027-01-09 to Saturday 2027-01-16.
    private static readonly SettingsValues Defaults = new();

    [Fact]
    public void Default_deadline_is_wednesday_2359_and_reminder_tuesday_morning()
    {
        Assert.Equal(new DateTime(2027, 1, 13, 23, 59, 0), CleaningRules.Deadline(Defaults, 2027, 2));
        Assert.Equal(new DateTime(2027, 1, 12, 10, 0, 0), CleaningRules.ReminderAt(Defaults, 2027, 2));
        Assert.Equal("onsdag 2027-01-13 kl. 23:59", CleaningRules.Format(CleaningRules.Deadline(Defaults, 2027, 2)));
        Assert.True(CleaningRules.IsOpen(Defaults, 2027, 2, new DateTime(2027, 1, 13, 23, 59, 0)));
        Assert.False(CleaningRules.IsOpen(Defaults, 2027, 2, new DateTime(2027, 1, 14, 0, 0, 0)));
    }

    [Fact]
    public void Deadline_and_reminder_follow_the_settings_and_never_remind_before_arrival()
    {
        var s = Defaults with { CleaningDeadlineDaysBefore = 0, CleaningDeadlineTime = new(18, 0), CleaningReminderDaysBefore = 6, CleaningReminderTime = new(9, 30) };
        Assert.Equal(new DateTime(2027, 1, 15, 18, 0, 0), CleaningRules.Deadline(s, 2027, 2));
        Assert.Equal(new DateTime(2027, 1, 9, 9, 30, 0), CleaningRules.ReminderAt(s, 2027, 2)); // arrival day, not before
    }

    [Fact]
    public void Reminder_due_only_between_reminder_time_and_deadline_once_and_when_not_ordered()
    {
        var n = new ArrivalNotice { Year = 2027, Status = ArrivalStatus.Coming };
        Assert.False(CleaningRules.ReminderDue(Defaults, n, 2, new DateTime(2027, 1, 12, 9, 59, 0)));
        Assert.True(CleaningRules.ReminderDue(Defaults, n, 2, new DateTime(2027, 1, 12, 10, 0, 0)));
        Assert.True(CleaningRules.ReminderDue(Defaults, n, 2, new DateTime(2027, 1, 13, 23, 0, 0)));
        Assert.False(CleaningRules.ReminderDue(Defaults, n, 2, new DateTime(2027, 1, 14, 0, 0, 0)));
        var at = new DateTime(2027, 1, 12, 12, 0, 0);
        Assert.False(CleaningRules.ReminderDue(Defaults, new ArrivalNotice { Year = 2027, Status = ArrivalStatus.Coming, CleaningOrdered = true }, 2, at));
        Assert.False(CleaningRules.ReminderDue(Defaults, new ArrivalNotice { Year = 2027, Status = ArrivalStatus.Coming, CleaningReminderSentAtUtc = DateTime.UtcNow }, 2, at));
        Assert.False(CleaningRules.ReminderDue(Defaults, new ArrivalNotice { Year = 2027, Status = ArrivalStatus.NotComing }, 2, at));
        Assert.False(CleaningRules.ReminderDue(Defaults with { CleaningReminderEnabled = false }, n, 2, at));
        Assert.Contains((2027, 2), CleaningRules.CandidateWeeks(new DateOnly(2027, 1, 12)));
    }

    [Fact]
    public async Task Member_orders_cleaning_on_the_arrival_form_until_the_deadline()
    {
        using var t = new TestDb();
        int id;
        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            var w = new ShareWeek { ShareId = 101, House = 7, WeekNumber = 2 };
            db.ShareWeeks.Add(w);
            await db.SaveChangesAsync();
            id = w.Id;
        }
        var svc = new ArrivalService();
        ArrivalDetails Form(bool cleaning) => new("Anna", "anna@example.com", "070", 2, null, false, 0, 0, null, cleaning);
        var today = new DateOnly(2027, 1, 10);
        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
        {
            await svc.RegisterArrivalAsync(m, id, 2027, Form(true), "Anna A", today, cleaning: (Defaults, new DateTime(2027, 1, 13, 22, 0, 0)));
            // After Wednesday 23:59 the member can't cancel (or order) any more…
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.RegisterArrivalAsync(m, id, 2027, Form(false), "Anna A", today, cleaning: (Defaults, new DateTime(2027, 1, 14, 8, 0, 0))));
            Assert.Contains("onsdag 2027-01-13 kl. 23:59", ex.Message);
            // …but can still change the rest of the form.
            await svc.RegisterArrivalAsync(m, id, 2027, Form(true), "Anna A", today, cleaning: (Defaults, new DateTime(2027, 1, 14, 8, 0, 0)));
        }

        await using (var db = await t.Factory.CreateAsync(DataScope.Staff))
        {
            var row = Assert.Single(await CleaningService.GetWeekAsync(db, 2027, 2));
            Assert.True(row.Notice.CleaningOrdered);
            Assert.Equal(7, row.House);
            // Staff can cancel after the deadline.
            await CleaningService.SetAsync(db, row.Notice.Id, false);
            Assert.False((await db.ArrivalNotices.AsNoTracking().SingleAsync()).CleaningOrdered);
        }

        await using (var m = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId)))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CleaningService.GetWeekAsync(m, 2027, 2));
    }

    [Fact]
    public async Task Cleaning_and_link_settings_save()
    {
        using var t = new TestDb();
        var settings = new SystemSettings(t.Raw, new SettingsValues());
        var s = await settings.GetAsync();
        Assert.Equal((2, new TimeOnly(23, 59), true, null), (s.CleaningDeadlineDaysBefore, s.CleaningDeadlineTime, s.CleaningReminderEnabled, s.LinkHost));
        Assert.Empty(await settings.SaveAsync(s with
        {
            CleaningPrice = 900, CleaningDeadlineDaysBefore = 3, CleaningDeadlineTime = new(20, 0),
            CleaningReminderEnabled = false, CleaningReminderTime = new(8, 15), LinkHost = "https://App.Staging.Fjallsatern.se/",
        }, "admin"));
        var r = await new SystemSettings(t.Raw, new SettingsValues()).GetAsync();
        Assert.Equal((900, 3, new TimeOnly(20, 0), false, new TimeOnly(8, 15), "app.staging.fjallsatern.se"),
            (r.CleaningPrice, r.CleaningDeadlineDaysBefore, r.CleaningDeadlineTime, r.CleaningReminderEnabled, r.CleaningReminderTime, r.LinkHost));

        var errors = await settings.SaveAsync(r with { CleaningDeadlineDaysBefore = 6, LinkHost = "https://x.se/sökväg" }, "admin");
        Assert.Equal(2, errors.Count);
    }

    [Theory]
    [InlineData("app.fjallsatern.se", "app.fjallsatern.se")]
    [InlineData(" https://app.fjallsatern.se/ ", "app.fjallsatern.se")]
    [InlineData("http://localhost.test:8080", "localhost.test:8080")]
    [InlineData("inte en adress", null)]
    [InlineData("https://a.se/path", null)]
    [InlineData("localhost", null)]
    public void Link_host_is_normalised(string input, string? expected) =>
        Assert.Equal(expected, SystemSettings.NormalizeHost(input));

    [Fact]
    public void Subject_carries_the_association_name()
    {
        var s = new SettingsValues { AssociationName = "Brf Fjällsätern" };
        Assert.Equal("Brf Fjällsätern: Återställ ditt lösenord", EmailLayout.Subject(s, "Återställ ditt lösenord"));
        Assert.Equal("Inbjudan till Brf Fjällsätern", EmailLayout.Subject(s, "Inbjudan till Brf Fjällsätern"));
    }
}

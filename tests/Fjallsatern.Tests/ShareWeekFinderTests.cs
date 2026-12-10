using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class ShareWeekFinderTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // ISO week 50

    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    [Theory]
    [InlineData("560315-2408", 70)]
    [InlineData("19560315-2408", 70)]
    [InlineData("900101-1239", 36)]
    [InlineData("201211-1234", 5)]       // born 2020, turns 6 tomorrow
    [InlineData("261211-1234", 99)]      // a 10-digit date after today belongs to the previous century
    [InlineData("200101+1234", 106)]     // '+' means 100 years or older
    [InlineData("900161-1239", 36)]      // samordningsnummer, day + 60
    public void Age_from_personnummer(string pn, int age) => Assert.Equal(age, PersonalNumberInfo.Age(pn, Today));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("556012-3456")] // organisationsnummer
    [InlineData("12345")]
    public void No_age_when_not_a_personnummer(string? pn) => Assert.Null(PersonalNumberInfo.Age(pn, Today));

    [Fact]
    public void Gender_from_second_last_digit()
    {
        Assert.Equal(Gender.Female, PersonalNumberInfo.GenderOf("560315-2408"));
        Assert.Equal(Gender.Male, PersonalNumberInfo.GenderOf("19900101-1239"));
        Assert.Equal(Gender.Unknown, PersonalNumberInfo.GenderOf(null));
    }

    [Fact]
    public void Past_and_next_years_skip_missing_week_53()
    {
        Assert.Equal([2026, 2025], ShareWeekFinder.PastYearsFor(10, Today, 2)); // week 10 of 2026 has ended
        Assert.Equal([2025, 2024], ShareWeekFinder.PastYearsFor(50, Today, 2)); // week 50 of 2026 hasn't ended
        Assert.Equal(2026, ShareWeekFinder.NextYearFor(50, Today));
        Assert.Equal(2027, ShareWeekFinder.NextYearFor(10, Today));
        Assert.Equal(2026, ShareWeekFinder.NextYearFor(53, Today)); // 2026 has 53 weeks
        Assert.Equal([2020, 2015], ShareWeekFinder.PastYearsFor(53, Today, 2));
    }

    /// <summary>Anna (70, woman) has week 10 in house 1; Bertil (36, man) has week 20 in house 1.</summary>
    private static async Task<(int Anna10, int Bertil20)> SeedAsync(TestDb t)
    {
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        db.Weeks.AddRange(new Week { Number = 10, ValuePoints = 10 }, new Week { Number = 20, ValuePoints = 10 });
        var a = new ShareWeek { ShareId = 101, House = 1, WeekNumber = 10 };
        var b = new ShareWeek { ShareId = 102, House = 1, WeekNumber = 20 };
        db.ShareWeeks.AddRange(a, b);
        (await db.Members.SingleAsync(m => m.Id == t.AnnaId)).PersonalNumberEncrypted = Protector.Encrypt("560315-2408");
        (await db.Members.SingleAsync(m => m.Id == t.BertilId)).PersonalNumberEncrypted = Protector.Encrypt("900101-1239");
        await db.SaveChangesAsync();

        void Notice(ShareWeek w, int year, ArrivalStatus s) => db.ArrivalNotices.Add(new ArrivalNotice
            { ShareWeekId = w.Id, ShareId = w.ShareId, Year = year, Status = s, UpdatedAtUtc = DateTime.UtcNow });
        Notice(a, 2025, ArrivalStatus.NotComing);
        Notice(a, 2026, ArrivalStatus.NotComing);
        Notice(a, 2027, ArrivalStatus.NotComing);
        Notice(b, 2026, ArrivalStatus.Coming);
        await db.SaveChangesAsync();
        return (a.Id, b.Id);
    }

    private static async Task<List<FinderRow>> Search(TestDb t, ShareWeekFilter f)
    {
        await using var db = await t.Factory.CreateAsync(DataScope.Staff);
        return await ShareWeekFinder.SearchAsync(db, f, Protector, Today);
    }

    [Fact]
    public async Task Filters_on_age_range_and_gender()
    {
        using var t = new TestDb();
        var (anna10, bertil20) = await SeedAsync(t);

        var all = await Search(t, new ShareWeekFilter());
        Assert.Equal([anna10, bertil20], all.Select(r => r.ShareWeekId));
        Assert.Equal(70, all[0].MainAge);
        Assert.Equal("Kvinna", all[0].MainGender);

        Assert.Equal([anna10], (await Search(t, new ShareWeekFilter(MinAge: 65))).Select(r => r.ShareWeekId));
        Assert.Equal([bertil20], (await Search(t, new ShareWeekFilter(MinAge: 30, MaxAge: 40))).Select(r => r.ShareWeekId));
        Assert.Equal([bertil20], (await Search(t, new ShareWeekFilter(Gender: Gender.Male))).Select(r => r.ShareWeekId));
        Assert.Empty(await Search(t, new ShareWeekFilter(MinAge: 30, MaxAge: 40, Gender: Gender.Female)));
    }

    [Fact]
    public async Task Finds_unused_weeks_from_arrival_answers()
    {
        using var t = new TestDb();
        var (anna10, bertil20) = await SeedAsync(t);

        var all = await Search(t, new ShareWeekFilter(Years: 3));
        // Answers started 2025, so of the last three years only 2026 and 2025 count.
        var anna = all.Single(r => r.ShareWeekId == anna10);
        Assert.Equal((2, 0, 2, 0), (anna.CountedTimes, anna.Coming, anna.NotComing, anna.NotAnswered));
        Assert.Equal((2027, ArrivalStatus.NotComing), (anna.NextYear, anna.NextStatus));
        var bertil = all.Single(r => r.ShareWeekId == bertil20);
        Assert.Equal((2, 1, 0, 1), (bertil.CountedTimes, bertil.Coming, bertil.NotComing, bertil.NotAnswered));
        Assert.Equal(2026, bertil.LastComingYear);
        Assert.Equal((2027, ArrivalStatus.NotAnswered), (bertil.NextYear, bertil.NextStatus));

        Assert.Equal([anna10], (await Search(t, new ShareWeekFilter(Usage: UsageFilter.Unused))).Select(r => r.ShareWeekId));
        Assert.Equal([anna10], (await Search(t, new ShareWeekFilter(Usage: UsageFilter.NotComingNext))).Select(r => r.ShareWeekId));
        Assert.Equal([bertil20], (await Search(t, new ShareWeekFilter(Usage: UsageFilter.NotAnsweredNext))).Select(r => r.ShareWeekId));

        // Only last year: Bertil's 2026 Kommer counts, and with "ej svarat" as unused it still isn't unused.
        Assert.Equal([anna10], (await Search(t, new ShareWeekFilter(Usage: UsageFilter.Unused, Years: 1))).Select(r => r.ShareWeekId));
        // Combined with age: nobody under 50 leaves weeks unused.
        Assert.Empty(await Search(t, new ShareWeekFilter(MaxAge: 50, Usage: UsageFilter.Unused)));
    }

    [Fact]
    public async Task Members_cannot_search()
    {
        using var t = new TestDb();
        await using var db = await t.Factory.CreateAsync(DataScope.ForMember(t.AnnaId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ShareWeekFinder.SearchAsync(db, new(), Protector, Today));
    }

    [Fact]
    public async Task Excel_has_age_but_no_personnummer()
    {
        using var t = new TestDb();
        await SeedAsync(t);
        var bytes = ShareWeekFinder.ToExcel(await Search(t, new ShareWeekFilter()));
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet(1);
        Assert.Equal("Ålder", ws.Cell(1, 13).GetString());
        Assert.Equal(70, ws.Cell(2, 13).GetValue<int>());
        Assert.DoesNotContain(ws.CellsUsed(), c => c.GetString().Contains("2408"));
    }
}

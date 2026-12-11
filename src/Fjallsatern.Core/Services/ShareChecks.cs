using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>What a share check found.</summary>
public enum ShareIssueKind
{
    /// <summary>The shares of a cabin do not add up to 100 % of it.</summary>
    CabinTotal,
    /// <summary>A cabin-week belongs to two or more shares.</summary>
    WeekTwice,
    /// <summary>A cabin-week belongs to no share.</summary>
    WeekMissing,
    /// <summary>A share has no weeks, or its week count, cabin or Sök code does not match its weeks.</summary>
    ShareWeeks,
    /// <summary>The stored percent differs from the week points / the cabin's points.</summary>
    PercentDiffers,
    /// <summary>No owner, no or several main owners, or the owner count does not match the owner rows.</summary>
    Owners,
    /// <summary>A main owner or co-owner has no personnummer (needed for KU55 and the bostadsrättsregister).</summary>
    PersonalNumber,
}

public sealed record ShareIssue(ShareIssueKind Kind, int? House, int? ShareId, string? SearchCode, string Text);

/// <summary>
/// Checks of the share register. In Brf Fjällsätern each cabin is one bostadsrätt and each share
/// (stuga + veckor) is a part of it (stadgarna § 2, § 22). A share's part is its weeks' value points
/// divided by the points of all the cabin's weeks (895 in Access), so every cabin should add up to 100 %.
/// </summary>
public static class ShareChecks
{
    /// <summary>Weeks a cabin is shared over. Access has weeks 1-52; week 53 is not a share-week.</summary>
    public const int WeeksPerYear = 52;

    /// <summary>Allowed difference in percent; Access stores the percent with three decimals.</summary>
    public const decimal Tolerance = 0.01m;

    public static string KindText(ShareIssueKind k) => k switch
    {
        ShareIssueKind.CabinTotal => "Stugan summerar inte till 100 %",
        ShareIssueKind.WeekTwice => "Vecka i flera andelar",
        ShareIssueKind.WeekMissing => "Vecka utan andel",
        ShareIssueKind.ShareWeeks => "Andelens veckor stämmer inte",
        ShareIssueKind.PercentDiffers => "Andelsprocent stämmer inte med veckopoängen",
        ShareIssueKind.Owners => "Ägare",
        ShareIssueKind.PersonalNumber => "Personnummer saknas",
        _ => k.ToString(),
    };

    /// <summary>The Sök code Access builds: cabin and up to four weeks, two digits each, padded with zeros.</summary>
    public static string ExpectedSearchCode(int house, IEnumerable<int> weeks) =>
        (house.ToString("00") + string.Concat(weeks.Take(4).Select(w => w.ToString("00")))).PadRight(10, '0');

    /// <summary>A share's part of its cabin as an exact fraction of value points, e.g. "30/895".</summary>
    public static string FractionText(decimal points, decimal cabinPoints) =>
        cabinPoints <= 0 ? "" : $"{points:0.##}/{cabinPoints:0.##}";

    public static async Task<List<ShareIssue>> RunAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can check shares.");

        var points = await db.Weeks.AsNoTracking().ToDictionaryAsync(w => w.Number, w => w.ValuePoints, ct);
        var cabinPoints = points.Where(p => p.Key is >= 1 and <= WeeksPerYear).Sum(p => p.Value);
        var shares = await db.Shares.AsNoTracking()
            .Select(s => new
            {
                s.Id, s.House, s.SearchCode, s.SharePercent, s.WeekCount,
                Weeks = s.Weeks.Select(w => new { w.House, w.WeekNumber }).ToList(),
            })
            .ToListAsync(ct);
        var owners = await db.Ownerships.AsNoTracking()
            .Where(o => o.ShareId != null)
            .Select(o => new
            {
                ShareId = o.ShareId!.Value, o.Category, o.OwnerCount, o.MemberId,
                Name = o.Member!.FirstName + " " + o.Member.LastName, o.Member.MemberCode,
                HasPn = o.Member.PersonalNumberEncrypted != null && o.Member.PersonalNumberEncrypted != "",
            })
            .ToListAsync(ct);

        var issues = new List<ShareIssue>();

        foreach (var cabin in shares.GroupBy(s => s.House).OrderBy(g => g.Key))
        {
            var sum = cabin.Sum(s => s.SharePercent);
            if (Math.Abs(sum - 100m) > Tolerance)
                issues.Add(new(ShareIssueKind.CabinTotal, cabin.Key, null, null,
                    $"Stuga {cabin.Key}: andelarna summerar till {sum:0.###} %."));
        }

        var byWeek = shares.SelectMany(s => s.Weeks.Select(w => (w.House, w.WeekNumber, s.Id, s.SearchCode)))
            .GroupBy(x => (x.House, x.WeekNumber)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var house in shares.Select(s => s.House).Distinct().Order())
        {
            for (var week = 1; week <= WeeksPerYear; week++)
            {
                if (!byWeek.TryGetValue((house, week), out var on))
                    issues.Add(new(ShareIssueKind.WeekMissing, house, null, null, $"Stuga {house} vecka {week} hör inte till någon andel."));
                else if (on.Count > 1)
                    issues.Add(new(ShareIssueKind.WeekTwice, house, on[0].Id, on[0].SearchCode,
                        $"Stuga {house} vecka {week} finns i andelarna {string.Join(", ", on.Select(x => x.SearchCode))}."));
            }
        }

        var ownersByShare = owners.ToLookup(o => o.ShareId);
        foreach (var s in shares.OrderBy(s => s.House).ThenBy(s => s.SearchCode))
        {
            var weeks = s.Weeks.Select(w => w.WeekNumber).ToList();
            var problems = new List<string>();
            if (weeks.Count == 0) problems.Add("har inga veckor i veckolistan");
            else
            {
                if (s.WeekCount != weeks.Count) problems.Add($"antal veckor är {s.WeekCount} men veckolistan har {weeks.Count}");
                var otherHouses = s.Weeks.Where(w => w.House != s.House).Select(w => w.House).Distinct().ToList();
                if (otherHouses.Count > 0) problems.Add($"står på stuga {s.House} men veckorna ligger i stuga {string.Join(", ", otherHouses)}");
                var code = ExpectedSearchCode(s.Weeks[0].House, weeks.Order());
                if (otherHouses.Count == 0 && code != s.SearchCode && ExpectedSearchCode(s.House, weeks) != s.SearchCode)
                    problems.Add($"koden borde vara {code} enligt veckolistan (veckor {string.Join(", ", weeks.Order())})");
            }
            if (problems.Count > 0)
                issues.Add(new(ShareIssueKind.ShareWeeks, s.House, s.Id, s.SearchCode, $"Andel {s.SearchCode} {string.Join("; ", problems)}."));

            if (cabinPoints > 0 && weeks.Count > 0)
            {
                var p = weeks.Sum(w => points.GetValueOrDefault(w));
                var computed = p / cabinPoints * 100m;
                if (Math.Abs(computed - s.SharePercent) > Tolerance)
                    issues.Add(new(ShareIssueKind.PercentDiffers, s.House, s.Id, s.SearchCode,
                        $"Andel {s.SearchCode}: {s.SharePercent:0.###} % lagrat, {computed:0.###} % enligt veckopoängen ({FractionText(p, cabinPoints)})."));
            }

            var os = ownersByShare[s.Id].ToList();
            var people = os.Where(o => o.Category is OwnerCategory.Invoiced or OwnerCategory.CoOwner).ToList();
            var mains = os.Count(o => o.Category == OwnerCategory.Invoiced);
            if (os.Count == 0)
                issues.Add(new(ShareIssueKind.Owners, s.House, s.Id, s.SearchCode, $"Andel {s.SearchCode} har ingen ägare."));
            else if (people.Count > 0 && mains != 1)
                issues.Add(new(ShareIssueKind.Owners, s.House, s.Id, s.SearchCode,
                    $"Andel {s.SearchCode} har {mains} huvudägare och {people.Count - mains} medägare."));
            else if (people.Count > 0 && people.Any(o => o.OwnerCount is int n && n != people.Count))
                issues.Add(new(ShareIssueKind.Owners, s.House, s.Id, s.SearchCode,
                    $"Andel {s.SearchCode}: \"antal ägare\" är {string.Join("/", people.Select(o => o.OwnerCount).Distinct())} men {people.Count} ägare är registrerade."));

            foreach (var o in people.Where(o => !o.HasPn))
                issues.Add(new(ShareIssueKind.PersonalNumber, s.House, s.Id, s.SearchCode,
                    $"{o.Name} ({o.MemberCode}), {(o.Category == OwnerCategory.Invoiced ? "huvudägare" : "medägare")} i andel {s.SearchCode}, saknar personnummer."));
        }

        return issues;
    }
}

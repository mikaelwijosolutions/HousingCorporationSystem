using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

public enum MatchOutcome { Found, NotFound, Ambiguous, InvalidPersonalNumber }

public sealed record MemberMatch(MatchOutcome Outcome, int? MemberId = null);

/// <summary>Finds the active member that a verified personnummer (from BankID) belongs to.</summary>
public class MemberMatcher(IFieldProtector protector)
{
    public async Task<MemberMatch> FindAsync(AppDbContext db, string? personalNumber, CancellationToken ct = default)
    {
        var lookup = protector.PersonalNumberLookup(personalNumber);
        if (lookup is null) return new(MatchOutcome.InvalidPersonalNumber);

        // The caller is not signed in yet, so this one query has to bypass the member filter.
        // It only returns ids, and only for an exact keyed-hash match.
        var ids = await db.Members.IgnoreQueryFilters()
            .Where(m => m.PersonalNumberLookup == lookup && m.Status == MemberStatus.Active)
            .Select(m => m.Id)
            .Take(2)
            .ToListAsync(ct);

        return ids.Count switch
        {
            0 => new(MatchOutcome.NotFound),
            1 => new(MatchOutcome.Found, ids[0]),
            _ => new(MatchOutcome.Ambiguous),
        };
    }
}

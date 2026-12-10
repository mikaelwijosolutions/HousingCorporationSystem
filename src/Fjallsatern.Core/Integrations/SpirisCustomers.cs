using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Integrations;

/// <summary>A customer in Spiris: its unique id (GUID), customer number and personnummer/organisationsnummer.</summary>
public sealed record SpirisCustomer(string Id, string? CustomerNumber, string? CorporateIdentityNumber, string Name, bool IsActive);

public enum SpirisMatchKind { CustomerNumber, PersonalNumber }

/// <summary>Result of linking members to Spiris customers.</summary>
public sealed class SpirisLinkResult
{
    public int ByCustomerNumber { get; set; }
    public int ByPersonalNumber { get; set; }
    public int AlreadyLinked { get; set; }
    /// <summary>Linked members whose customer number in Spiris had changed and was updated.</summary>
    public int NumbersUpdated { get; set; }
    public int Customers { get; set; }
    public List<string> Unmatched { get; } = [];
    public List<string> Ambiguous { get; } = [];
    /// <summary>Members linked to a customer id that Spiris no longer has.</summary>
    public List<string> LinkMissing { get; } = [];
}

/// <summary>
/// Links members to customers in Spiris and stores the customer's unique id on the member.
/// A member is matched first on customer number = Ägar-id, then on personnummer = the customer's
/// person-/organisationsnummer. Only a single, unambiguous hit is linked; existing links are never changed.
/// </summary>
public static class SpirisCustomers
{
    public sealed record MemberKey(int Id, string MemberCode, string? PersonalNumber, string? LinkedCustomerId);
    public sealed record Match(int MemberId, SpirisCustomer Customer, SpirisMatchKind Kind);

    public sealed record MatchOutcome(List<Match> Matches, List<int> Unmatched, List<int> Ambiguous, List<int> AlreadyLinked, List<int> LinkMissing);

    /// <summary>The pure matching step, separate from the database for testing.</summary>
    public static MatchOutcome FindMatches(IReadOnlyList<MemberKey> members, IReadOnlyList<SpirisCustomer> customers)
    {
        var byId = customers.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var taken = members.Where(m => m.LinkedCustomerId != null).Select(m => m.LinkedCustomerId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byNumber = customers.Where(c => !string.IsNullOrWhiteSpace(c.CustomerNumber))
            .ToLookup(c => c.CustomerNumber!.Trim(), StringComparer.OrdinalIgnoreCase);
        var byPnr = customers.Select(c => (c, pnr: PersonalNumber.Normalise(c.CorporateIdentityNumber)))
            .Where(x => x.pnr != null).ToLookup(x => x.pnr!, x => x.c);

        var outcome = new MatchOutcome([], [], [], [], []);
        foreach (var m in members)
        {
            if (m.LinkedCustomerId != null)
            {
                (byId.ContainsKey(m.LinkedCustomerId) ? outcome.AlreadyLinked : outcome.LinkMissing).Add(m.Id);
                continue;
            }
            var hit = Pick(byNumber[m.MemberCode.Trim()], taken);
            var kind = SpirisMatchKind.CustomerNumber;
            if (hit is null && PersonalNumber.Normalise(m.PersonalNumber) is { } pnr)
            {
                hit = Pick(byPnr[pnr], taken);
                kind = SpirisMatchKind.PersonalNumber;
            }
            switch (hit)
            {
                case null: outcome.Unmatched.Add(m.Id); break;
                case { Count: 1 }: outcome.Matches.Add(new(m.Id, hit[0], kind)); break;
                default: outcome.Ambiguous.Add(m.Id); break;
            }
        }

        // One customer must not end up on two members: then neither is linked.
        foreach (var dup in outcome.Matches.GroupBy(x => x.Customer.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
            foreach (var x in dup)
            {
                outcome.Matches.Remove(x);
                outcome.Ambiguous.Add(x.MemberId);
            }
        return outcome;
    }

    /// <summary>Null when there is no candidate; otherwise the candidates, narrowed to active ones if that settles it.</summary>
    private static List<SpirisCustomer>? Pick(IEnumerable<SpirisCustomer> candidates, HashSet<string> taken)
    {
        var list = candidates.Where(c => !taken.Contains(c.Id)).DistinctBy(c => c.Id).ToList();
        if (list.Count == 0) return null;
        if (list.Count > 1 && list.Count(c => c.IsActive) == 1) return [list.Single(c => c.IsActive)];
        return list;
    }

    /// <summary>Links every active member that has no link yet, and refreshes the customer number of linked ones.</summary>
    public static async Task<SpirisLinkResult> LinkAllAsync(AppDbContext db, IReadOnlyList<SpirisCustomer> customers,
                                                            IFieldProtector protector, CancellationToken ct = default)
    {
        var members = await db.Members.Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
        var keys = members.Select(m => new MemberKey(m.Id, m.MemberCode,
                                                     m.SpirisCustomerId == null ? protector.Decrypt(m.PersonalNumberEncrypted) : null,
                                                     m.SpirisCustomerId)).ToList();
        // Customers already linked to former members are taken too.
        var formerLinks = await db.Members.Where(m => m.Status != MemberStatus.Active && m.SpirisCustomerId != null)
            .Select(m => new MemberKey(m.Id, m.MemberCode, null, m.SpirisCustomerId)).ToListAsync(ct);
        var outcome = FindMatches([.. keys, .. formerLinks], customers);
        var byId = members.ToDictionary(m => m.Id);
        var customerById = customers.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        string Label(int id) => byId.TryGetValue(id, out var m) ? $"{m.LastName} {m.FirstName} ({m.MemberCode})".Trim() : id.ToString();

        var result = new SpirisLinkResult { Customers = customers.Count };
        foreach (var x in outcome.Matches)
        {
            var m = byId[x.MemberId];
            m.SpirisCustomerId = x.Customer.Id;
            m.SpirisCustomerNumber = x.Customer.CustomerNumber;
            if (x.Kind == SpirisMatchKind.CustomerNumber) result.ByCustomerNumber++; else result.ByPersonalNumber++;
        }
        foreach (var id in outcome.AlreadyLinked.Where(byId.ContainsKey))
        {
            result.AlreadyLinked++;
            var m = byId[id];
            var number = customerById[m.SpirisCustomerId!].CustomerNumber;
            if (m.SpirisCustomerNumber != number) { m.SpirisCustomerNumber = number; result.NumbersUpdated++; }
        }
        result.Unmatched.AddRange(outcome.Unmatched.Select(Label).Order());
        result.Ambiguous.AddRange(outcome.Ambiguous.Select(Label).Order());
        result.LinkMissing.AddRange(outcome.LinkMissing.Where(byId.ContainsKey).Select(Label).Order());
        await db.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>
    /// Links one member by hand to the customer with this customer number (or customer id). Returns an error
    /// message, or null when linked.
    /// </summary>
    public static async Task<string?> LinkOneAsync(AppDbContext db, int memberId, string numberOrId,
                                                   IReadOnlyList<SpirisCustomer> customers, CancellationToken ct = default)
    {
        var key = numberOrId.Trim();
        var hits = customers.Where(c => string.Equals(c.CustomerNumber?.Trim(), key, StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(c.Id, key, StringComparison.OrdinalIgnoreCase)).DistinctBy(c => c.Id).ToList();
        if (hits.Count == 0) return $"Hittar ingen kund i Spiris med kundnummer {key}.";
        if (hits.Count > 1) return $"Flera kunder i Spiris har kundnummer {key}. Ange kund-ID i stället.";
        var c = hits[0];
        var other = await db.Members.Where(m => m.SpirisCustomerId == c.Id && m.Id != memberId)
            .Select(m => m.LastName + " " + m.FirstName + " (" + m.MemberCode + ")").FirstOrDefaultAsync(ct);
        if (other != null) return $"Kunden {c.CustomerNumber} är redan kopplad till {other}.";
        var member = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId, ct);
        if (member is null) return "Medlemmen finns inte.";
        member.SpirisCustomerId = c.Id;
        member.SpirisCustomerNumber = c.CustomerNumber;
        await db.SaveChangesAsync(ct);
        return null;
    }
}

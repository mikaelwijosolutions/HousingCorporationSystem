using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Integrations;

/// <summary>A customer in Spiris: its unique id (GUID), customer number, personnummer/organisationsnummer and e-mail.</summary>
public sealed record SpirisCustomer(string Id, string? CustomerNumber, string? CorporateIdentityNumber, string Name, bool IsActive,
                                    string? Email = null);

/// <summary>
/// What a proposed link rests on. Customer number and personnummer are sure; e-mail and name are only
/// suggestions that the administrator has to tick before they are linked.
/// </summary>
public enum SpirisMatchKind { CustomerNumber, PersonalNumber, Email, Name }

/// <summary>A proposed link, for the administrator to review before it is saved.</summary>
public sealed record SpirisLinkProposal(int MemberId, string MemberLabel, string CustomerId, string? CustomerNumber,
                                        string CustomerName, SpirisMatchKind Kind)
{
    public bool IsSure => Kind is SpirisMatchKind.CustomerNumber or SpirisMatchKind.PersonalNumber;
}

/// <summary>Proposed links between members and Spiris customers; nothing is saved yet.</summary>
public sealed class SpirisLinkPreview
{
    public int Customers { get; set; }
    public int AlreadyLinked { get; set; }
    public List<SpirisLinkProposal> Proposals { get; } = [];
    public List<string> Unmatched { get; } = [];
    public List<string> Ambiguous { get; } = [];
    /// <summary>Members linked to a customer id that Spiris no longer has.</summary>
    public List<string> LinkMissing { get; } = [];
}

/// <summary>Result of saving the links the administrator chose.</summary>
public sealed class SpirisLinkResult
{
    public int Linked { get; set; }
    /// <summary>Linked members whose customer number in Spiris had changed and was updated.</summary>
    public int NumbersUpdated { get; set; }
    /// <summary>Chosen links that could not be saved (taken meanwhile, customer gone…), with the reason.</summary>
    public List<string> Skipped { get; } = [];
}

/// <summary>
/// Links members to customers in Spiris and stores the customer's unique id on the member.
/// A member is matched first on customer number = Ägar-id, then on personnummer = the customer's
/// person-/organisationsnummer, then on e-mail and last on name. Only a single, unambiguous hit is proposed;
/// the administrator reviews the proposals and only the ticked ones are saved. Existing links are never changed.
/// </summary>
public static class SpirisCustomers
{
    public sealed record MemberKey(int Id, string MemberCode, string? PersonalNumber, string? LinkedCustomerId,
                                   string? Email = null, string? FirstName = null, string? LastName = null);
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
        var byEmail = customers.Where(c => !string.IsNullOrWhiteSpace(c.Email))
            .ToLookup(c => c.Email!.Trim(), StringComparer.OrdinalIgnoreCase);
        var byName = customers.Select(c => (c, name: NameKey(c.Name))).Where(x => x.name.Length > 0)
            .ToLookup(x => x.name, x => x.c);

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
            if (hit is null && !string.IsNullOrWhiteSpace(m.Email))
            {
                hit = Pick(byEmail[m.Email.Trim()], taken);
                kind = SpirisMatchKind.Email;
            }
            // Name needs both first and last name, in either order ("Anna Berg" or "Berg Anna").
            if (hit is null && !string.IsNullOrWhiteSpace(m.FirstName) && !string.IsNullOrWhiteSpace(m.LastName))
            {
                var firstLast = NameKey($"{m.FirstName} {m.LastName}");
                var lastFirst = NameKey($"{m.LastName} {m.FirstName}");
                hit = Pick(byName[firstLast].Concat(byName[lastFirst]), taken);
                kind = SpirisMatchKind.Name;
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

    /// <summary>Lower case, single spaces, so that names compare regardless of spacing and case.</summary>
    public static string NameKey(string? name) =>
        string.Join(' ', (name ?? "").ToLowerInvariant().Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Null when there is no candidate; otherwise the candidates, narrowed to active ones if that settles it.</summary>
    private static List<SpirisCustomer>? Pick(IEnumerable<SpirisCustomer> candidates, HashSet<string> taken)
    {
        var list = candidates.Where(c => !taken.Contains(c.Id)).DistinctBy(c => c.Id).ToList();
        if (list.Count == 0) return null;
        if (list.Count > 1 && list.Count(c => c.IsActive) == 1) return [list.Single(c => c.IsActive)];
        return list;
    }

    /// <summary>Proposes links for every active member without one. Saves nothing.</summary>
    public static async Task<SpirisLinkPreview> PreviewAsync(AppDbContext db, IReadOnlyList<SpirisCustomer> customers,
                                                             IFieldProtector protector, CancellationToken ct = default)
    {
        var members = await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
        var keys = members.Select(m => new MemberKey(m.Id, m.MemberCode,
                                                     m.SpirisCustomerId == null ? protector.Decrypt(m.PersonalNumberEncrypted) : null,
                                                     m.SpirisCustomerId, m.Email, m.FirstName, m.LastName)).ToList();
        // Customers already linked to former members are taken too.
        var formerLinks = await db.Members.Where(m => m.Status != MemberStatus.Active && m.SpirisCustomerId != null)
            .Select(m => new MemberKey(m.Id, m.MemberCode, null, m.SpirisCustomerId, null, null, null)).ToListAsync(ct);
        var outcome = FindMatches([.. keys, .. formerLinks], customers);
        var byId = members.ToDictionary(m => m.Id);

        var preview = new SpirisLinkPreview { Customers = customers.Count, AlreadyLinked = outcome.AlreadyLinked.Count(byId.ContainsKey) };
        preview.Proposals.AddRange(outcome.Matches
            .Select(x => new SpirisLinkProposal(x.MemberId, Label(byId[x.MemberId]), x.Customer.Id, x.Customer.CustomerNumber,
                                                x.Customer.Name, x.Kind))
            .OrderBy(p => p.Kind).ThenBy(p => p.MemberLabel));
        preview.Unmatched.AddRange(outcome.Unmatched.Where(byId.ContainsKey).Select(id => Label(byId[id])).Order());
        preview.Ambiguous.AddRange(outcome.Ambiguous.Where(byId.ContainsKey).Select(id => Label(byId[id])).Order());
        preview.LinkMissing.AddRange(outcome.LinkMissing.Where(byId.ContainsKey).Select(id => Label(byId[id])).Order());
        return preview;
    }

    private static string Label(Member m) => $"{m.LastName} {m.FirstName} ({m.MemberCode})".Trim();

    /// <summary>
    /// Saves the links the administrator chose, checking each again against the current register and customer list,
    /// and refreshes the customer number of members that were already linked.
    /// </summary>
    public static async Task<SpirisLinkResult> ApplyAsync(AppDbContext db, IReadOnlyList<SpirisCustomer> customers,
                                                          IReadOnlyCollection<(int MemberId, string CustomerId)> chosen,
                                                          CancellationToken ct = default)
    {
        var result = new SpirisLinkResult();
        var customerById = customers.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var taken = (await db.Members.Where(m => m.SpirisCustomerId != null).Select(m => m.SpirisCustomerId!).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = chosen.Select(c => c.MemberId).ToList();
        var members = await db.Members.Where(m => ids.Contains(m.Id) || m.SpirisCustomerId != null).ToListAsync(ct);
        var byId = members.ToDictionary(m => m.Id);

        foreach (var (memberId, customerId) in chosen.DistinctBy(c => c.MemberId))
        {
            if (!byId.TryGetValue(memberId, out var m)) { result.Skipped.Add($"Medlem {memberId} finns inte."); continue; }
            if (m.SpirisCustomerId != null) { result.Skipped.Add($"{Label(m)} är redan kopplad."); continue; }
            if (!customerById.TryGetValue(customerId, out var c)) { result.Skipped.Add($"{Label(m)}: kunden finns inte längre i Spiris."); continue; }
            if (!taken.Add(c.Id)) { result.Skipped.Add($"{Label(m)}: kund {c.CustomerNumber} är redan kopplad till en annan medlem."); continue; }
            m.SpirisCustomerId = c.Id;
            m.SpirisCustomerNumber = c.CustomerNumber;
            result.Linked++;
        }
        foreach (var m in members.Where(m => m.SpirisCustomerId != null && !ids.Contains(m.Id)))
        {
            if (customerById.TryGetValue(m.SpirisCustomerId!, out var c) && m.SpirisCustomerNumber != c.CustomerNumber)
            {
                m.SpirisCustomerNumber = c.CustomerNumber;
                result.NumbersUpdated++;
            }
        }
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

using Fjallsatern.Core.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    /// <summary>
    /// Set once by <see cref="ScopedDbContextFactory"/> right after creation. The filters below read
    /// these per context instance, so one member's context can never return another member's rows.
    /// </summary>
    public DataScope Scope { get; internal set; } = DataScope.None;

    /// <summary>
    /// The login using this context (e-mail or BankID name), written to the member change log. Null for the
    /// system itself: imports, BankID matching and the like.
    /// </summary>
    public string? Actor { get; set; }

    // Exposed as properties so EF parameterises them per instance in the query filters.
    private bool ScopeIsStaff => Scope.IsStaff;
    private int? ScopeMemberId => Scope.MemberId;

    public DbSet<Member> Members => Set<Member>();
    public DbSet<Share> Shares => Set<Share>();
    public DbSet<ShareWeek> ShareWeeks => Set<ShareWeek>();
    public DbSet<Week> Weeks => Set<Week>();
    public DbSet<Ownership> Ownerships => Set<Ownership>();
    public DbSet<OwnershipTransfer> OwnershipTransfers => Set<OwnershipTransfer>();
    public DbSet<ShareListing> ShareListings => Set<ShareListing>();
    public DbSet<ShareInterest> ShareInterests => Set<ShareInterest>();
    public DbSet<ShareEvent> ShareEvents => Set<ShareEvent>();
    public DbSet<FeeYear> FeeYears => Set<FeeYear>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<ArrivalNotice> ArrivalNotices => Set<ArrivalNotice>();
    public DbSet<CheckOutReport> CheckOutReports => Set<CheckOutReport>();
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<AppFile> AppFiles => Set<AppFile>();
    public DbSet<MemberChange> MemberChanges => Set<MemberChange>();
    public DbSet<MemberChangeRequest> MemberChangeRequests => Set<MemberChangeRequest>();
    public DbSet<CoOwnerChangeRequest> CoOwnerChangeRequests => Set<CoOwnerChangeRequest>();
    public DbSet<RentalOffer> RentalOffers => Set<RentalOffer>();
    public DbSet<RentalRequest> RentalRequests => Set<RentalRequest>();
    public DbSet<RentalRequestWeek> RentalRequestWeeks => Set<RentalRequestWeek>();
    public DbSet<AccessImportBaseline> AccessImportBaselines => Set<AccessImportBaseline>();
    public DbSet<AccessImportDecision> AccessImportDecisions => Set<AccessImportDecision>();

    private bool IsMySql => Database.ProviderName?.Contains("MySql", StringComparison.OrdinalIgnoreCase) == true;

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        // The MySQL provider writes DateOnly but cannot read it back; store it through DateTime as a DATE column.
        c.Properties<DateOnly>().HaveConversion<DateOnlyConverter>().HaveColumnType("date");
        c.Properties<DateOnly?>().HaveConversion<DateOnlyConverter>().HaveColumnType("date");
    }

    private sealed class DateOnlyConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateOnly, DateTime>(
        d => d.ToDateTime(TimeOnly.MinValue), dt => DateOnly.FromDateTime(dt));

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var audit = MemberAudit.Collect(this);
        var n = base.SaveChanges(acceptAllChangesOnSuccess);
        if (audit.AddCreated(this)) base.SaveChanges(acceptAllChangesOnSuccess);
        return n;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        var audit = MemberAudit.Collect(this);
        var n = await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
        // New members get their id on the first save, so their "created" row is written right after.
        if (audit.AddCreated(this)) await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
        return n;
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);


        b.Entity<ApplicationUser>(e =>
        {
            e.HasOne<Member>().WithMany().HasForeignKey(u => u.MemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(u => u.MemberId).IsUnique();
        });

        b.Entity<Member>(e =>
        {
            e.ToTable("Members");
            e.HasIndex(m => m.MemberCode).IsUnique();
            e.HasIndex(m => m.PersonalNumberLookup);
            e.Property(m => m.MemberCode).HasMaxLength(20);
            // Access codes differ only by accent or case in some rows (e.g. "rattj" / "rättj"):
            // compare them as binary in MySQL so they stay distinct.
            if (IsMySql) e.Property(m => m.MemberCode).UseCollation("utf8mb4_bin");
            e.Property(m => m.PersonalNumberLookup).HasMaxLength(64);
            e.Property(m => m.PersonalNumberEncrypted).HasMaxLength(200);
            e.Property(m => m.BankAccountEncrypted).HasMaxLength(300);
            e.Property(m => m.FirstName).HasMaxLength(60);
            e.Property(m => m.LastName).HasMaxLength(60);
            e.Property(m => m.CareOf).HasMaxLength(60);
            e.Property(m => m.StreetAddress).HasMaxLength(60);
            e.Property(m => m.PostalAddress).HasMaxLength(60);
            e.Property(m => m.Email).HasMaxLength(100);
            e.Property(m => m.Phone).HasMaxLength(30);
            e.Property(m => m.WorkPhone).HasMaxLength(30);
            e.Property(m => m.MobilePhone).HasMaxLength(30);
            e.Property(m => m.SpirisCustomerId).HasMaxLength(36);
            e.Property(m => m.SpirisCustomerNumber).HasMaxLength(30);
            e.HasIndex(m => m.SpirisCustomerId);
            e.Ignore(m => m.FullName);
            e.HasQueryFilter(m => ScopeIsStaff || m.Id == ScopeMemberId);
        });

        b.Entity<Share>(e =>
        {
            e.ToTable("Shares");
            e.Property(s => s.Id).ValueGeneratedNever();
            e.HasIndex(s => s.SearchCode).IsUnique();
            e.Property(s => s.SearchCode).HasMaxLength(20);
            if (IsMySql) e.Property(s => s.SearchCode).UseCollation("utf8mb4_bin");
            e.Property(s => s.SharePercent).HasPrecision(9, 4);
        });

        b.Entity<Week>(e =>
        {
            e.ToTable("Weeks");
            e.HasKey(w => w.Number);
            e.Property(w => w.Number).ValueGeneratedNever();
            e.Property(w => w.ValuePoints).HasPrecision(9, 2);
        });

        b.Entity<ShareWeek>(e =>
        {
            e.ToTable("ShareWeeks");
            e.HasOne(w => w.Share).WithMany(s => s.Weeks).HasForeignKey(w => w.ShareId);
            e.HasOne(w => w.Week).WithMany().HasForeignKey(w => w.WeekNumber);
            e.HasIndex(w => new { w.House, w.WeekNumber });
        });

        b.Entity<Ownership>(e =>
        {
            e.ToTable("Ownerships");
            e.HasOne(o => o.Member).WithMany(m => m.Ownerships).HasForeignKey(o => o.MemberId);
            e.HasOne(o => o.Share).WithMany(s => s.Ownerships).HasForeignKey(o => o.ShareId);
            e.Property(o => o.SearchCode).HasMaxLength(20);
            e.Property(o => o.Seller).HasMaxLength(60);
            e.Property(o => o.PledgeHolder).HasMaxLength(60);
            e.Property(o => o.Note).HasMaxLength(200);
            e.Property(o => o.PriceText).HasMaxLength(60);
            e.Property(o => o.Price).HasPrecision(12, 2);
            e.HasQueryFilter(o => ScopeIsStaff || o.MemberId == ScopeMemberId);
        });

        b.Entity<OwnershipTransfer>(e =>
        {
            // History only: no foreign keys, so it survives changes to members and shares.
            e.ToTable("OwnershipTransfers");
            e.HasIndex(t => t.ShareId);
            e.HasIndex(t => t.FromMemberId);
            e.HasIndex(t => t.ToMemberId);
            e.Property(t => t.SearchCode).HasMaxLength(20);
            e.Property(t => t.FromName).HasMaxLength(130);
            e.Property(t => t.ToName).HasMaxLength(130);
            e.Property(t => t.PriceText).HasMaxLength(60);
            e.Property(t => t.Price).HasPrecision(12, 2);
            e.Property(t => t.Note).HasMaxLength(200);
            e.Property(t => t.RecordedBy).HasMaxLength(256);
            e.Property(t => t.BoardApprovedBy).HasMaxLength(256);
            e.Property(t => t.FromConfirmedVia).HasMaxLength(20);
            e.Property(t => t.ToConfirmedVia).HasMaxLength(20);
            e.HasQueryFilter(t => ScopeIsStaff);
        });

        b.Entity<ShareListing>(e =>
        {
            e.ToTable("ShareListings");
            e.HasOne(l => l.Share).WithMany().HasForeignKey(l => l.ShareId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(l => l.Seller).WithMany().HasForeignKey(l => l.SellerMemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(l => new { l.Status, l.Kind });
            e.Property(l => l.PriceText).HasMaxLength(60);
            e.Property(l => l.Price).HasPrecision(12, 2);
            e.Property(l => l.Description).HasMaxLength(1000);
            // Every member may see what is for sale; who sells is only shown once an interest is accepted.
            e.HasQueryFilter(l => ScopeIsStaff || ScopeMemberId != null);
        });

        b.Entity<ShareInterest>(e =>
        {
            e.ToTable("ShareInterests");
            e.HasOne(i => i.Listing).WithMany(l => l.Interests).HasForeignKey(i => i.ListingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(i => i.Member).WithMany().HasForeignKey(i => i.MemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(i => i.OfferedShare).WithMany().HasForeignKey(i => i.OfferedShareId).OnDelete(DeleteBehavior.Restrict);
            e.Property(i => i.PriceText).HasMaxLength(60);
            e.Property(i => i.AgreedPriceText).HasMaxLength(60);
            e.Property(i => i.Message).HasMaxLength(1000);
            e.Property(i => i.BoardDecidedBy).HasMaxLength(256);
            e.Property(i => i.BoardDeclineReason).HasMaxLength(500);
            // The member who registered it and the owner of the listing.
            e.HasQueryFilter(i => ScopeIsStaff || i.MemberId == ScopeMemberId
                || Set<ShareListing>().Any(l => l.Id == i.ListingId && l.SellerMemberId == ScopeMemberId));
        });

        b.Entity<ShareEvent>(e =>
        {
            // Audit log: no foreign keys, so it survives later changes; staff only (the pages show it to administrators).
            e.ToTable("ShareEvents");
            e.HasIndex(x => new { x.ShareId, x.AtUtc });
            e.HasIndex(x => x.MemberId);
            e.Property(x => x.SearchCode).HasMaxLength(20);
            e.Property(x => x.Action).HasMaxLength(40);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.MemberName).HasMaxLength(130);
            e.Property(x => x.Actor).HasMaxLength(256);
            e.HasQueryFilter(x => ScopeIsStaff);
        });

        b.Entity<FeeYear>(e =>
        {
            e.ToTable("FeeYears");
            e.HasKey(f => f.Year);
            e.Property(f => f.Year).ValueGeneratedNever();
            foreach (var p in new[] { nameof(FeeYear.PricePerWeek), nameof(FeeYear.WealthBase),
                         nameof(FeeYear.ReminderFee1), nameof(FeeYear.ReminderFee2), nameof(FeeYear.ReminderFee3) })
                e.Property(p).HasPrecision(14, 2);
        });

        b.Entity<Invoice>(e =>
        {
            e.ToTable("Invoices");
            e.HasOne(i => i.Ownership).WithMany(o => o.Invoices).HasForeignKey(i => i.OwnershipId);
            e.HasOne(i => i.Member).WithMany().HasForeignKey(i => i.MemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(i => new { i.OwnershipId, i.Year }).IsUnique();
            e.Property(i => i.Amount).HasPrecision(12, 2);
            e.Ignore(i => i.IsPaid);
            e.HasQueryFilter(i => ScopeIsStaff || i.MemberId == ScopeMemberId);
        });

        b.Entity<Contact>(e =>
        {
            e.ToTable("Contacts");
            e.Property(c => c.Code).HasMaxLength(10);
            // Contacts are association-internal: staff only.
            e.HasQueryFilter(c => ScopeIsStaff);
        });

        b.Entity<ArrivalNotice>(e =>
        {
            e.ToTable("ArrivalNotices");
            e.HasOne(n => n.ShareWeek).WithMany().HasForeignKey(n => n.ShareWeekId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Share>().WithMany().HasForeignKey(n => n.ShareId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Member>().WithMany().HasForeignKey(n => n.UpdatedByMemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(n => new { n.ShareWeekId, n.Year }).IsUnique();
            e.HasIndex(n => new { n.Year, n.ShareId });
            e.Property(n => n.Note).HasMaxLength(1000);
            e.Property(n => n.UpdatedBy).HasMaxLength(120);
            e.Property(n => n.GuestName).HasMaxLength(120);
            e.Property(n => n.ContactEmail).HasMaxLength(100);
            e.Property(n => n.ContactPhone).HasMaxLength(30);
            e.Property(n => n.CarRegistration).HasMaxLength(40);
            e.Property(n => n.SeenBy).HasMaxLength(256);
            // A member sees the answers for shares they own (co-owners share one answer per week), and a renter
            // the answer for the week they rent that year.
            e.HasQueryFilter(n => ScopeIsStaff
                || Set<Ownership>().Any(o => o.ShareId == n.ShareId && o.MemberId == ScopeMemberId
                                             && o.Category != OwnerCategory.Excluded)
                || Set<RentalRequestWeek>().Any(r => r.ShareWeekId == n.ShareWeekId && r.Year == n.Year
                                                     && r.Status == RentalWeekStatus.Approved && r.MemberId == ScopeMemberId));
        });

        b.Entity<CheckOutReport>(e =>
        {
            e.ToTable("CheckOutReports");
            e.HasOne(r => r.ShareWeek).WithMany().HasForeignKey(r => r.ShareWeekId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Share>().WithMany().HasForeignKey(r => r.ShareId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Member>().WithMany().HasForeignKey(r => r.SubmittedByMemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(r => new { r.ShareWeekId, r.Year }).IsUnique();
            e.HasIndex(r => new { r.Year, r.ShareId });
            e.Property(r => r.Message).HasMaxLength(1000);
            e.Property(r => r.GuestName).HasMaxLength(120);
            e.Property(r => r.ContactEmail).HasMaxLength(100);
            e.Property(r => r.ContactPhone).HasMaxLength(30);
            e.Property(r => r.SubmittedBy).HasMaxLength(120);
            // Same rule as arrival answers: a member sees reports for shares they own, a renter for the rented week.
            e.HasQueryFilter(r => ScopeIsStaff
                || Set<Ownership>().Any(o => o.ShareId == r.ShareId && o.MemberId == ScopeMemberId
                                             && o.Category != OwnerCategory.Excluded)
                || Set<RentalRequestWeek>().Any(b => b.ShareWeekId == r.ShareWeekId && b.Year == r.Year
                                                     && b.Status == RentalWeekStatus.Approved && b.MemberId == ScopeMemberId));
        });

        b.Entity<RentalOffer>(e =>
        {
            e.ToTable("RentalOffers");
            e.HasOne(o => o.ShareWeek).WithMany().HasForeignKey(o => o.ShareWeekId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Share>().WithMany().HasForeignKey(o => o.ShareId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Member>().WithMany().HasForeignKey(o => o.OfferedByMemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(o => new { o.ShareWeekId, o.Year, o.Status });
            e.HasIndex(o => new { o.Status, o.Year });
            e.Property(o => o.OfferedBy).HasMaxLength(130);
            e.Property(o => o.Note).HasMaxLength(500);
            // The owners of the share see its offers; the public page reads them through RentalService only.
            e.HasQueryFilter(o => ScopeIsStaff
                || Set<Ownership>().Any(w => w.ShareId == o.ShareId && w.MemberId == ScopeMemberId
                                             && w.Category != OwnerCategory.Excluded));
        });

        b.Entity<RentalRequest>(e =>
        {
            e.ToTable("RentalRequests");
            e.HasOne(r => r.Member).WithMany().HasForeignKey(r => r.MemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.Status, r.CreatedAtUtc });
            e.HasIndex(r => r.MemberId);
            e.Property(r => r.Remark).HasMaxLength(500);
            e.Property(r => r.FirstName).HasMaxLength(60);
            e.Property(r => r.LastName).HasMaxLength(60);
            e.Property(r => r.StreetAddress).HasMaxLength(60);
            e.Property(r => r.PostalAddress).HasMaxLength(60);
            e.Property(r => r.Email).HasMaxLength(100);
            e.Property(r => r.MobilePhone).HasMaxLength(30);
            e.Property(r => r.Phone).HasMaxLength(30);
            e.Property(r => r.Message).HasMaxLength(1000);
            e.Property(r => r.GdprVersion).HasMaxLength(20);
            e.Property(r => r.DecidedBy).HasMaxLength(256);
            e.Property(r => r.DecisionNote).HasMaxLength(1000);
            e.Property(r => r.Fee).HasPrecision(12, 2);
            e.Ignore(r => r.FullName);
            // The person sees their own requests; administrators see all.
            e.HasQueryFilter(r => ScopeIsStaff || r.MemberId == ScopeMemberId);
        });

        b.Entity<RentalRequestWeek>(e =>
        {
            e.ToTable("RentalRequestWeeks");
            e.HasOne(w => w.Request).WithMany(r => r.Weeks).HasForeignKey(w => w.RequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(w => w.ShareWeek).WithMany().HasForeignKey(w => w.ShareWeekId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(w => new { w.ShareWeekId, w.Year, w.Status });
            e.HasIndex(w => new { w.MemberId, w.Status });
            e.HasQueryFilter(w => ScopeIsStaff || w.MemberId == ScopeMemberId);
        });

        b.Entity<AppSetting>(e =>
        {
            // Not member data, so no query filter; only the settings page (administrators) changes it.
            e.ToTable("AppSettings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Value).HasMaxLength(2000);
            e.Property(x => x.UpdatedBy).HasMaxLength(256);
        });

        b.Entity<AppFile>(e =>
        {
            // Logo and tab icon; public (the login page shows the logo), changed only on the settings page.
            e.ToTable("AppFiles");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(40);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.Data).HasColumnType("longblob");
            e.Property(x => x.UpdatedBy).HasMaxLength(256);
        });

        b.Entity<MemberChangeRequest>(e =>
        {
            e.ToTable("MemberChangeRequests");
            e.HasOne(r => r.Member).WithMany().HasForeignKey(r => r.MemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.MemberId, r.Status });
            e.HasIndex(r => new { r.Status, r.RequestedAtUtc });
            e.Property(r => r.FirstName).HasMaxLength(60);
            e.Property(r => r.LastName).HasMaxLength(60);
            e.Property(r => r.StreetAddress).HasMaxLength(60);
            e.Property(r => r.PostalAddress).HasMaxLength(60);
            e.Property(r => r.Email).HasMaxLength(100);
            e.Property(r => r.Phone).HasMaxLength(30);
            e.Property(r => r.MobilePhone).HasMaxLength(30);
            e.Property(r => r.RequestedBy).HasMaxLength(130);
            e.Property(r => r.DecidedBy).HasMaxLength(256);
            e.Property(r => r.DecisionNote).HasMaxLength(500);
            // A member sees their own requests; administrators see all.
            e.HasQueryFilter(r => ScopeIsStaff || r.MemberId == ScopeMemberId);
        });

        b.Entity<CoOwnerChangeRequest>(e =>
        {
            e.ToTable("CoOwnerChangeRequests");
            e.HasOne(r => r.Share).WithMany().HasForeignKey(r => r.ShareId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(r => r.RequestedByMember).WithMany().HasForeignKey(r => r.RequestedByMemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.Status, r.RequestedAtUtc });
            e.HasIndex(r => new { r.ShareId, r.Status });
            e.Ignore(r => r.FullName);
            e.Property(r => r.FirstName).HasMaxLength(60);
            e.Property(r => r.LastName).HasMaxLength(60);
            e.Property(r => r.PersonalNumberEncrypted).HasMaxLength(200);
            e.Property(r => r.PersonalNumberLookup).HasMaxLength(64);
            e.Property(r => r.StreetAddress).HasMaxLength(60);
            e.Property(r => r.PostalAddress).HasMaxLength(60);
            e.Property(r => r.Email).HasMaxLength(100);
            e.Property(r => r.MobilePhone).HasMaxLength(30);
            e.Property(r => r.RequestedBy).HasMaxLength(130);
            e.Property(r => r.DecidedBy).HasMaxLength(256);
            e.Property(r => r.DecisionNote).HasMaxLength(500);
            // The huvudägare sees their own requests; administrators see all.
            e.HasQueryFilter(r => ScopeIsStaff || r.RequestedByMemberId == ScopeMemberId);
        });

        b.Entity<MemberChange>(e =>
        {
            // Audit log: no foreign keys, so it survives later changes; staff only.
            e.ToTable("MemberChanges");
            e.HasIndex(x => new { x.MemberId, x.AtUtc });
            e.Property(x => x.MemberName).HasMaxLength(130);
            e.Property(x => x.Field).HasMaxLength(60);
            e.Property(x => x.OldValue).HasMaxLength(300);
            e.Property(x => x.NewValue).HasMaxLength(300);
            e.Property(x => x.Actor).HasMaxLength(256);
            e.HasQueryFilter(x => ScopeIsStaff);
        });

        b.Entity<AccessImportBaseline>(e =>
        {
            // Hashes only, no personal data; staff only (the Access import page is Systemadmin-only).
            e.ToTable("AccessImportBaselines");
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Key).HasMaxLength(100);
            if (IsMySql) e.Property(x => x.Key).UseCollation("utf8mb4_bin");
            e.Property(x => x.Hash).HasMaxLength(64);
            e.HasIndex(x => new { x.Kind, x.Key }).IsUnique();
            e.HasQueryFilter(x => ScopeIsStaff);
        });

        b.Entity<AccessImportDecision>(e =>
        {
            e.ToTable("AccessImportDecisions");
            e.HasIndex(x => x.AtUtc);
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Details).HasMaxLength(2000);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.Actor).HasMaxLength(256);
            e.HasQueryFilter(x => ScopeIsStaff);
        });

        b.Entity<IntegrationConnection>(e =>
        {
            // Not member data, so no query filter; only pages behind the Integrate permission use it.
            e.ToTable("IntegrationConnections");
            e.HasIndex(c => c.Provider).IsUnique();
            e.Property(c => c.Provider).HasMaxLength(30);
            e.Property(c => c.ClientId).HasMaxLength(200);
            // Encrypted secret and tokens are longtext: JWT access tokens can be several KB.
            e.Property(c => c.AuthorizeUrl).HasMaxLength(500);
            e.Property(c => c.TokenUrl).HasMaxLength(500);
            e.Property(c => c.RevocationUrl).HasMaxLength(500);
            e.Property(c => c.Scopes).HasMaxLength(500);
            e.Property(c => c.AuthorizeExtraParameters).HasMaxLength(500);
            e.Property(c => c.ApiBaseUrl).HasMaxLength(500);
            e.Property(c => c.ConnectedBy).HasMaxLength(256);
            e.Property(c => c.AccountName).HasMaxLength(200);
            e.Property(c => c.UpdatedBy).HasMaxLength(256);
            e.Property(c => c.LastError).HasMaxLength(1000);
            e.Ignore(c => c.HasClientSecret);
            e.Ignore(c => c.IsConnected);
        });
    }
}

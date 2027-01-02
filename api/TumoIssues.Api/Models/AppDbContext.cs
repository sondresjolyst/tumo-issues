using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.Mcp;

namespace TumoIssues.Api.Models;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<User>(options), IAuthDbContext, IDataProtectionKeyContext
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    /// <summary>The Data Protection key ring, so the stored GitHub tokens can be read after a restart.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<Repository> Repositories => Set<Repository>();
    public DbSet<Issue> Issues => Set<Issue>();
    public DbSet<Comment> Comments => Set<Comment>();
    public DbSet<InboxEntry> InboxEntries => Set<InboxEntry>();
    public DbSet<PlanItem> PlanItems => Set<PlanItem>();
    public DbSet<BoardColumn> BoardColumns => Set<BoardColumn>();
    public DbSet<HiddenBot> HiddenBots => Set<HiddenBot>();
    public DbSet<SavedReply> SavedReplies => Set<SavedReply>();
    public DbSet<Rule> Rules => Set<Rule>();
    public DbSet<RuleRun> RuleRuns => Set<RuleRun>();
    public DbSet<PullRequestLink> PullRequestLinks => Set<PullRequestLink>();
    public DbSet<OwnerWrite> OwnerWrites => Set<OwnerWrite>();
    public DbSet<BulkRun> BulkRuns => Set<BulkRun>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<SyncState> SyncStates => Set<SyncState>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.AddAppKitRefreshTokens<User>();
        builder.UseAppKitMcp();
        builder.Entity<User>().HasIndex(u => u.GitHubId).IsUnique();

        builder.Entity<Repository>(e =>
        {
            e.Property(r => r.Id).ValueGeneratedNever();
            e.HasIndex(r => r.FullName);
        });

        builder.Entity<Issue>(e =>
        {
            e.Property(i => i.Id).ValueGeneratedNever();
            e.Property(i => i.State).HasConversion<string>();
            e.ComplexCollection(i => i.Labels, b => b.ToJson());
            e.HasOne<Repository>().WithMany().HasForeignKey(i => i.RepositoryId);
            e.HasIndex(i => new { i.RepositoryId, i.State, i.IsPullRequest });
            // Numbers are never reused in a repository, so they identify an issue or pull request across GitHub's two IDs for a pull request.
            e.HasIndex(i => new { i.RepositoryId, i.Number }).IsUnique();
            // Serves the first-time check of the inbox.
            e.HasIndex(i => new { i.RepositoryId, i.AuthorId, i.CreatedAt });
            // Serves the link rebuild on every start, which almost always finds nothing.
            e.HasIndex(i => new { i.LinksVersion, i.Id }).HasFilter("\"IsPullRequest\" AND \"DeletedAt\" IS NULL");
            e.HasIndex(i => i.Id, "IX_Issues_LinksBuiltFromEarlierBody")
                .HasFilter("\"IsPullRequest\" AND \"DeletedAt\" IS NULL AND \"LinksBuiltAt\" <> \"UpdatedAt\"");
        });

        builder.Entity<Comment>(e =>
        {
            e.Property(c => c.Id).ValueGeneratedNever();
            e.HasOne<Issue>().WithMany().HasForeignKey(c => c.IssueId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => new { c.IssueId, c.CreatedAt });
            e.HasIndex(c => new { c.AuthorId, c.CreatedAt });
        });

        builder.Entity<InboxEntry>(e =>
        {
            e.Property(i => i.Id).ValueGeneratedOnAdd();
            e.Property(i => i.Kind).HasConversion<string>();
            e.HasOne<Issue>().WithMany().HasForeignKey(i => i.IssueId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Comment>().WithMany().HasForeignKey(i => i.CommentId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(i => new { i.IssueId, i.CommentId }).IsUnique().AreNullsDistinct(false);
            e.HasIndex(i => new { i.TriagedAt, i.OccurredAt });
        });

        builder.Entity<BoardColumn>(e =>
        {
            // The seeded columns take IDs 1 to 4, so new ones start after them.
            e.Property(c => c.Id).HasIdentityOptions(startValue: 5);
            e.Property(c => c.Role).HasConversion<string>();
            // A unique index on lower("Name") is added in the migration's SQL.
            e.HasIndex(c => c.Role).IsUnique().HasFilter("\"Role\" <> 'None'");
            e.HasData(
                new BoardColumn { Id = 1, Name = "Inbox", Position = 0, Role = BoardColumnRole.Inbox },
                new BoardColumn { Id = 2, Name = "Next", Position = 1, Role = BoardColumnRole.None },
                new BoardColumn { Id = 3, Name = "Doing", Position = 2, Role = BoardColumnRole.None },
                new BoardColumn { Id = 4, Name = "Done", Position = 3, Role = BoardColumnRole.Done });
        });

        builder.Entity<PlanItem>(e =>
        {
            e.HasKey(p => p.IssueId);
            e.Property(p => p.Priority).HasConversion<string>();
            // Rank keys compare by byte, the way RankKeys builds them.
            e.Property(p => p.Rank).UseCollation("C");
            e.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            e.HasOne<Issue>().WithOne().HasForeignKey<PlanItem>(p => p.IssueId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<BoardColumn>().WithMany().HasForeignKey(p => p.ColumnId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<BoardColumn>().WithMany().HasForeignKey(p => p.PreviousColumnId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(p => new { p.ColumnId, p.Rank });
        });

        builder.Entity<HiddenBot>(e =>
        {
            e.HasKey(b => b.ActorId);
            e.Property(b => b.ActorId).ValueGeneratedNever();
        });

        // A unique index on lower("Title") is added in the migration's SQL.
        builder.Entity<SavedReply>();

        builder.Entity<Rule>(e =>
        {
            // The built-in rule takes ID 1, so new ones start after it.
            e.Property(r => r.Id).HasIdentityOptions(startValue: 2);
            e.Property(r => r.Trigger).HasConversion<string>();
            // The unique index on lower("Name") and the built-in rule are added in the migration's SQL, because
            // seeding does not take complex properties.
            e.ComplexProperty(r => r.Conditions, b =>
            {
                b.ToJson();
                b.Property(c => c.Author).HasConversion<string>();
            });
            e.ComplexCollection(r => r.Actions, b =>
            {
                b.ToJson();
                b.Property(a => a.Kind).HasConversion<string>();
            });
        });

        builder.Entity<RuleRun>(e =>
        {
            e.HasOne<Rule>().WithMany().HasForeignKey(r => r.RuleId).OnDelete(DeleteBehavior.Cascade);
            e.ComplexCollection(r => r.Steps, b =>
            {
                b.ToJson();
                b.Property(s => s.Kind).HasConversion<string>();
            });
            e.HasIndex(r => new { r.RuleId, r.EventKey }).IsUnique();
            e.HasIndex(r => new { r.RuleId, r.FiredAt });
        });

        builder.Entity<PullRequestLink>(e =>
        {
            e.HasKey(l => new { l.RepositoryId, l.PullRequestNumber, l.IssueNumber });
            e.HasOne<Repository>().WithMany().HasForeignKey(l => l.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(l => new { l.RepositoryId, l.IssueNumber });
        });

        builder.Entity<OwnerWrite>(e =>
        {
            e.Property(w => w.Kind).HasConversion<string>();
            e.Property(w => w.Status).HasConversion<string>();
            e.Property(w => w.Origin).HasConversion<string>();
            e.HasIndex(w => new { w.Status, w.NotBefore, w.Id });
            e.HasIndex(w => new { w.BulkRunId, w.Position });
            e.HasOne<BulkRun>().WithMany().HasForeignKey(w => w.BulkRunId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<BulkRun>(e =>
        {
            e.HasIndex(r => r.CreatedAt);
        });

        builder.Entity<WebhookDelivery>(e =>
        {
            e.HasKey(d => d.DeliveryId);
        });

        builder.Entity<SyncState>(e =>
        {
            e.HasKey(s => s.RepositoryId);
            e.HasOne<Repository>().WithOne().HasForeignKey<SyncState>(s => s.RepositoryId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

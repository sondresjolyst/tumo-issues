using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;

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
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<SyncState> SyncStates => Set<SyncState>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.AddAppKitRefreshTokens<User>();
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

        builder.Entity<PlanItem>(e =>
        {
            e.HasKey(p => p.IssueId);
            e.Property(p => p.Priority).HasConversion<string>();
            e.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            e.HasOne<Issue>().WithOne().HasForeignKey<PlanItem>(p => p.IssueId).OnDelete(DeleteBehavior.Cascade);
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

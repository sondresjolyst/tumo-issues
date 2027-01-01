using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using TumoIssues.Api.Models;
using Xunit;

namespace TumoIssues.Api.Tests.Models;

public sealed class MigrationSafetyTests
{
    /// <summary>
    /// Every migration from before deploys kept the old instance running. Each one not listed here is checked, also
    /// when a late branch gives it an older timestamp.
    /// </summary>
    private static readonly HashSet<string> BeforeRollingUpdates =
    [
        "20261220202932_InitialCreate",
        "20261220204321_AddIssueModel",
        "20261220212616_UniqueIssueNumber",
        "20261220215259_RepositoryHasIssues",
        "20261220220818_InboxFirstTimeIndexes",
        "20261221163536_PlanItemConcurrencyToken",
        "20261221171717_BoardColumns",
        "20261221173744_HiddenBots",
        "20261221174256_SavedReplies",
        "20261221224605_Rules",
        "20261222082206_PullRequestLinks",
        "20261222083346_OwnerWrites",
        "20261222093849_BulkRuns",
        "20261222122030_FirstSyncedAt",
        "20261222131646_McpAuthorization",
        "20261222132849_OwnerWriteOrigin",
        "20270101080508_LinksVersion",
    ];

    // The previous release runs on the migrated schema while a rolling update still serves it, and after a rollback
    // that keeps the migrations. A change it cannot run on goes in two releases as an expand and contract. An id
    // listed here must be the contract or backfill step of one.
    private static readonly HashSet<string> ContractSteps = [];

    private static List<(string Id, Migration Migration)> Migrations() =>
        [.. typeof(AppDbContext).Assembly.GetTypes()
            .Where(t => typeof(Migration).IsAssignableFrom(t) && !t.IsAbstract && t.GetCustomAttribute<MigrationAttribute>() is not null)
            .Select(t => (t.GetCustomAttribute<MigrationAttribute>()!.Id, (Migration)Activator.CreateInstance(t)!))];

    private static List<string> Breaking(IEnumerable<(string Id, Migration Migration)> migrations) =>
        [.. migrations.SelectMany(m => m.Migration.UpOperations.Select(Breaks).OfType<string>().Select(what => $"{m.Id}: {what}"))];

    [Fact]
    public void New_migrations_keep_the_schema_usable_by_the_previous_release()
    {
        var migrations = Migrations();
        Assert.Subset(migrations.Select(m => m.Id).ToHashSet(), BeforeRollingUpdates);

        Assert.Empty(Breaking(migrations.Where(m => !BeforeRollingUpdates.Contains(m.Id) && !ContractSteps.Contains(m.Id))));
    }

    /// <summary>The scan reads the real migrations: the older ones still hold steps the check would refuse now.</summary>
    [Fact]
    public void The_scan_flags_the_breaking_steps_of_older_migrations()
    {
        Assert.NotEmpty(Breaking(Migrations().Where(m => BeforeRollingUpdates.Contains(m.Id))));
    }

    private static AddColumnOperation Add(bool nullable, object? defaultValue = null, string? defaultSql = null, string? computedSql = null) => new()
    {
        Table = "T", Name = "C", ClrType = typeof(int), IsNullable = nullable,
        DefaultValue = defaultValue, DefaultValueSql = defaultSql, ComputedColumnSql = computedSql,
    };

    /// <summary>A text column altered without a change. <paramref name="change"/> sets what differs.</summary>
    private static AlterColumnOperation Alter(Action<AlterColumnOperation>? change = null)
    {
        var op = new AlterColumnOperation
        {
            Table = "T", Name = "C", ClrType = typeof(string), ColumnType = "text", IsNullable = true,
            OldColumn = new AddColumnOperation { Table = "T", Name = "C", ClrType = typeof(string), ColumnType = "text", IsNullable = true },
        };
        change?.Invoke(op);
        return op;
    }

    public static TheoryData<string, MigrationOperation, bool> Operations => new()
    {
        { "drop table", new DropTableOperation { Name = "T" }, true },
        { "drop column", new DropColumnOperation { Table = "T", Name = "C" }, true },
        { "rename table", new RenameTableOperation { Name = "T", NewName = "U" }, true },
        { "rename column", new RenameColumnOperation { Table = "T", Name = "C", NewName = "D" }, true },
        { "rename index", new RenameIndexOperation { Table = "T", Name = "I", NewName = "J" }, true },
        { "drop index", new DropIndexOperation { Table = "T", Name = "I" }, true },
        { "drop primary key", new DropPrimaryKeyOperation { Table = "T", Name = "PK" }, true },
        { "drop unique constraint", new DropUniqueConstraintOperation { Table = "T", Name = "AK" }, true },
        { "check constraint", new AddCheckConstraintOperation { Table = "T", Name = "CK", Sql = "\"C\" > 0" }, true },
        { "raw SQL", new SqlOperation { Sql = "UPDATE \"T\" SET \"C\" = 1" }, true },
        { "not null column without a default", Add(nullable: false), true },
        { "not null column with a default value", Add(nullable: false, defaultValue: 0), false },
        { "not null column with a default SQL", Add(nullable: false, defaultSql: "0"), false },
        { "not null computed column", Add(nullable: false, computedSql: "1"), false },
        { "nullable column", Add(nullable: true), false },
        { "unchanged column", Alter(), false },
        { "nullable to not null", Alter(o => o.IsNullable = false), true },
        { "not null column loses its default value", Alter(o => { o.IsNullable = false; o.OldColumn.IsNullable = false; o.OldColumn.DefaultValue = ""; }), true },
        { "not null column loses its default SQL", Alter(o => { o.IsNullable = false; o.OldColumn.IsNullable = false; o.OldColumn.DefaultValueSql = "''"; }), true },
        { "not null column keeps its default", Alter(o => { o.IsNullable = false; o.OldColumn.IsNullable = false; o.OldColumn.DefaultValue = ""; o.DefaultValue = ""; }), false },
        { "nullable column loses its default", Alter(o => o.OldColumn.DefaultValue = ""), false },
        { "other CLR type", Alter(o => o.OldColumn.ClrType = typeof(int)), true },
        { "old CLR type not given", Alter(o => o.OldColumn.ClrType = null!), false },
        { "other column type", Alter(o => o.OldColumn.ColumnType = "character varying(40)"), true },
        { "old column type not given", Alter(o => o.OldColumn.ColumnType = null), false },
        { "new column type not given", Alter(o => o.ColumnType = null), false },
        { "shorter max length", Alter(o => { o.OldColumn.MaxLength = 80; o.MaxLength = 40; }), true },
        { "max length on a column that had none", Alter(o => o.MaxLength = 40), true },
        { "longer max length", Alter(o => { o.OldColumn.MaxLength = 40; o.MaxLength = 80; }), false },
        { "max length dropped", Alter(o => o.OldColumn.MaxLength = 40), false },
        { "new table", new CreateTableOperation { Name = "T" }, false },
        { "new index", new CreateIndexOperation { Table = "T", Name = "I", Columns = ["C"] }, false },
    };

    [Theory]
    [MemberData(nameof(Operations))]
    public void The_rules_flag_what_the_previous_release_cannot_run_on(string what, MigrationOperation op, bool breaks)
    {
        Assert.True(breaks == Breaks(op) is not null, what);
    }

    private static string? Breaks(MigrationOperation op) => op switch
    {
        DropTableOperation o => $"drops table {o.Name}",
        DropColumnOperation o => $"drops column {o.Table}.{o.Name}",
        RenameTableOperation o => $"renames table {o.Name} to {o.NewName}",
        RenameColumnOperation o => $"renames column {o.Table}.{o.Name} to {o.NewName}",
        RenameIndexOperation o => $"renames index {o.Name} to {o.NewName}",
        DropIndexOperation o => $"drops index {o.Name}",
        DropPrimaryKeyOperation o => $"drops primary key {o.Name}",
        DropUniqueConstraintOperation o => $"drops unique constraint {o.Name}",
        AddCheckConstraintOperation o => $"adds check constraint {o.Name}",
        SqlOperation o => $"runs SQL: {o.Sql}",
        AddColumnOperation o when !o.IsNullable && o.DefaultValue is null && o.DefaultValueSql is null && o.ComputedColumnSql is null =>
            $"adds not null column {o.Table}.{o.Name} without a default",
        AlterColumnOperation o when Narrows(o) is { } how => $"alters column {o.Table}.{o.Name}: {how}",
        _ => null,
    };

    private static string? Narrows(AlterColumnOperation o)
    {
        var old = o.OldColumn;
        if (old.IsNullable && !o.IsNullable)
            return "nullable to not null";
        if (!o.IsNullable && ((old.DefaultValue is not null && o.DefaultValue is null) || (old.DefaultValueSql is not null && o.DefaultValueSql is null)))
            return "not null without its default";
        if (o.ClrType is not null && old.ClrType is not null && o.ClrType != old.ClrType)
            return $"type {old.ClrType.Name} to {o.ClrType.Name}";
        if (o.ColumnType is not null && old.ColumnType is not null && !string.Equals(o.ColumnType, old.ColumnType, StringComparison.OrdinalIgnoreCase))
            return $"column type {old.ColumnType} to {o.ColumnType}";
        if (o.MaxLength is { } length && (old.MaxLength is null || length < old.MaxLength))
            return $"max length {old.MaxLength} to {length}";
        return null;
    }
}

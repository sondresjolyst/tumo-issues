namespace TumoIssues.Api.Models;

/// <summary>What the app does with a column on its own. At most one column has each role other than None.</summary>
public enum BoardColumnRole
{
    None,

    /// <summary>New and reopened issues land here.</summary>
    Inbox,

    /// <summary>Closed issues move here.</summary>
    Done,
}

/// <summary>A column of the owner's board. Plan items point to it by ID, so a rename keeps every card in place.</summary>
public sealed class BoardColumn
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public int Position { get; set; }
    public BoardColumnRole Role { get; set; }
}

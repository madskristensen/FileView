namespace FileView.Models
{
    /// <summary>
    /// The source control state of a tree node. Ordered by severity so a folder can take the
    /// strongest state of anything below it.
    /// </summary>
    internal enum GitStatus
    {
        None = 0,
        Ignored = 1,
        Untracked = 2,
        Added = 3,
        Modified = 4,
        Conflicted = 5,
    }
}

namespace FileView.Models
{
    /// <summary>
    /// The source control state of a tree node. Ordered by severity so a folder can take the
    /// strongest state of anything below it.
    /// </summary>
    internal enum GitStatus
    {
        /// <summary>The path is not inside a Git repository, so it has no state to show.</summary>
        None = 0,

        /// <summary>Inside a repository and matching HEAD.</summary>
        Unmodified = 1,

        Ignored = 2,
        Untracked = 3,
        Added = 4,
        Modified = 5,
        Conflicted = 6,
    }
}

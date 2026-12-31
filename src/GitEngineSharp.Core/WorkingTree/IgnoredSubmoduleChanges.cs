namespace GitEngineSharp.WorkingTree;

/// <summary>Which changes of a submodule must not be shown: the values of "submodule.&lt;name&gt;.ignore".</summary>
internal enum IgnoredSubmoduleChanges
{
    None,

    /// <summary>Its untracked files.</summary>
    Untracked,

    /// <summary>All the changes of its files, but not another current commit.</summary>
    Dirty,

    /// <summary>Everything, even if the submodule was deleted or replaced by something else.</summary>
    All,
}

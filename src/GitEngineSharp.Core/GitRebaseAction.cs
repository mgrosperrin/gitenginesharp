namespace GitEngineSharp;

/// <summary>What to do with a commit of a <see cref="GitRebasePlan"/>.</summary>
public enum GitRebaseAction
{
    /// <summary>Applies the commit. With <see cref="GitRebaseStep.Message"/>, this is the "reword" of "git rebase --interactive".</summary>
    Pick,

    /// <summary>Combines the commit with the previous one, whose author is kept. The message has those of both.</summary>
    Squash,

    /// <summary>Combines the commit with the previous one, and only keeps the message and the author of the previous one.</summary>
    Fixup,
}

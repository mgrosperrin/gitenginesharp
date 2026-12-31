using GitEngineSharp.Attributes;

namespace GitEngineSharp.Features;

/// <summary>The attribute "filter": it names an external program that converts contents.</summary>
internal static class FilterAttribute
{
    public const string Name = "filter";

    /// <summary>
    /// Records that a file needs a filter, unless the options ignore it. Git LFS is recognized by its usual name, even if it is not installed.
    /// </summary>
    /// <param name="value">The attribute of the file.</param>
    /// <param name="path">The file.</param>
    /// <param name="isLfsContent">Whether the file to add is what Git LFS would store in Git.</param>
    /// <param name="isConfigured">Tells whether a filter, designated by its name, would do something. Not called for Git LFS.</param>
    /// <param name="support">The operation.</param>
    public static void Check(AttributeValue value, GitPath path, bool isLfsContent, Func<string, bool> isConfigured, OperationSupport support)
    {
        if (value.State != AttributeState.Value)
        {
            return;
        }

        if (value.Text == "lfs")
        {
            if (!isLfsContent)
            {
                support.Require(GitFeature.Lfs, $"the attribute 'filter=lfs' of '{path}'");
            }
        }
        else if (isConfigured(value.Text!))
        {
            support.Require(GitFeature.ExternalFilter, $"the attribute 'filter={value.Text}' of '{path}'");
        }
    }

    /// <summary>Whether the configuration makes Git call a filter, or fail because it cannot.</summary>
    /// <param name="configuration">The configuration of the repository.</param>
    /// <param name="name">The name of the filter.</param>
    /// <param name="command">"clean" to add a file, "smudge" to check it out.</param>
    /// <exception cref="GitInvalidDataException">A value is invalid.</exception>
    public static bool IsConfigured(GitConfiguration configuration, string name, string command)
    {
        // Even if it is empty, "process" replaces the other commands.
        var program = configuration.GetString($"filter.{name}.process") ?? configuration.GetString($"filter.{name}.{command}");
        return !string.IsNullOrEmpty(program) || configuration.GetBoolean($"filter.{name}.required") == true;
    }
}

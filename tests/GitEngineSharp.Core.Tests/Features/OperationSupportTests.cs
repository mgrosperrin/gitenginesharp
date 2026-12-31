using System.Reflection;
using GitEngineSharp.Features;

namespace GitEngineSharp.Core.Tests.Features;

public class OperationSupportTests
{
    public static TheoryData<GitFeature> Features => [.. Enum.GetValues<GitFeature>()];

    public static TheoryData<GitFeature> OptionalFeatures =>
        [.. Enum.GetValues<GitFeature>().Where(f => FeatureText.GetOptionName(f) is not null)];

    [Theory]
    [MemberData(nameof(Features))]
    public void By_default_every_feature_blocks_the_operation(GitFeature feature)
    {
        var operation = new Operation(new GitRepositoryOptions(), feature);

        Assert.False(operation.IsRunSupported);
        var error = Assert.Throws<GitFeatureNotSupportedException>(operation.Run);
        Assert.Equal(feature, error.Feature);
        Assert.Equal("the test", error.DetectedBy);
        Assert.Contains("the test", error.Message, StringComparison.Ordinal);
        Assert.False(operation.HasRun);
        Assert.False(operation.IsRunSupported);
    }

    [Theory]
    [MemberData(nameof(OptionalFeatures))]
    public void Ignoring_an_optional_feature_only_unblocks_that_one(GitFeature ignored)
    {
        var options = Ignore(ignored);
        foreach (var feature in Enum.GetValues<GitFeature>())
        {
            var operation = new Operation(options, feature);

            Assert.Equal(feature == ignored, operation.IsRunSupported);
            Assert.Equal(feature == ignored, options.IsIgnored(feature));
        }

        var unblocked = new Operation(options, ignored);
        unblocked.Run();
        Assert.True(unblocked.HasRun);
    }

    [Theory]
    [MemberData(nameof(OptionalFeatures))]
    public void The_error_names_the_option_that_ignores_the_feature(GitFeature feature)
    {
        var error = Assert.Throws<GitFeatureNotSupportedException>(new Operation(new GitRepositoryOptions(), feature).Run);

        Assert.Contains($"GitRepositoryOptions.{FeatureText.GetOptionName(feature)} ", error.Advice, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_option_is_tied_to_a_feature() =>
        Assert.Equal(
            typeof(GitRepositoryOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Order(StringComparer.Ordinal),
            OptionalFeatures.Select(row => FeatureText.GetOptionName(row.Data)!).Order(StringComparer.Ordinal));

    [Fact]
    public void An_ignored_feature_does_not_hide_the_next_one()
    {
        var support = new OperationSupport(Ignore(GitFeature.Hook));
        support.Require(GitFeature.Hook, "pre-commit");
        support.Require(GitFeature.Lfs, ".gitattributes");
        support.Require(GitFeature.SplitIndex, "index");

        Assert.Equal(GitFeature.Lfs, Assert.Throws<GitFeatureNotSupportedException>(support.ThrowIfUnsupported).Feature);
    }

    [Fact]
    public void Nothing_blocks_an_operation_without_unsupported_feature()
    {
        var support = new OperationSupport(new GitRepositoryOptions());

        Assert.True(support.IsSupported);
        support.ThrowIfUnsupported();
    }

    [Fact]
    public void Texts_from_a_repository_are_neutralized()
    {
        var error = new GitFeatureNotSupportedException(GitFeature.Hook, "\u00e9\u001b[2J\u202e\u2066\u200b\u2028\ud800\n", "a\u0007");

        Assert.Equal("\u00e9?[2J????\ufffd?", error.DetectedBy);
        Assert.Equal("a?", error.Advice);
        Assert.Contains($"(detected by {error.DetectedBy})", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(" a?", error.Message, StringComparison.Ordinal);
    }

    private static GitRepositoryOptions Ignore(GitFeature feature)
    {
        var options = new GitRepositoryOptions();
        typeof(GitRepositoryOptions).GetProperty(FeatureText.GetOptionName(feature)!)!
            .SetValue(options, GitUnsupportedFeatureBehavior.Ignore);
        return options;
    }

    /// <summary>The pattern that every public operation follows.</summary>
    private sealed class Operation
    {
        private readonly OperationSupport _support;

        public Operation(GitRepositoryOptions options, GitFeature feature)
        {
            _support = new OperationSupport(options);
            _support.Require(feature, "the test");
        }

        public bool IsRunSupported => _support.IsSupported;

        public bool HasRun { get; private set; }

        public void Run()
        {
            _support.ThrowIfUnsupported();
            HasRun = true;
        }
    }
}

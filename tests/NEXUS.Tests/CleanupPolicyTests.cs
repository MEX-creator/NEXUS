using NEXUS.Windows.Maintenance;
using Xunit;

namespace NEXUS.Tests;

public class CleanupPolicyTests
{
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string Temp = Path.GetTempPath();

    private static CleanupPolicy CreatePolicy() => new(
        new[] { Windows, Path.Combine(Profile, "Documents"), Path.Combine(Profile, "Downloads") },
        new[] { Path.Combine(Windows, "Temp") });

    [Fact]
    public void ChildOfApprovedRootIsAllowed()
    {
        var path = Path.Combine(Temp, "nexus-test-item");
        var reason = CreatePolicy().Validate(path, Temp);

        Assert.Null(reason);
    }

    [Fact]
    public void CleanupRootItselfIsNeverRemoved()
    {
        var reason = CreatePolicy().Validate(Temp, Temp);

        Assert.NotNull(reason);
        Assert.Contains("root", reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PathOutsideDeclaredRootIsRejected()
    {
        var reason = CreatePolicy().Validate(Path.Combine(Windows, "System32", "cmd.exe"), Temp);

        Assert.NotNull(reason);
        Assert.Contains("outside", reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts")]
    [InlineData(@"C:\Windows\explorer.exe")]
    public void TraversalCannotEscapeIntoProtectedLocations(string escaped)
    {
        // A relative traversal from temp resolves into the protected Windows folder.
        var traversal = Path.Combine(Temp, "..", "..", "Windows", "explorer.exe");
        var reason = CreatePolicy().Validate(traversal, Temp);

        Assert.NotNull(reason);
        Assert.False(CleanupPolicy.IsUnder(Path.GetFullPath(traversal), Temp));
        Assert.True(
            reason!.Contains("outside", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("protected", StringComparison.OrdinalIgnoreCase));

        // The same protected file is still refused when its own parent folder is declared as the
        // cleanup root, which is the case a scanner would produce from an allow-listed path.
        var parent = Path.GetDirectoryName(escaped)!;
        Assert.NotNull(CreatePolicy().Validate(escaped, parent));
    }

    [Fact]
    public void DocumentsFolderIsProtected()
    {
        var path = Path.Combine(Profile, "Documents", "thesis.docx");
        var reason = CreatePolicy().Validate(path, Path.Combine(Profile, "Documents"));

        Assert.NotNull(reason);
    }

    [Fact]
    public void ExplicitExceptionInsideProtectedRootIsAllowed()
    {
        var path = Path.Combine(Windows, "Temp", "some-installer.tmp");
        var reason = CreatePolicy().Validate(path, Path.Combine(Windows, "Temp"));

        Assert.Null(reason);
    }

    [Fact]
    public void RelativePathIsRejected()
    {
        var reason = CreatePolicy().Validate(@"some\relative\path", Temp);

        Assert.NotNull(reason);
        Assert.Contains("absolute", reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingRootIsRejected()
    {
        var reason = CreatePolicy().Validate(Path.Combine(Temp, "x"), null);

        Assert.NotNull(reason);
    }

    [Fact]
    public void IsUnderIsCaseInsensitiveAndSeparatorAware()
    {
        Assert.True(CleanupPolicy.IsUnder(@"C:\Temp\sub\file.txt", @"c:\temp"));
        Assert.False(CleanupPolicy.IsUnder(@"C:\Tempest\file.txt", @"C:\Temp"));
    }
}

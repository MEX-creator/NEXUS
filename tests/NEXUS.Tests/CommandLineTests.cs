using NEXUS.Windows.Software;
using Xunit;

namespace NEXUS.Tests;

public class CommandLineTests
{
    [Fact]
    public void QuotedExecutableKeepsSpacesAndArguments()
    {
        var parsed = CommandLine.Parse("\"C:\\Program Files\\App\\uninstall.exe\" /S /quiet");

        Assert.Equal(@"C:\Program Files\App\uninstall.exe", parsed.Executable);
        Assert.Equal("/S /quiet", parsed.Arguments);
    }

    [Fact]
    public void UnquotedExecutableSplitsAtFirstSpace()
    {
        var parsed = CommandLine.Parse(@"C:\Windows\System32\msiexec.exe /x {GUID}");

        Assert.Equal(@"C:\Windows\System32\msiexec.exe", parsed.Executable);
        Assert.Equal("/x {GUID}", parsed.Arguments);
    }

    [Fact]
    public void BareExecutableHasNoArguments()
    {
        var parsed = CommandLine.Parse(@"C:\Tools\setup.exe");

        Assert.Equal(@"C:\Tools\setup.exe", parsed.Executable);
        Assert.Equal(string.Empty, parsed.Arguments);
    }

    [Fact]
    public void UnterminatedQuoteDoesNotThrow()
    {
        var parsed = CommandLine.Parse("\"C:\\Broken\\path.exe");

        Assert.Equal(@"C:\Broken\path.exe", parsed.Executable);
    }

    [Fact]
    public void EmptyInputIsHandled()
    {
        Assert.Equal(string.Empty, CommandLine.Parse("   ").Executable);
        Assert.Null(CommandLine.ExtractExecutable(string.Empty));
    }

    [Fact]
    public void NormalizePathStripsQuotesAndExpandsVariables()
    {
        var normalized = CommandLine.NormalizePath("\"%WINDIR%\\System32\"");

        Assert.Equal(Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32")), normalized);
    }
}

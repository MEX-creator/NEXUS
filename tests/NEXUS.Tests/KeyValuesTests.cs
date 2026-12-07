using NEXUS.Gaming.Steam;
using Xunit;

namespace NEXUS.Tests;

public class KeyValuesTests
{
    [Fact]
    public void ParsesNestedBlocksAndValues()
    {
        const string text = """
            "AppState"
            {
                "appid"      "228980"
                "name"       "Example Game"
                "nested"
                {
                    "installdir" "ExampleDir"
                }
            }
            """;

        var parsed = KeyValues.Parse(text);
        var appState = parsed.GetBlock("AppState");

        Assert.NotNull(appState);
        Assert.Equal("228980", appState!.GetString("appid"));
        Assert.Equal("Example Game", appState.GetString("name"));
        Assert.Equal("ExampleDir", appState.GetBlock("nested")!.GetString("installdir"));
    }

    [Fact]
    public void HandlesEscapedBackslashesInPaths()
    {
        const string text = """
            "libraryfolders"
            {
                "0"
                {
                    "path" "D:\\SteamLibrary"
                }
            }
            """;

        var library = KeyValues.Parse(text).GetBlock("libraryfolders")!.GetBlock("0");

        Assert.Equal(@"D:\SteamLibrary", library!.GetString("path"));
    }

    [Fact]
    public void IgnoresLineComments()
    {
        const string text = """
            // leading comment
            "key" "value" // trailing comment
            """;

        var parsed = KeyValues.Parse(text);

        Assert.Equal("value", parsed.GetString("key"));
    }

    [Fact]
    public void MultipleLibrariesAreParsed()
    {
        const string text = """
            "LibraryFolders"
            {
                "contentstatsid" "12345"
                "1" { "path" "E:\\Games" }
                "2" { "path" "F:\\More" }
            }
            """;

        var folders = KeyValues.Parse(text).GetBlock("LibraryFolders");

        Assert.NotNull(folders);
        Assert.Equal(@"E:\Games", folders!.GetBlock("1")!.GetString("path"));
        Assert.Equal(@"F:\More", folders.GetBlock("2")!.GetString("path"));
    }

    [Fact]
    public void MalformedInputDoesNotThrow()
    {
        var parsed = KeyValues.Parse("\"unclosed");

        Assert.NotNull(parsed);
    }
}

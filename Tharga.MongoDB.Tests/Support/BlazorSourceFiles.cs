using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwesomeAssertions;

namespace Tharga.MongoDB.Tests.Support;

/// <summary>
/// The source files of Tharga.MongoDB.Blazor (<c>*.razor</c> and <c>*.cs</c>, without <c>obj</c> and <c>bin</c>), for
/// guard tests that scan the view code. The test project has no component-test infrastructure, so rules for the
/// views are pinned by reading their source.
/// </summary>
internal static class BlazorSourceFiles
{
    private const string SolutionFile = "Tharga.MongoDB.sln";
    private const string BlazorProjectFolder = "Tharga.MongoDB.Blazor";

    public static IReadOnlyList<string> All()
    {
        var folder = Path.Combine(FindSolutionDirectory(), BlazorProjectFolder);
        var files = Directory.EnumerateFiles(folder, "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Where(x => !x.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !x.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToArray();

        files.Should().Contain(x => x.EndsWith(".razor"), "the Blazor sources must be found, or the scan checks nothing");
        return files;
    }

    private static string FindSolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, SolutionFile)))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull($"{SolutionFile} must be above the test output folder");
        return directory!.FullName;
    }
}

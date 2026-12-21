using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Xunit;

namespace Tharga.MongoDB.Tests;

public class BlazorAsyncVoidHandlerTests
{
    private const string SolutionFile = "Tharga.MongoDB.sln";
    private const string BlazorProjectFolder = "Tharga.MongoDB.Blazor";
    private const string InvokeAsyncCall = "InvokeAsync(";

    private static readonly Regex AsyncVoidMethod = new(@"\basync\s+void\s+(\w+)\s*\([^)]*\)\s*\{", RegexOptions.Compiled);
    private static readonly Regex GuardsThenTry = new(@"^\s*(?:if\s*\([^;]*\)\s*return\s*;\s*)*try\s*\{", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex LineComment = new(@"//[^\r\n]*", RegexOptions.Compiled);

    private const string HandlerBeforeIssue206 = """
        private async void OnCollectionInfoChanged(object sender, CollectionInfoChangedEventArgs e)
        {
            if (_disposed || _all == null) return;
            var item = _all.SingleOrDefault(x => x.Key == e.CollectionInfo.Key);
            if (item == null)
            {
                _all = _all.Append(e.CollectionInfo).ToArray();
                await ReloadDataAsync();
                return;
            }
        }
        """;

    private const string HandlerAfterIssue206 = """
        private async void OnCollectionInfoChanged(object sender, CollectionInfoChangedEventArgs e)
        {
            if (_disposed) return;

            try { await InvokeAsync(() => ApplyCollectionInfoAsync(e.CollectionInfo)); }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Logger.LogWarning(ex, "Could not apply {Key}.", e.CollectionInfo?.Key); }
        }
        """;

    [Fact]
    public void EveryAsyncVoidHandlerRunsOnTheDispatcherInsideATry()
    {
        //Arrange
        var handlers = FindBlazorAsyncVoidHandlers();

        //Act
        var violations = handlers
            .Select(x => (x.File, x.Name, Reason: Check(x.Body)))
            .Where(x => x.Reason != null)
            .Select(x => $"{x.File}.{x.Name}: {x.Reason}")
            .ToArray();

        //Assert
        handlers.Select(x => $"{x.File}.{x.Name}").Should().OnlyHaveUniqueItems("each source file must be scanned once");
        handlers.Should().Contain(x => x.File == "CollectionView.razor" && x.Name == "OnCollectionInfoChanged", "the scan must reach the handlers #206 was about");
        handlers.Should().Contain(x => x.File == "CollectionView.razor" && x.Name == "OnCollectionDropped", "the scan must reach the handlers #206 was about");
        string.Join(Environment.NewLine, violations).Should().BeEmpty("an async void handler raised off the dispatcher crashes a Blazor Server host on an unhandled exception and races on component state (#206)");
    }

    [Fact]
    public void CheckRejectsTheHandlerShapeFromIssue206()
    {
        //Arrange
        var handler = ParseHandlers(HandlerBeforeIssue206, "Sample.razor").Single();

        //Act
        var reason = Check(handler.Body);

        //Assert
        reason.Should().NotBeNull();
    }

    [Fact]
    public void CheckAcceptsTheFixedHandlerShape()
    {
        //Arrange
        var handler = ParseHandlers(HandlerAfterIssue206, "Sample.razor").Single();

        //Act
        var reason = Check(handler.Body);

        //Assert
        reason.Should().BeNull();
    }

    private static string Check(string body)
    {
        var code = LineComment.Replace(body, string.Empty);

        var start = GuardsThenTry.Match(code);
        if (!start.Success) return "work happens before a try, or there is no try (only early-return guards may precede it)";

        var tryOpen = start.Index + start.Length - 1;
        var tryClose = MatchingBrace(code, tryOpen);
        if (tryClose < 0) return "unbalanced braces in the try block";
        if (!code.Substring(tryOpen, tryClose - tryOpen).Contains(InvokeAsyncCall)) return "the try block does not marshal through InvokeAsync";

        var position = tryClose + 1;
        var catches = 0;
        while (true)
        {
            while (position < code.Length && char.IsWhiteSpace(code[position])) position++;
            if (position >= code.Length) break;
            if (string.CompareOrdinal(code, position, "catch", 0, 5) != 0) return "code follows the try/catch";

            var catchOpen = code.IndexOf('{', position);
            var catchClose = catchOpen < 0 ? -1 : MatchingBrace(code, catchOpen);
            if (catchClose < 0) return "unbalanced braces in a catch block";
            catches++;
            position = catchClose + 1;
        }

        return catches == 0 ? "the try has no catch" : null;
    }

    private static int MatchingBrace(string text, int openIndex)
    {
        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return i;
        }

        return -1;
    }

    private static IReadOnlyList<(string File, string Name, string Body)> FindBlazorAsyncVoidHandlers()
    {
        var folder = Path.Combine(FindSolutionDirectory(), BlazorProjectFolder);
        var files = Directory.EnumerateFiles(folder, "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Where(x => !x.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !x.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToArray();

        files.Should().Contain(x => x.EndsWith(".razor"), "the Blazor sources must be found, or the scan checks nothing");

        return files.SelectMany(x => ParseHandlers(File.ReadAllText(x), Path.GetFileName(x))).ToArray();
    }

    private static IEnumerable<(string File, string Name, string Body)> ParseHandlers(string source, string fileName)
    {
        foreach (Match match in AsyncVoidMethod.Matches(source))
        {
            var open = match.Index + match.Length - 1;
            var close = MatchingBrace(source, open);
            var body = close < 0 ? source[(open + 1)..] : source.Substring(open + 1, close - open - 1);
            yield return (fileName, match.Groups[1].Value, body);
        }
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

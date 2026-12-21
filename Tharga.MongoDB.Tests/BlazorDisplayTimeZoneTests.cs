using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub issue #213. Tharga views show clock times in <c>Tharga.Toolkit.DisplayTimeZone</c>, which a host running in
/// UTC sets to its users' zone. The <c>ToLocal*String</c> extensions and Tharga.Blazor's <c>DateTimeView</c> convert to
/// it; <c>ToLocalTime()</c>, <c>DateTime.Now</c> and <c>DateTime.Today</c> use the server's zone and would not follow.
/// </summary>
public class BlazorDisplayTimeZoneTests
{
    private static readonly (Regex Pattern, string Instead)[] ServerZoneTimes =
    [
        (new Regex(@"\.ToLocalTime\(\)", RegexOptions.Compiled), "a ToLocal*String extension or DateTimeView"),
        (new Regex(@"\bDateTime\.Now\b", RegexOptions.Compiled), "DisplayTimeZone.Now"),
        (new Regex(@"\bDateTime\.Today\b", RegexOptions.Compiled), "DisplayTimeZone.Today"),
    ];

    private static readonly Regex Comments = new(@"//[^\r\n]*|@\*.*?\*@|/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void ViewCodeShowsTimesInTheDisplayTimeZone()
    {
        //Act
        var violations = BlazorSourceFiles.All()
            .SelectMany(file => Check(File.ReadAllText(file)).Select(violation => $"{Path.GetFileName(file)}: {violation}"))
            .ToArray();

        //Assert
        string.Join(Environment.NewLine, violations).Should().BeEmpty("view code must show times in the display time zone, so a host running in UTC can show its users' zone (#213)");
    }

    [Fact]
    public void ScanReadsTheViewsThatShowTheCollectionTimes()
    {
        //Arrange
        var files = BlazorSourceFiles.All().ToDictionary(Path.GetFileName, File.ReadAllText);

        //Assert
        files["CollectionView.razor"].Should().Contain("CleanedAt.ToLocalDurationString()", "the cleaning time is shown through the display-zone extension");
        files["CollectionDialog.razor"].Should().Contain("UpdatedAt?.ToLocalDateTimeString()", "the collection stats time is shown through the display-zone extension");
    }

    [Theory]
    [InlineData("var shown = item.Time.ToLocalTime();")]
    [InlineData("<span>@DateTime.Now</span>")]
    [InlineData("var from = DateTime.Today.AddDays(-1);")]
    public void CheckRejectsServerZoneTimes(string code)
    {
        Check(code).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("var now = DateTime.UtcNow;")]
    [InlineData("var now = DisplayTimeZone.Now;")]
    [InlineData("<span>@item.Time.ToLocalTimeString()</span>")]
    [InlineData("var x = 1; // was DateTime.Now")]
    [InlineData("@* DateTime.Today *@")]
    public void CheckAcceptsDisplayZoneTimes(string code)
    {
        Check(code).Should().BeEmpty();
    }

    private static IEnumerable<string> Check(string source)
    {
        var code = Comments.Replace(source, string.Empty);
        return ServerZoneTimes
            .Where(x => x.Pattern.IsMatch(code))
            .Select(x => $"{x.Pattern.Match(code).Value} shows the server's zone; use {x.Instead}");
    }
}

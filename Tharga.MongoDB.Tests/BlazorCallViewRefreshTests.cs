using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #237. On the monitor's Calls tab a call change reloaded the rows only for the Ongoing view, so the Last and
/// Slow views did not show a new call until the view was switched or the page reloaded. The handler refreshes whatever
/// call list is shown; only the Queue view, which reads its own data, may be left out. The event is throttled by the
/// call library, so the view needs no throttle of its own.
/// <para>
/// The refresh refills the grid's own list. Given a new list, the Radzen grid clears its column filters and sort and
/// goes back to the first page (<c>RadzenDataGrid.OnDataChanged</c> calls <c>Reset</c>), so a filter typed on a busy
/// host was wiped twice a second. Pinned by reading the view source (see <see cref="BlazorSourceFiles"/>).
/// </para>
/// </summary>
public class BlazorCallViewRefreshTests
{
    private static readonly Regex Comments = new(@"@\*.*?\*@|//[^\r\n]*", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex ViewName = new(@"""(Last|Slow|Ongoing|Queue)""", RegexOptions.Compiled);
    private static readonly Regex ModelAssignment = new(@"\b_model\s*=(?!=)", RegexOptions.Compiled);

    [Fact]
    public void CallsTab_RefreshesEveryCallListOnACallChange()
    {
        //Arrange
        var handler = MethodBody(Source("CallView.razor"), "OnCallChanged");

        //Act
        var viewsNamed = ViewName.Matches(handler).Select(x => x.Groups[1].Value).Distinct().ToArray();

        //Assert
        handler.Should().Contain("RefreshRowsAsync(", "a call change must bring the shown list up to date");
        viewsNamed.Should().BeSubsetOf(["Queue"], "the refresh is for every call list; only the Queue view, which reads its own data, may be left out");
    }

    [Fact]
    public void CallsTab_RefreshKeepsTheGridsFiltersSortAndPage()
    {
        //Arrange
        var refresh = MethodBody(Source("CallView.razor"), "RefreshRowsAsync");

        //Act
        var replacesTheList = ModelAssignment.IsMatch(refresh);

        //Assert
        replacesTheList.Should().BeFalse("a new list makes the grid clear its column filters and sort and go back to the first page");
        refresh.Should().Contain("_model.AddRange(").And.Contain("_grid.Reload(", "the grid recounts and redraws the refilled list on reload");
    }

    private static string Source(string fileName)
    {
        var file = BlazorSourceFiles.All().Single(x => Path.GetFileName(x) == fileName);
        return Comments.Replace(File.ReadAllText(file), string.Empty);
    }

    private static string MethodBody(string source, string methodName)
    {
        var declaration = Regex.Match(source, $@"\b(void|Task)\s+{methodName}\s*\(");
        declaration.Success.Should().BeTrue($"the view must declare {methodName}");

        var start = source.IndexOf('{', declaration.Index);
        var depth = 0;
        for (var i = start; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source.Substring(start, i - start + 1);
        }

        throw new InvalidDataException($"The body of {methodName} has no closing brace.");
    }
}

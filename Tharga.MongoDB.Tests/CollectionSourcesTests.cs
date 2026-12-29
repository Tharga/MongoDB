using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Tharga.MongoDB.Internals;
using Xunit;

// ReSharper disable AccessToDisposedClosure -- the lambdas run and finish inside the using scope
namespace Tharga.MongoDB.Tests;

/// <summary>
/// #238: the monitor records the sources that use each collection, for every collection it has seen. One small entry
/// per collection, not a dictionary per collection (about 1 KB each, its lock array sized to the core count).
/// </summary>
public class CollectionSourcesTests
{
    private const string Key = "Default.Db.Col";

    [Fact]
    public void Add_TheSameSourceTwice_KeepsOneName()
    {
        var sut = new CollectionSources();

        sut.Add(Key, "Host");
        sut.Add(Key, "Host");

        sut.Get(Key).Should().BeEquivalentTo(["Host"]);
    }

    [Fact]
    public void Add_TwoSources_KeepsBoth()
    {
        var sut = new CollectionSources();

        sut.Add(Key, "Host");
        sut.Add(Key, "Agent");

        sut.Get(Key).Should().BeEquivalentTo(["Host", "Agent"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Add_AnEmptySourceName_IsIgnored(string source)
    {
        var sut = new CollectionSources();

        sut.Add(Key, source);

        sut.Get(Key).Should().BeEmpty();
        sut.Count.Should().Be(0);
    }

    [Fact]
    public void Get_AnUnknownCollection_IsEmpty()
    {
        new CollectionSources().Get(Key).Should().BeEmpty();
    }

    [Fact]
    public void Get_ReturnsACopy()
    {
        var sut = new CollectionSources();
        sut.Add(Key, "Host");

        var first = (string[])sut.Get(Key);
        first[0] = "Changed";

        sut.Get(Key).Should().BeEquivalentTo(["Host"]);
    }

    [Fact]
    public void Remove_TheLastSource_DropsTheCollection()
    {
        var sut = new CollectionSources();
        sut.Add(Key, "Agent");

        sut.Remove(Key, "Agent").Should().BeTrue();

        sut.Count.Should().Be(0);
        sut.Get(Key).Should().BeEmpty();
    }

    [Fact]
    public void Remove_OneOfTwoSources_KeepsTheOther()
    {
        var sut = new CollectionSources();
        sut.Add(Key, "Host");
        sut.Add(Key, "Agent");

        sut.Remove(Key, "Agent").Should().BeFalse();

        sut.Get(Key).Should().BeEquivalentTo(["Host"]);
    }

    [Fact]
    public void Remove_ASourceThatDoesNotUseTheCollection_KeepsIt()
    {
        var sut = new CollectionSources();
        sut.Add(Key, "Host");

        sut.Remove(Key, "Agent").Should().BeFalse();

        sut.Get(Key).Should().BeEquivalentTo(["Host"]);
    }

    [Fact]
    public void Remove_AnUnknownCollection_ReportsNoSourceLeft()
    {
        new CollectionSources().Remove(Key, "Agent").Should().BeTrue();
    }

    [Fact]
    public void RemoveSource_RemovesItEverywhere_AndReturnsTheCollectionsItWasTheLastSourceOf()
    {
        var sut = new CollectionSources();
        sut.Add("a", "Agent");
        sut.Add("b", "Agent");
        sut.Add("b", "Host");
        sut.Add("c", "Host");

        var dropped = sut.RemoveSource("Agent");

        dropped.Should().BeEquivalentTo(["a"]);
        sut.Get("a").Should().BeEmpty();
        sut.Get("b").Should().BeEquivalentTo(["Host"]);
        sut.Get("c").Should().BeEquivalentTo(["Host"]);
        sut.Count.Should().Be(2);
    }

    [Fact]
    public void KeysFor_ListsTheCollectionsASourceUses()
    {
        var sut = new CollectionSources();
        sut.Add("a", "Agent");
        sut.Add("b", "Host");
        sut.Add("c", "Agent");

        sut.KeysFor("Agent").Should().BeEquivalentTo(["a", "c"]);
    }

    [Fact]
    public void Clear_DropsEverything()
    {
        var sut = new CollectionSources();
        sut.Add("a", "Agent");
        sut.Add("b", "Host");

        sut.Clear();

        sut.Count.Should().Be(0);
    }

    [Fact]
    public void Add_ANewCollection_AllocatesASmallEntry_NotADictionary()
    {
        const int collections = 1000;
        var keys = Enumerable.Range(0, collections).Select(i => $"Default.Db.Col{i}").ToArray();
        var sut = new CollectionSources();
        sut.Add("warm", "Host");

        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var key in keys) sut.Add(key, "Host");
        var perCollection = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)collections;

        sut.Count.Should().Be(collections + 1);
        perCollection.Should().BeLessThan(300, "each collection should cost a small entry, not a dictionary of its own");
    }

    [Fact]
    public void Add_ASourceAlreadyRecorded_AllocatesNothing()
    {
        var sut = new CollectionSources();
        sut.Add(Key, "Host");
        sut.Add(Key, "Host");

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) sut.Add(Key, "Host");

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0, "every collection access records its source");
    }

    [Fact]
    public async Task AddAndRemove_FromManyThreads_NeverLoseASource()
    {
        // Each thread adds its own source, checks it is there, and removes it again, while the others do the same on
        // the same collection. A source can only be gone if another thread's removal of the last source took it along.
        const int threads = 8;
        const int rounds = 20_000;
        var sut = new CollectionSources();
        var lost = 0;
        using var start = new Barrier(threads);

        var tasks = Enumerable.Range(0, threads).Select(t => Task.Run(() =>
        {
            var source = $"Source{t}";
            start.SignalAndWait();
            for (var i = 0; i < rounds; i++)
            {
                sut.Add(Key, source);
                if (!sut.Get(Key).Contains(source)) Interlocked.Increment(ref lost);
                sut.Remove(Key, source);
            }
        })).ToArray();
        await Task.WhenAll(tasks);

        lost.Should().Be(0);
        sut.Count.Should().Be(0);
    }

    [Fact]
    public void DatabaseMonitor_KeepsItsSourcesInCollectionSources()
    {
        var field = typeof(DatabaseMonitor).GetField("_collectionSources", BindingFlags.Instance | BindingFlags.NonPublic);

        field.Should().NotBeNull();
        field!.FieldType.Should().Be<CollectionSources>();
    }
}

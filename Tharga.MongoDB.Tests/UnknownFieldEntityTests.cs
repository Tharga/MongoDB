using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #221: what <see cref="PersistableEntityBase.EndInit"/> and <see cref="PersistableEntityBase.NeedsCleaning"/>
/// do with fields the entity does not know, under each <see cref="UnknownFieldHandling"/>. No server: the entity is
/// built with its extra fields directly. In the non-parallel collection, since the setting is process-wide.
/// </summary>
[Collection("Sequential")]
public class UnknownFieldEntityTests : IDisposable
{
    private readonly ListLogger _logger = new();

    public UnknownFieldEntityTests()
    {
        UnknownFields.ResetLogged();
        UnknownFields.Logger = _logger;
    }

    public void Dispose()
    {
        UnknownFields.Handling = UnknownFieldHandling.Throw;
        UnknownFields.Logger = null;
        UnknownFields.ResetLogged();
    }

    [Fact]
    public void Throw_UnknownField_Throws()
    {
        var sut = new Probe(new Dictionary<string, object> { { "NewField", "x" } });

        var act = () => sut.EndInit();

        act.Should().Throw<InvalidOperationException>().WithMessage("*unhandled fields*'Probe'*'NewField'*");
    }

    [Fact]
    public void Warn_UnknownField_DoesNotThrowAndLogsOncePerField()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        new Probe(new Dictionary<string, object> { { "NewField", "x" } }).EndInit();
        new Probe(new Dictionary<string, object> { { "NewField", "y" } }).EndInit();
        new Probe(new Dictionary<string, object> { { "NewField", "z" }, { "OtherField", 1 } }).EndInit();

        _logger.Warnings.Should().HaveCount(2);
        _logger.Warnings.Should().ContainSingle(x => x.Contains("NewField") && x.Contains(typeof(Probe).FullName!));
        _logger.Warnings.Should().ContainSingle(x => x.Contains("OtherField") && x.Contains(typeof(Probe).FullName!));
    }

    [Fact]
    public void Warn_SameFieldOnAnotherEntityType_IsLoggedAgain()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;

        new Probe(new Dictionary<string, object> { { "NewField", "x" } }).EndInit();
        new OtherProbe(new Dictionary<string, object> { { "NewField", "x" } }).EndInit();

        _logger.Warnings.Should().HaveCount(2);
    }

    [Fact]
    public void Warn_BeforeTheLoggerIsSet_ToleratesAndLogsOnceItIs()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        UnknownFields.Logger = null;

        new Probe(new Dictionary<string, object> { { "NewField", "x" } }).EndInit();
        UnknownFields.Logger = _logger;
        new Probe(new Dictionary<string, object> { { "NewField", "x" } }).EndInit();

        _logger.Warnings.Should().ContainSingle();
    }

    [Fact]
    public void Warn_UnknownFieldHeld_DoesNotNeedCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var sut = new Probe(new Dictionary<string, object> { { "NewField", "x" } });
        sut.EndInit();

        sut.NeedsCleaning().Should().BeFalse("writing it back from an instance that does not know the field would overwrite the newer writer's changes");
    }

    [Theory]
    [InlineData(UnknownFieldHandling.Throw)]
    [InlineData(UnknownFieldHandling.Warn)]
    public void ExtraFieldsAllHandled_NeedsCleaning(UnknownFieldHandling handling)
    {
        UnknownFields.Handling = handling;
        var sut = new Probe(new Dictionary<string, object>());

        sut.EndInit();

        sut.NeedsCleaning().Should().BeTrue("the entity's EndInit took the old fields out, so the document is written back without them");
    }

    [Fact]
    public void NoExtraFields_DoesNotNeedCleaning()
    {
        UnknownFields.Handling = UnknownFieldHandling.Warn;
        var sut = new Probe(null);

        sut.EndInit();

        sut.NeedsCleaning().Should().BeFalse();
        _logger.Entries.Should().BeEmpty();
    }

    private record Probe : PersistableEntityBase
    {
        public Probe(Dictionary<string, object> catchAll)
        {
            CatchAll = catchAll;
        }
    }

    private record OtherProbe : PersistableEntityBase
    {
        public OtherProbe(Dictionary<string, object> catchAll)
        {
            CatchAll = catchAll;
        }
    }
}

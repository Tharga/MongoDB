using System.Collections.Generic;
using MongoDB.Bson;

namespace Tharga.MongoDB.Tests.Support;

/// <summary>
/// GitHub #179: an entity with sub-documents in each shape the clean walk follows. Each sub-document type handles one
/// old field in its <c>EndInit</c> (takes it out), as an application that removed the field would; any other unknown
/// field is left to <see cref="UnknownFieldHandling"/>.
/// </summary>
public record Shipment : EntityBase<ObjectId>
{
    public string Value { get; init; }
    public ShipmentAddress Delivery { get; init; }
    public ShipmentLine[] Lines { get; init; }
    public List<ShipmentLine> LineList { get; init; }
    public IReadOnlyList<ShipmentLine> LineSequence { get; init; }
    public ShipmentNote Note { get; init; }
}

public record ShipmentAddress : SubDocumentBase
{
    public string Street { get; init; }
    public ShipmentPlace Place { get; init; }

    public override void EndInit()
    {
        CatchAll?.Remove("OldStreet");
        base.EndInit();
    }
}

public record ShipmentPlace : SubDocumentBase
{
    public string City { get; init; }

    public override void EndInit()
    {
        CatchAll?.Remove("OldCity");
        base.EndInit();
    }
}

public record ShipmentLine : SubDocumentBase
{
    public string Sku { get; init; }

    public override void EndInit()
    {
        CatchAll?.Remove("OldSku");
        base.EndInit();
    }
}

/// <summary>
/// A sub-document that does not opt in: the driver's own rules apply to it.
/// </summary>
public record ShipmentNote
{
    public string Text { get; init; }
}

/// <summary>
/// A positional record as a sub-document (the driver builds it through its constructor), in an entity of its own.
/// </summary>
public record PositionedShipment : EntityBase<ObjectId>
{
    public ShipmentPosition Position { get; init; }
}

public record ShipmentPosition(double Lat, double Lng) : SubDocumentBase;

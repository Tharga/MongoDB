using System;

namespace Tharga.MongoDB;

public record IndexInfo
{
    // ReSharper disable once TypeWithSuspiciousEqualityIsUsedInRecord.Global -- record equality is never used; collections are matched by Key
    public IndexMeta[] Current { get; init; }
    // ReSharper disable once TypeWithSuspiciousEqualityIsUsedInRecord.Global -- record equality is never used; collections are matched by Key
    public required IndexMeta[] Defined { get; init; }
    public DateTime? UpdatedAt { get; init; }
}

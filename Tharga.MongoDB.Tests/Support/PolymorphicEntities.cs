using System;
using System.Collections.Generic;
using MongoDB.Bson;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Lockable;

namespace Tharga.MongoDB.Tests.Support;

// #180: a type hierarchy stored in one collection. The names are unique in the test project, since a discriminator is
// the type's name and the driver's registry is shared by the whole process.
public record PolyAnimal : EntityBase
{
    public string Name { get; init; }
}

public record PolyDog : PolyAnimal
{
    public bool Barks { get; init; }
    public int Rank { get; init; }
}

public record PolyPuppy : PolyDog
{
    public int AgeMonths { get; init; }
}

public record PolyCat : PolyAnimal
{
    public bool Indoor { get; init; }
}

/// <summary>Not listed in the collection's <c>Types</c>: registered only when first written.</summary>
public record PolyLateDog : PolyDog;

/// <summary>Reports that it needs cleaning when <see cref="Dirty"/> is set, to see that derived reads clean.</summary>
public record PolyDirtyDog : PolyDog
{
    public bool Dirty { get; init; }

    public override bool NeedsCleaning() => Dirty;
}

public class PolyAnimalCollection : DiskRepositoryCollectionBase<PolyAnimal>
{
    public PolyAnimalCollection(IMongoDbServiceFactory mongoDbServiceFactory, DatabaseContext databaseContext)
        : base(mongoDbServiceFactory, null, databaseContext)
    {
    }

    public override string CollectionName => "PolyAnimals";
    public override bool AutoClean => true;
    public override IEnumerable<Type> Types => [typeof(PolyDog), typeof(PolyPuppy), typeof(PolyCat), typeof(PolyDirtyDog)];
}

/// <summary>Used only by the first-read test, so that nothing else registers it before the collection does.</summary>
public record PolyFirstReadDog : PolyDog;

public class PolyFirstReadCollection : DiskRepositoryCollectionBase<PolyAnimal>
{
    public PolyFirstReadCollection(IMongoDbServiceFactory mongoDbServiceFactory, DatabaseContext databaseContext)
        : base(mongoDbServiceFactory, null, databaseContext)
    {
    }

    public override string CollectionName => "PolyFirstRead";
    public override IEnumerable<Type> Types => [typeof(PolyFirstReadDog)];
}

public record PolyTask : LockableEntityBase
{
    public string Name { get; init; }
}

public record PolyUrgentTask : PolyTask
{
    public int Priority { get; init; }
}

public class PolyTaskCollection : LockableRepositoryCollectionBase<PolyTask, ObjectId>
{
    public PolyTaskCollection(IMongoDbServiceFactory mongoDbServiceFactory)
        : base(mongoDbServiceFactory)
    {
    }

    public override string CollectionName => "PolyTasks";
    protected override bool RequireActor => false;
    public override IEnumerable<Type> Types => [typeof(PolyUrgentTask)];
}

using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Synthesis;
using Mutagen.Bethesda;

namespace NavmeshAdvisor.Skyrim;

class Patcher
{
    public static void RunPatch(IPatcherState<ISkyrimMod, ISkyrimModGetter> state)
    {
        Console.WriteLine("Analyze NAVM records for consistency and overlap");

        // Prepare a lookup for all Placed DOORs
        IDictionary<FormKey, Mutagen.Bethesda.Skyrim.IPlacedObjectGetter> doorLookup =
            new Dictionary<FormKey, Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>();
        foreach (var placed in state.LoadOrder.PriorityOrder.PlacedObject().WinningOverrides())
        {
            if (state.LinkCache.TryResolve<Mutagen.Bethesda.Skyrim.IDoorGetter>(placed.Base.FormKey, out var door))
            {
                doorLookup[placed.FormKey] = placed;
            }
        }

        Console.WriteLine($"Found {doorLookup.Count} placed DOORs");

        var navmeshRecords = 0;
        var doorMismatch = 0;
        var doorDuplicates = 0;
        var doorAppearsTwice = 0;
        var doorUnlinked = 0;
        var doorNavmeshMismatch = 0;
        var doorTriangleMismatch = 0;
        var doorUnplaced = 0;
        var hiddenMismatch = 0;
        IList<ModKey> priorityMods = state.LoadOrder.PriorityOrder.Select(mod => mod.ModKey).ToList();
        var checkedDoors = new Dictionary<FormKey, ModKey>();
        foreach (var navmesh in state.LoadOrder.PriorityOrder.NavigationMesh()
                     .WinningContextOverrides(state.LinkCache))
        {
            ++navmeshRecords;
            var navmeshLink = state.LinkCache
                .Resolve<Mutagen.Bethesda.Skyrim.INavigationMeshGetter>(navmesh.Record.FormKey).ToLink();
            var effectiveDoorLinks = navmesh.Record.Data?.DoorTriangles;
            var effectiveDoorSet = new HashSet<FormKey>();
            var hidden =
                navmesh.Record.SkyrimMajorRecordFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag.Deleted) ||
                navmesh.Record.SkyrimMajorRecordFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag
                    .InitiallyDisabled);
            if (!hidden)
            {
                // Check for duplicate door links
                if (effectiveDoorLinks is not null)
                {
                    foreach (var door in effectiveDoorLinks)
                    {
                        if (!effectiveDoorSet.Add(door.Door.FormKey))
                        {
                            Console.WriteLine($"Duplicate door link {door.Door.FormKey} in {navmesh.ModKey}");
                            ++doorDuplicates;
                        }
                        else if (checkedDoors.TryGetValue(door.Door.FormKey, out var existingDoor))
                        {
                            Console.WriteLine(
                                $"Door link {door.Door.FormKey} in {navmesh.ModKey} already seen in {existingDoor}");
                            ++doorAppearsTwice;
                        }
                        else
                        {
                            checkedDoors[door.Door.FormKey] = navmesh.ModKey;
                            // crosscheck the Navmesh triangle vs the Placed Object
                            if (doorLookup.TryGetValue(door.Door.FormKey, out var placedDoor))
                            {
                                var doorNavmesh = placedDoor.NavigationDoorLink;
                                if (doorNavmesh is null)
                                {
                                    Console.WriteLine(
                                        $"DOOR {door.Door.FormKey} in {navmesh.ModKey} not NAVM-linked via {placedDoor.FormKey}");
                                    ++doorUnlinked;
                                }
                                else if (doorNavmesh.NavMesh.FormKey != navmesh.Record.FormKey)
                                {
                                    Console.WriteLine(
                                        $"DOOR {door.Door.FormKey} in {navmesh.ModKey} links to {doorNavmesh.NavMesh.FormKey} via REFR {placedDoor.FormKey}");
                                    ++doorNavmeshMismatch;
                                }
                                else if (doorNavmesh.TeleportMarkerTriangle != door.TriangleBeforeDoor)
                                {
                                    Console.WriteLine(
                                        $"DOOR {door.Door.FormKey} in {navmesh.ModKey} at triangle {door.TriangleBeforeDoor} uses {doorNavmesh.TeleportMarkerTriangle} in REFR {placedDoor.FormKey}");
                                    ++doorTriangleMismatch;
                                }
                            }
                            else
                            {
                                Console.WriteLine(
                                    $"No Placed DOOR found for link {door.Door.FormKey} in {navmesh.ModKey}");
                                ++doorUnplaced;
                            }
                        }
                    }
                }
            }

            if (navmesh.Record.Data.EdgeLinks?.Count > 0)
            {
                if (navmesh.Record.SkyrimMajorRecordFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag
                        .InitiallyDisabled))
                {
                    Console.WriteLine(
                        $"{navmesh.Record.FormKey} in {navmesh.ModKey} is initially-disabled but has {navmesh.Record.Data.EdgeLinks.Count} edge links");
                }
                else if (!navmesh.Record.SkyrimMajorRecordFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag
                             .Deleted))
                {
                    foreach (var edge in navmesh.Record.Data.EdgeLinks)
                    {
                        var linkedNavmesh = edge.Mesh.TryResolve(state.LinkCache);
                        if (linkedNavmesh is null)
                        {
                            Console.WriteLine(
                                $"{navmesh.Record.FormKey} in {navmesh.ModKey} to {edge.Mesh.FormKey} which does not exist");
                        }
                        else if (linkedNavmesh.MajorFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag.Deleted) ||
                                 linkedNavmesh.MajorFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag
                                     .InitiallyDisabled))
                        {
                            Console.WriteLine(
                                $"{navmesh.Record.FormKey} in {navmesh.ModKey} has edge link to {edge.Mesh.FormKey} which is initially-disabled or deleted");
                        }
                    }
                }
            }

            foreach (var context in navmeshLink
                         .ResolveAllContexts<ISkyrimMod, ISkyrimModGetter, Mutagen.Bethesda.Skyrim.INavigationMesh,
                             Mutagen.Bethesda.Skyrim.INavigationMeshGetter>(
                             state.LinkCache))
            {
                // skip winning override, already checked above
                if (context.ModKey.Equals(navmesh.ModKey))
                {
                    continue;
                }

                bool contextHidden =
                    context.Record.SkyrimMajorRecordFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag
                        .Deleted) ||
                    context.Record.SkyrimMajorRecordFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag
                        .InitiallyDisabled);
                if (hidden != contextHidden)
                {
                    Console.WriteLine(
                        $"Inconsistent deleted/initially-disabled status {navmesh.Record.FormKey}/{hidden} vs {context.ModKey}/{contextHidden}");
                    ++hiddenMismatch;
                }

                // Do not compare data in hidden records
                if (hidden || contextHidden)
                {
                    continue;
                }

                if (effectiveDoorLinks is null && context.Record.Data?.DoorTriangles is not null)
                {
                    foreach (var door in context.Record.Data?.DoorTriangles)
                    {
                        Console.WriteLine(
                            $"Door link {door.Door.FormKey} in {context.ModKey} missing from {navmesh.ModKey}");
                    }
                }
                else if (effectiveDoorLinks is not null && context.Record.Data?.DoorTriangles is null)
                {
                    foreach (var door in effectiveDoorLinks)
                    {
                        if (door.Door.FormKey.ModKey.Equals(navmesh.ModKey))
                        {
                            // DOOR was added by the winning context, will not be in any earlier NAVM context
                        }
                        else
                        {
                            Console.WriteLine(
                                $"Door link {door.Door.FormKey} in {navmesh.ModKey} missing from {context.ModKey}");
                        }
                    }
                }
                // both non-null, compare lists
                else if (effectiveDoorLinks is not null && context.Record.Data?.DoorTriangles is not null)
                {
                    var differentDoors = context.Record.Data?.DoorTriangles.Select(d => d.Door.FormKey).ToHashSet();
                    differentDoors.SymmetricExceptWith(effectiveDoorSet);
                    if (differentDoors.Count > 0)
                    {
                        foreach (var door in differentDoors)
                        {
                            if (effectiveDoorSet.Contains(door))
                            {
                                if (priorityMods.IndexOf(door.ModKey) > priorityMods.IndexOf(context.ModKey))
                                {
                                    // DOOR was added by a later context, will not be in any earlier NAVM context - assumes no DOOR Reference injection
                                }
                                else
                                {
                                    Console.WriteLine(
                                        $"Door link {door} in {navmesh.ModKey} missing from {context.ModKey}");
                                }
                            }
                            else
                            {
                                if (door.ModKey.Equals(context.ModKey))
                                {
                                    // DOOR was added by current context, will not be in any later NAVM context
                                }
                                else
                                {
                                    Console.WriteLine(
                                        $"Door link {door} in {context.ModKey} missing from {navmesh.ModKey}");
                                }
                            }
                        }
                    }
                }
            }
        }

        Console.WriteLine(
            $"Total NAVM records {navmeshRecords}, mismatched DOORs {doorMismatch}, mismatched hidden status {hiddenMismatch}");
        Console.WriteLine(
            $"Appears twice {doorAppearsTwice}, duplicated in same NAVM {doorDuplicates}, unlinked DOORs {doorUnlinked}");
        Console.WriteLine(
            $"Navmesh links mismatched {doorNavmeshMismatch}, NAVM triangle mismatched {doorTriangleMismatch}, unplaced DOORs {doorUnplaced}");
    }
}
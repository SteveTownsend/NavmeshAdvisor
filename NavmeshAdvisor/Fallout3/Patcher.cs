using DynamicData;
using DynamicData.Kernel;
using Mutagen.Bethesda.Fallout3;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Synthesis;
using Mutagen.Bethesda;
using static Mutagen.Bethesda.Fallout3.Fallout3MajorRecord;

namespace NavmeshAdvisor.Fallout3;

class Patcher
{
    internal static void RunPatch(IPatcherState<IFallout3Mod, IFallout3ModGetter> state)
    {
        //RunPatch<IFallout3Mod, IFallout3ModGetter, Mutagen.Bethesda.Patcher.INavigationMeshGetter,
        //    Mutagen.Bethesda.Patcher.IPlacedObjectGetter, Mutagen.Bethesda.Patcher.IDoorGetter>(state);
        Console.WriteLine("Analyze NAVM records for consistency and overlap");

        // Prepare a lookup for all Placed DOORs
        IDictionary<FormKey, IPlacedObjectGetter> doorLookup =
            new Dictionary<FormKey, IPlacedObjectGetter>();
        foreach (var placed in state.LoadOrder.PriorityOrder.PlacedObject().WinningOverrides())
        {
            if (state.LinkCache.TryResolve<IDoorGetter>(placed.Base.FormKey,
                    out var door))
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
        IDictionary<FormKey, List<string>> navmeshOutput = new Dictionary<FormKey, List<string>>();
        foreach (var navmesh in state.LoadOrder.PriorityOrder.NavigationMesh()
                     .WinningContextOverrides(state.LinkCache))
        {
            List<string> thisOutput = new List<string>();
            ++navmeshRecords;
            var navmeshLink = state.LinkCache
                .Resolve<INavigationMeshGetter>(navmesh.Record.FormKey).ToLink();
            var effectiveDoorLinks = navmesh.Record.DoorLinks;
            var effectiveDoorSet = new HashSet<FormKey>();
            var hidden = navmesh.Record.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag.Deleted) ||
                         navmesh.Record.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag.InitiallyDisabled);
            if (!hidden)
            {
                // Check for duplicate door links
                if (effectiveDoorLinks is not null)
                {
                    foreach (var door in effectiveDoorLinks)
                    {
                        if (!effectiveDoorSet.Add(door.DoorReference.FormKey))
                        {
                            thisOutput.Add(String.Format(
                                $"Duplicate door link {door.DoorReference.FormKey} in {navmesh.ModKey}"));
                            ++doorDuplicates;
                        }
                        else if (checkedDoors.TryGetValue(door.DoorReference.FormKey, out var existingDoor))
                        {
                            thisOutput.Add(String.Format(
                                $"Door link {door.DoorReference.FormKey} in {navmesh.ModKey} already seen in {existingDoor}"));
                            ++doorAppearsTwice;
                        }
                        else
                        {
                            checkedDoors[door.DoorReference.FormKey] = navmesh.ModKey;
                            // crosscheck the Navmesh triangle vs the Placed Object
                            if (doorLookup.TryGetValue(door.DoorReference.FormKey, out var placedDoor))
                            {
                                var doorNavmesh = placedDoor.NavigationDoorLink;
                                if (doorNavmesh is null)
                                {
                                    thisOutput.Add(String.Format(
                                        $"DOOR {door.DoorReference.FormKey} in {navmesh.ModKey} not NAVM-linked via {placedDoor.FormKey}"));
                                    ++doorUnlinked;
                                }
                                else if (doorNavmesh.Navmesh.FormKey != navmesh.Record.FormKey)
                                {
                                    thisOutput.Add(String.Format(
                                        $"DOOR {door.DoorReference.FormKey} in {navmesh.ModKey} links to {doorNavmesh.Navmesh.FormKey} via REFR {placedDoor.FormKey}"));
                                    ++doorNavmeshMismatch;
                                }
                                else if (doorNavmesh.TriangleIndex != door.Triangle)
                                {
                                    thisOutput.Add(String.Format(
                                        $"DOOR {door.DoorReference.FormKey} in {navmesh.ModKey} at triangle {door.Triangle} uses {doorNavmesh.TriangleIndex} in REFR {placedDoor.FormKey}"));
                                    ++doorTriangleMismatch;
                                }
                            }
                            else
                            {
                                thisOutput.Add(String.Format(
                                    $"No Placed DOOR found for link {door.DoorReference.FormKey} in {navmesh.ModKey}"));
                                ++doorUnplaced;
                            }
                        }
                    }
                }
            }

            if (navmesh.Record.EdgeLinks?.Count > 0)
            {
                if (navmesh.Record.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag.InitiallyDisabled))
                {
                    thisOutput.Add(String.Format(
                        $"{navmesh.Record.FormKey} in {navmesh.ModKey} is initially-disabled but has {navmesh.Record.EdgeLinks.Count} edge links"));
                }
                else if (!navmesh.Record.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag.Deleted))
                {
                    foreach (var edge in navmesh.Record.EdgeLinks)
                    {
                        var linkedNavmesh = edge.Mesh.TryResolve(state.LinkCache);
                        if (linkedNavmesh is null)
                        {
                            thisOutput.Add(String.Format(
                                $"{navmesh.Record.FormKey} in {navmesh.ModKey} to {edge.Mesh.FormKey} which does not exist"));
                        }
                        else if (linkedNavmesh.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag.Deleted) ||
                                 linkedNavmesh.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag
                                     .InitiallyDisabled))
                        {
                            thisOutput.Add(String.Format(
                                $"{navmesh.Record.FormKey} in {navmesh.ModKey} has edge link to {edge.Mesh.FormKey} which is initially-disabled or deleted"));
                        }
                    }
                }
            }

            foreach (var context in navmeshLink
                         .ResolveAllContexts<IFallout3Mod, IFallout3ModGetter,
                             INavigationMesh, INavigationMeshGetter>(
                             state.LinkCache))
            {
                // skip winning override, already checked above
                if (context.ModKey.Equals(navmesh.ModKey))
                {
                    continue;
                }

                bool contextHidden =
                    context.Record.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag.Deleted) ||
                    context.Record.Fallout3MajorRecordFlags.HasFlag(Fallout3MajorRecordFlag
                        .InitiallyDisabled);
                if (hidden != contextHidden)
                {
                    thisOutput.Add(String.Format(
                        $"Inconsistent deleted/initially-disabled status {navmesh.Record.FormKey}/{hidden} vs {context.ModKey}/{contextHidden}"));
                    ++hiddenMismatch;
                }

                // Do not compare data in hidden records
                if (hidden || contextHidden)
                {
                    continue;
                }

                if (effectiveDoorLinks is null && context.Record.DoorLinks is not null)
                {
                    foreach (var door in context.Record.DoorLinks)
                    {
                        thisOutput.Add(String.Format(
                            $"Door link {door.DoorReference.FormKey} in {context.ModKey} missing from {navmesh.ModKey}"));
                    }
                }
                else if (effectiveDoorLinks is not null && context.Record.DoorLinks is null)
                {
                    foreach (var door in effectiveDoorLinks)
                    {
                        if (door.DoorReference.FormKey.ModKey.Equals(navmesh.ModKey))
                        {
                            // DOOR was added by the winning context, will not be in any earlier NAVM context
                        }
                        else
                        {
                            thisOutput.Add(String.Format(
                                $"Door link {door.DoorReference.FormKey} in {navmesh.ModKey} missing from {context.ModKey}"));
                        }
                    }
                }
                // both non-null, compare lists
                else if (effectiveDoorLinks is not null && context.Record.DoorLinks is not null)
                {
                    var differentDoors = context.Record.DoorLinks.Select(d => d.DoorReference.FormKey).ToHashSet();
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
                                    thisOutput.Add(String.Format(
                                        $"Door link {door} in {navmesh.ModKey} missing from {context.ModKey}"));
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
                                    thisOutput.Add(String.Format(
                                        $"Door link {door} in {context.ModKey} missing from {navmesh.ModKey}"));
                                }
                            }
                        }
                    }
                }
            }
            if (thisOutput.Count > 0)
            {
                navmeshOutput[navmesh.Record.FormKey] = thisOutput;
            }
        }
        foreach (var kvp in navmeshOutput)
        {
            Console.WriteLine($"NAVM {kvp.Key} has {kvp.Value.Count} issues:");
            foreach (var issue in kvp.Value)
            {
                Console.WriteLine($"  {issue}");
            }
        }
    }
}
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout3;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Synthesis;
using static Mutagen.Bethesda.Fallout3.Fallout3MajorRecord;

namespace NavmeshAdvisor.Fallout3;

class Patcher
{
    private struct NavmModInfo
    {
        public NavmModInfo()
        {
            hasIndoorCell = false;
            hasNAVI = false;
            worldspaces = [];
        }

        public bool hasIndoorCell;
        public bool hasNAVI;
        public Dictionary<FormKey, string> worldspaces;
    }

    private static readonly FormKey NAVIRecord = new FormKey("FalloutNV.esm", 0x14B92);

    private static Dictionary<ModKey, NavmModInfo> _navmByMod = [];

    internal static void RunPatch(IPatcherState<IFallout3Mod, IFallout3ModGetter> state)
    {
        Console.WriteLine("Analyze NAVM records for consistency and overlap");

        // Prepare a lookup for all Placed DOORs
        Dictionary<FormKey, IPlacedObjectGetter> doorLookup = [];
        foreach (var placed in state.LoadOrder.PriorityOrder.PlacedObject().WinningOverrides())
        {
            if (state.LinkCache.TryResolve<IDoorGetter>(placed.Base.FormKey,
                    out var door))
            {
                doorLookup[placed.FormKey] = placed;
            }
        }

        Console.WriteLine($"Found {doorLookup.Count} placed DOORs");

        // Prepare a lookup for CELLs in WRLDs
        Dictionary<FormKey, IWorldspaceGetter> cellLookup = [];
        foreach (var world in state.LoadOrder.PriorityOrder.Worldspace().WinningOverrides())
        {
            foreach (var subCell in world.SubCells)
            {
                foreach (var cellBlock in subCell.Items)
                {
                    foreach (var cell in cellBlock.Items)
                    {
                        if (!cellLookup.TryAdd(cell.FormKey, world))
                        {
                            Console.WriteLine($"CELL {cell.FormKey} is in multiple worldspaces");
                        }
                    }
                }
            }
        }

        Console.WriteLine($"Found {cellLookup.Count} CELLs");

        IList<ModKey> listedMods = [.. state.LoadOrder.ListedOrder.Select(mod => mod.ModKey)];
        // enumerate all NAVI contexts
        HashSet<ModKey> naviMods =
        [
            .. state.LoadOrder.PriorityOrder.NavigationMeshInfoMap().WinningContextOverrides()
                .Select(context => context.ModKey)
        ];

        var checkedDoors = new Dictionary<FormKey, ModKey>();
        Dictionary<FormKey, List<string>> navmeshOutput = [];
        Dictionary<FormKey, ModKey> navmeshHomes = [];
        foreach (var navmesh in state.LoadOrder.PriorityOrder.NavigationMesh()
                     .WinningContextOverrides(state.LinkCache))
        {
            // record location of the winning Navmesh to assist in patch merge partitioning
            if (!_navmByMod.ContainsKey(navmesh.ModKey))
            {
                _navmByMod[navmesh.ModKey] = new();
                // check that this plugin has a NAVI record
                _navmByMod.TryGetValue(navmesh.ModKey, out var modInfo);
                modInfo.hasNAVI = naviMods.Contains(navmesh.ModKey);
                _navmByMod[navmesh.ModKey] = modInfo;
            }

            var myLocations = _navmByMod[navmesh.ModKey];
            if (navmesh.Record.Data.Cell.TryResolve(state.LinkCache, out var cellContext))
            {
                if (cellContext.Flags.HasFlag(Cell.Flag.IsInteriorCell))
                {
                    myLocations.hasIndoorCell = true;
                }
                else if (cellLookup.TryGetValue(cellContext.FormKey, out var worldspace))
                {
                    myLocations.worldspaces.TryAdd(worldspace.FormKey, worldspace.EditorID);
                }
            }

            List<string> thisOutput = [];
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
                        }
                        else if (checkedDoors.TryGetValue(door.DoorReference.FormKey, out var existingDoor))
                        {
                            thisOutput.Add(String.Format(
                                $"Door link {door.DoorReference.FormKey} in {navmesh.ModKey} already seen in {existingDoor}"));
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
                                }
                                else if (doorNavmesh.Navmesh.FormKey != navmesh.Record.FormKey)
                                {
                                    thisOutput.Add(String.Format(
                                        $"DOOR {door.DoorReference.FormKey} in {navmesh.ModKey} links to {doorNavmesh.Navmesh.FormKey} via REFR {placedDoor.FormKey}"));
                                }
                                else if (doorNavmesh.TriangleIndex != door.Triangle)
                                {
                                    thisOutput.Add(String.Format(
                                        $"DOOR {door.DoorReference.FormKey} in {navmesh.ModKey} at triangle {door.Triangle} uses {doorNavmesh.TriangleIndex} in REFR {placedDoor.FormKey}"));
                                }
                            }
                            else
                            {
                                thisOutput.Add(String.Format(
                                    $"No Placed DOOR found for link {door.DoorReference.FormKey} in {navmesh.ModKey}"));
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
                                if (listedMods.IndexOf(door.ModKey) > listedMods.IndexOf(context.ModKey))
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
                                thisOutput.Add(String.Format(
                                    $"Door link {door} in {context.ModKey} missing from {navmesh.ModKey}"));
                            }
                        }
                    }
                }
            }

            if (thisOutput.Count > 0)
            {
                navmeshOutput[navmesh.Record.FormKey] = thisOutput;
                navmeshHomes[navmesh.Record.FormKey] = navmesh.ModKey;
            }
        }

        foreach (var kvp in navmeshOutput)
        {
            Console.WriteLine(
                $"NAVM {kvp.Key} last overridden by {navmeshHomes[kvp.Key]} has {kvp.Value.Count} issues:");
            foreach (var issue in kvp.Value)
            {
                Console.WriteLine($"  {issue}");
            }
        }

        foreach (var locations in _navmByMod)
        {
            if (locations.Value.hasIndoorCell)
            {
                Console.WriteLine($"Mod {locations.Key} has NAVM records in indoor cells");
            }
            if (!locations.Value.hasNAVI)
            {
                Console.WriteLine($"Mod {locations.Key} has NAVM records but no NAVI - resave in Creation Kit");
            }
            foreach (var worldspace in locations.Value.worldspaces)
            {
                Console.WriteLine(
                    $"Mod {locations.Key} has NAVM records in worldspace: {worldspace.Key}/{worldspace.Value}");
            }
        }
    }
}
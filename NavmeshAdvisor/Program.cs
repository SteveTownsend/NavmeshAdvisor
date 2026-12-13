using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout3;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Synthesis;

namespace NavmeshAdvisor;

public class Program
{
    public static async Task<int> Main(string[] args)
    {
        return await SynthesisPipeline.Instance
            .AddPatch<IFallout3Mod, IFallout3ModGetter>(RunPatch)
            .AddPatch<ISkyrimMod, ISkyrimModGetter>(RunPatch)
            .SetTypicalOpen(GameRelease.Fallout3, "NavmeshAdvisor.esp")
            .Run(args);
    }

    public static void RunPatch(IPatcherState<IFallout3Mod, IFallout3ModGetter> state)
    {
        Fallout3.Patcher.RunPatch(state);
    }

    public static void RunPatch(IPatcherState<ISkyrimMod, ISkyrimModGetter> state)
    {
        Skyrim.Patcher.RunPatch(state);
    }
}
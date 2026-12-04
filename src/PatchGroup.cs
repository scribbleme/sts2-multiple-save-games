using System.Reflection;
using HarmonyLib;

namespace MultipleSaveGames;

internal sealed class PatchGroup(string owner)
{
    private readonly Harmony harmony = new(owner);
    private readonly List<(MethodInfo Target, MethodInfo Patch, HarmonyPatchType Kind)> hooks = new();

    internal void Add(MethodInfo original, Type patchType, string patchName, HarmonyPatchType kind)
    {
        var patch = AccessTools.DeclaredMethod(patchType, patchName) ?? throw new MissingMethodException(patchType.Name, patchName);
        hooks.Add((original, patch, kind));
    }

    internal void Install()
    {
        var originals = hooks.Select(h => h.Target).Distinct().ToArray();
        if (originals.Any(t => Harmony.GetPatchInfo(t)?.Owners.Contains(owner) == true))
            throw new InvalidOperationException($"Patch owner {owner} already installed");
        try
        {
            foreach (var target in originals)
            {
                var set = hooks.Where(h => h.Target == target).ToArray();
                HarmonyMethod? Get(HarmonyPatchType kind) => set.SingleOrDefault(h => h.Kind == kind).Patch is { } p ? new(p) : null;
                harmony.Patch(target, Get(HarmonyPatchType.Prefix), Get(HarmonyPatchType.Postfix), Get(HarmonyPatchType.Transpiler));
                var info = Harmony.GetPatchInfo(target);
                foreach (var hook in set)
                {
                    var patches = hook.Kind switch {
                        HarmonyPatchType.Prefix => info.Prefixes, HarmonyPatchType.Postfix => info.Postfixes, _ => info.Transpilers };
                    NativeApi.Require(patches.Count(p => p.owner == owner && p.PatchMethod == hook.Patch) == 1, $"{owner} {target}");
                }
            }
        }
        catch
        {
            var errors = new List<Exception>();
            foreach (var target in originals.Reverse())
            {
                try
                {
                    if (Harmony.GetPatchInfo(target)?.Owners.Contains(owner) != true) continue;
                    harmony.Unpatch(target, HarmonyPatchType.All, owner);
                    NativeApi.Require(Harmony.GetPatchInfo(target)?.Owners.Contains(owner) != true, $"rollback {target}");
                }
                catch (Exception e) { errors.Add(e); }
            }
            if (errors.Count != 0) throw new AggregateException($"Incomplete rollback of {owner}", errors);
            throw;
        }
    }
}

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using ImprovedGarrisons.CoopIntegration.Protocol;
using ImprovedGarrisons.SaveSystem;
using ImprovedGarrisons.SaveSystem.SaveData.DataTypes;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace ImprovedGarrisons.CoopRuntimeContract;

public static partial class ContractRunner
{
    private const string CompatHarmonyId = "coodsz.igcoopcompat";
    private const string CompatAssemblyEnvironment = "IG_COOP_COMPAT_DLL";

    private sealed record OwnershipOutcome(bool LoadKeptSettings, bool SameClanKeptSettings, bool CrossClanHasDefaults, bool CrossClanMarkedDirty);

    // Coop v0.1.8's dedicated server enables the community "Improved Garrisons Coop Compat" module whenever IG is on.
    // Both patch GarrisonBehavior.InitializeSettlements and onSettlementOwnerChanged; IG's rules must hold either way.
    private static void RunCompatCoexistenceTests()
    {
        string compatPath = Environment.GetEnvironmentVariable(CompatAssemblyEnvironment)
            ?? RepositoryPath("VanillaModuleFiles", "DedicatedServer.IGCoopCompat", "bin", "Win64_Shipping_Server", "DedicatedServer.IGCoopCompat.dll");
        if (!File.Exists(compatPath))
        {
            Console.WriteLine("SKIP CompatCoexistence: compat module not found at " + compatPath + " (set " + CompatAssemblyEnvironment + ")");
            return;
        }

        Type patches = typeof(ConfigRequest).Assembly.GetType("ImprovedGarrisons.CoopIntegration.Patching.ClientServerPatches", true)!;
        MethodInfo ownerChanged = typeof(GarrisonBehavior).GetMethod("onSettlementOwnerChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo initialize = typeof(GarrisonBehavior).GetMethod("InitializeSettlements", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Harmony ig = new("ig-contract-compat-coexistence");
        Harmony compatHarmony = new(CompatHarmonyId);
        Type registry = typeof(ConfigRequest).Assembly.GetType("ImprovedGarrisons.CoopIntegration.Persistence.ServerClanRegistry", true)!;
        HashSet<string> registeredClans = (HashSet<string>)registry.GetField("ClanIds", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        using SettingsTownFixture fixture = new();
        bool clanWasRegistered = registeredClans.Contains(fixture.Clan.StringId);
        try
        {
            Common.ModInformation.IsServer = true;
            registeredClans.Add(fixture.Clan.StringId);
            ig.Patch(typeof(GarrisonBehavior).GetMethod("GetTownSettings")!, prefix: new HarmonyMethod(patches.GetMethod("ServerTownSettingsPrefix")!));

            // The compat module's own entry point, applied before IG's patches: the order in which IG would lose without priorities.
            Assembly compat = (AssemblyLoadContext.GetLoadContext(typeof(Main).Assembly) ?? AssemblyLoadContext.Default).LoadFromAssemblyPath(compatPath);
            compat.GetType("ImprovedGarrisonsCoopCompat.Server", true)!.GetField("_known", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, true);
            string compatLog = CaptureConsole(() => compat.GetType("ImprovedGarrisonsCoopCompat.Hooks", true)!
                .GetMethod("TryApply", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, new object[] { true }));
            Assert(compatLog.Contains("[IGCoopCompat] ready (3 of 4 hooks)", StringComparison.Ordinal)
                && compatLog.Contains("CoopModPatch IGBridge.Execute not found", StringComparison.Ordinal),
                "The compat module did not attach to IG's three methods as the install guide describes: " + compatLog);

            object?[] counts = { ig, 0, 0 };
            patches.GetMethod("PatchSettingsOwnership", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, counts);
            Assert((int)counts[1]! == 3 && (int)counts[2]! == 0, "IG's settings ownership hooks did not all attach beside the compat module.");

            foreach (MethodInfo shared in new[] { ownerChanged, initialize })
            {
                Patches info = Harmony.GetPatchInfo(shared)!;
                Patch igPrefix = info.Prefixes.Single(patch => patch.owner == ig.Id);
                Patch compatPrefix = info.Prefixes.Single(patch => patch.owner == CompatHarmonyId);
                Assert(igPrefix.priority == Priority.First && igPrefix.priority > compatPrefix.priority,
                    "IG's prefix on " + shared.Name + " does not run before the compat module's.");
            }
            Assert(Harmony.GetPatchInfo(ownerChanged)!.Postfixes.Single(patch => patch.owner == ig.Id).priority == Priority.Last,
                "IG's ownership postfix does not run last.");

            string together = string.Empty;
            OwnershipOutcome withCompat = default!;
            together = CaptureConsole(() => withCompat = RunOwnershipScenario(fixture, ownerChanged, initialize));
            compatHarmony.UnpatchAll(CompatHarmonyId);
            OwnershipOutcome alone = RunOwnershipScenario(fixture, ownerChanged, initialize);

            OwnershipOutcome expected = new(true, true, true, true);
            Assert(withCompat == expected, "With the compat module on, IG's settings rules broke: " + withCompat);
            Assert(alone == expected, "With the compat module off, IG's settings rules broke: " + alone);
            string compatCleared = together.Contains("cleared the Improved Garrisons settings", StringComparison.Ordinal)
                ? "the compat module cleared the moved town and IG restored its new owner's defaults"
                : "the compat module left the moved town alone";
            Console.WriteLine("PASS CompatCoexistence: IG's prefixes run first, load keeps settings, same-clan keeps, cross-clan resets to the new owner's defaults (" + compatCleared + "); identical without the compat module");
        }
        finally
        {
            compatHarmony.UnpatchAll(CompatHarmonyId);
            ig.UnpatchAll(ig.Id);
            if (!clanWasRegistered)
            {
                registeredClans.Remove(fixture.Clan.StringId);
            }
        }
    }

    private static OwnershipOutcome RunOwnershipScenario(SettingsTownFixture fixture, MethodInfo ownerChanged, MethodInfo initialize)
    {
        const string key = "Surplus Settings Town";
        FieldInfo dirty = typeof(ConfigRequest).Assembly.GetType("ImprovedGarrisons.CoopIntegration.Persistence.SettingsStateStore", true)!
            .GetField("_force", BindingFlags.NonPublic | BindingFlags.Static)!;
        GarrisonSettings saved = new();
        Main.GarrisonBehavior.SettlementSettingsData[key] = saved;

        initialize.Invoke(Main.GarrisonBehavior, null);
        bool loadKept = Main.GarrisonBehavior.SettlementSettingsData.TryGetValue(key, out GarrisonSettings? afterLoad) && ReferenceEquals(afterLoad, saved);

        Hero newOwner = (Hero)RuntimeHelpers.GetUninitializedObject(typeof(Hero));
        Hero oldOwner = (Hero)RuntimeHelpers.GetUninitializedObject(typeof(Hero));
        SettingsSetField(newOwner, "_clan", fixture.Clan);
        SettingsSetField(oldOwner, "_clan", fixture.Clan);
        ownerChanged.Invoke(Main.GarrisonBehavior, new object?[]
            { fixture.Settlement, false, newOwner, oldOwner, null, default(ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail) });
        bool sameClanKept = Main.GarrisonBehavior.SettlementSettingsData.TryGetValue(key, out GarrisonSettings? afterSameClan) && ReferenceEquals(afterSameClan, saved);

        Clan otherClan = (Clan)RuntimeHelpers.GetUninitializedObject(typeof(Clan));
        otherClan.StringId = "compat-previous-owner-clan";
        SettingsSetField(oldOwner, "_clan", otherClan);
        dirty.SetValue(null, false);
        ownerChanged.Invoke(Main.GarrisonBehavior, new object?[]
            { fixture.Settlement, false, newOwner, oldOwner, null, default(ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail) });
        bool crossClanDefaults = Main.GarrisonBehavior.SettlementSettingsData.TryGetValue(key, out GarrisonSettings? afterTransfer)
            && afterTransfer != null && !ReferenceEquals(afterTransfer, saved) && afterTransfer is not NPCGarrisonSettings;
        return new OwnershipOutcome(loadKept, sameClanKept, crossClanDefaults, (bool)dirty.GetValue(null)!);
    }

    // The worker runs from tests/coop-runtime-contract/bin/<config>/<tfm>/ whatever the caller's working directory.
    private static string RepositoryPath(params string[] parts)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "build", "ImprovedGarrisons.sln")))
            {
                return Path.Combine(new[] { directory.FullName }.Concat(parts).ToArray());
            }
        }

        throw new DirectoryNotFoundException("The repository root was not found above " + AppContext.BaseDirectory);
    }

    private static string CaptureConsole(Action action)
    {
        TextWriter previous = Console.Out;
        using StringWriter capture = new();
        Console.SetOut(capture);
        try
        {
            action();
        }
        finally
        {
            Console.SetOut(previous);
        }

        return capture.ToString();
    }
}

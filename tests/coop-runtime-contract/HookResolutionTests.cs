using System.Reflection;
using System.Runtime.Loader;
using GameInterface.Registry.Auto;
using HarmonyLib;
using ImprovedGarrisons.CoopIntegration.Protocol;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace ImprovedGarrisons.CoopRuntimeContract;

public static partial class ContractRunner
{
    private enum HookKind
    {
        Type,
        Method,
        Field,
        Property,
        Constructor
    }

    private sealed record HookTarget(string TypeName, HookKind Kind, string Member = "", string[]? Parameters = null)
    {
        public string Name => Kind == HookKind.Type ? TypeName : TypeName + "." + Member;
    }

    private const BindingFlags AnyMember = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    // Every type or member the shipped DLLs name in text instead of binding at compile time.
    private static readonly HookTarget[] ByNameHooks =
    {
        // Bootstrap: activates the mod and runtime, then forwards the lifecycle by name.
        new("ImprovedGarrisons.Main", HookKind.Type),
        new("ImprovedGarrisons.CoopIntegration.Runtime.IntegrationRuntime", HookKind.Method, "Initialize"),
        new("ImprovedGarrisons.CoopIntegration.Runtime.IntegrationRuntime", HookKind.Method, "Tick"),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnSubModuleLoad", Array.Empty<string>()),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnSubModuleUnloaded", Array.Empty<string>()),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnApplicationTick", new[] { "System.Single" }),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnBeforeInitialModuleScreenSetAsRoot", Array.Empty<string>()),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnGameStart", new[] { "TaleWorlds.Core.Game", "TaleWorlds.Core.IGameStarter" }),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnGameLoaded", new[] { "TaleWorlds.Core.Game", "System.Object" }),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnCampaignStart", new[] { "TaleWorlds.Core.Game", "System.Object" }),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnGameInitializationFinished", new[] { "TaleWorlds.Core.Game" }),
        new("ImprovedGarrisons.Main", HookKind.Method, "OnGameEnd", new[] { "TaleWorlds.Core.Game" }),

        // Coop internals used to wait for and repair Coop's native MobileParty registry.
        new("GameInterface.Services.MobileParties.MobilePartyRegistry", HookKind.Constructor),
        new("GameInterface.Registry.Auto.LifetimePatches`1", HookKind.Method, "CreatePrefix"),

        // Improved Garrisons internals the Coop integration reads or calls by name.
        new("ImprovedGarrisons.SaveSystem.SaveData.DataManipulationManager.RecruitmentSettings", HookKind.Field, "_recruiterTown"),
        new("ImprovedGarrisons.SaveSystem.SaveData.DataManipulationManager.RecruitmentSettings", HookKind.Field, "_cultureToRecruitFromForNewRecruiter"),
        new("ImprovedGarrisons.SaveSystem.SaveData.DataManipulationManager.RecruitmentSettings", HookKind.Field, "_amountToRecruitForNewRecruiter"),
        new("ImprovedGarrisons.AI.AIManagers.MobileGarrisonManager", HookKind.Property, "MobileGarrisons"),
        new("ImprovedGarrisons.AI.AIManagers.GarrisonRecruiterPartyManager", HookKind.Property, "GarrisonRecruiterParties"),
        new("ImprovedGarrisons.AI.AIManagers.TransferPartyManager", HookKind.Property, "TransferParties"),
        new("ImprovedGarrisons.AI.AIManagers.VillageRecruitPartyManager", HookKind.Property, "VillageRecruitParties"),
        new("ImprovedGarrisons.SaveSystem.Configuration.ConfigManager", HookKind.Property, "Instance"),
        new("ImprovedGarrisons.SaveSystem.Configuration.ConfigManager", HookKind.Property, "Config"),
        new("ImprovedGarrisons.ActivityLogging.ActivityLog", HookKind.Property, "DailyRecruits"),
        new("ImprovedGarrisons.ActivityLogging.ActivityLog", HookKind.Property, "DailyUpgrades"),
        new("ImprovedGarrisons.ActivityLogging.ActivityLog", HookKind.Property, "DailyPrisonerTurnover"),
        new("ImprovedGarrisons.ActivityLogging.ActivityLog", HookKind.Property, "WeeklyRecruits"),
        new("ImprovedGarrisons.ActivityLogging.ActivityLog", HookKind.Property, "WeeklyUpgrades"),
        new("ImprovedGarrisons.ActivityLogging.ActivityLog", HookKind.Property, "WeeklyPrisonerTurnover"),
        new("ImprovedGarrisons.SaveSystem.SaveData.DataManipulationManager.ManagementSettings", HookKind.Method, "CopyGarrisonSettings"),
        new("ImprovedGarrisons.SaveSystem.SaveData.DataManipulationManager.ManagementSettings", HookKind.Method, "CopyToAllCastles"),
        new("ImprovedGarrisons.SaveSystem.SaveData.DataManipulationManager.ManagementSettings", HookKind.Method, "CopyToAllTowns"),
        new("ImprovedGarrisons.SaveSystem.GarrisonBehavior", HookKind.Method, "SetAllAutomatedGarrisons"),

        // Game internals Improved Garrisons calls by name, with the argument types it passes.
        new("TaleWorlds.CampaignSystem.MapEvents.MapEventSide", HookKind.Method, "AddNearbyPartyToPlayerMapEvent", new[] { "TaleWorlds.CampaignSystem.Party.MobileParty" }),
        new("TaleWorlds.CampaignSystem.Party.MobileParty", HookKind.Method, "RemoveParty", Array.Empty<string>()),
        new("TaleWorlds.CampaignSystem.CampaignBehaviors.RecruitmentCampaignBehavior", HookKind.Method, "GetRecruitVolunteerFromIndividual",
            new[] { "TaleWorlds.CampaignSystem.Party.MobileParty", "TaleWorlds.CampaignSystem.CharacterObject", "TaleWorlds.CampaignSystem.Hero", "System.Int32" }),
        new("TaleWorlds.Library.PlatformFileHelperPC", HookKind.Property, "DocumentsPath")
    };

    private static void RunHookResolutionTests()
    {
        LoadHookAssemblies();

        List<string> missing = ResolveHooks(ByNameHooks);
        Assert(missing.Count == 0, "By-name hooks no longer resolve: " + string.Join(", ", missing));

        HookTarget misspelled = new("ImprovedGarrisons.AI.AIManagers.MobileGarrisonManager", HookKind.Property, "MobileGarisons");
        HookTarget wrongArguments = new("TaleWorlds.CampaignSystem.MapEvents.MapEvent", HookKind.Method, "AddInvolvedPartyInternal", PartyBaseAndSide);
        List<string> broken = ResolveHooks(new[] { ByNameHooks[0], misspelled, wrongArguments });
        string[] expectedBroken = { misspelled.Name, wrongArguments.Name };
        Assert(broken.SequenceEqual(expectedBroken),
            "The hook check did not name exactly the broken entries: " + string.Join(", ", broken));
        Console.WriteLine("PASS HookResolution: " + ByNameHooks.Length + " by-name hooks resolve; a misspelled name and wrong argument types are reported by name");
    }

    // Runs the shipped patch installer last, because its patches stay applied for the rest of the process.
    private static void RunHarmonyTargetResolutionTest()
    {
        Type patches = typeof(ConfigRequest).Assembly.GetType("ImprovedGarrisons.CoopIntegration.Patching.ClientServerPatches", true)!;
        Type log = typeof(ConfigRequest).Assembly.GetType("ImprovedGarrisons.CoopIntegration.Runtime.IntegrationLog", true)!;
        Harmony capture = new("improvedgarrisons.tests.hook.capture");
        CapturedLogLines.Clear();
        MethodInfo warning = log.GetMethod("Warning", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo information = log.GetMethod("Information", BindingFlags.Public | BindingFlags.Static)!;
        HarmonyMethod captureLine = new(typeof(ContractRunner).GetMethod(nameof(CaptureLogLinePrefix), BindingFlags.Static | BindingFlags.NonPublic)!);
        capture.Patch(warning, prefix: captureLine);
        capture.Patch(information, prefix: captureLine);
        try
        {
            patches.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
        }
        finally
        {
            capture.UnpatchAll(capture.Id);
        }

        string[] failures = CapturedLogLines
            .Where(line => line.StartsWith("patch target unavailable:", StringComparison.Ordinal) || line.StartsWith("patch failed:", StringComparison.Ordinal))
            .ToArray();
        Assert(failures.Length == 0, "Harmony patch targets did not attach: " + string.Join(" | ", failures));
        string? armed = CapturedLogLines.FirstOrDefault(line => line.StartsWith("runtime patches armed:", StringComparison.Ordinal));
        Assert(armed != null && armed.EndsWith(" 0 unavailable", StringComparison.Ordinal),
            "The patch installer did not report every target attached: " + (armed ?? "no summary line"));
        Console.WriteLine("PASS HookResolution: Harmony " + armed);
    }

    private static readonly List<string> CapturedLogLines = new();

    // The arguments v1.4.8-era code passed to MapEvent.AddInvolvedPartyInternal, which takes a MapEventParty.
    private static readonly string[] PartyBaseAndSide = { "TaleWorlds.CampaignSystem.Party.PartyBase", "TaleWorlds.Core.BattleSideEnum" };

    private static bool CaptureLogLinePrefix(string message)
    {
        CapturedLogLines.Add(message);
        return false;
    }

    private static void LoadHookAssemblies()
    {
        AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(Main).Assembly) ?? AssemblyLoadContext.Default;
        _ = typeof(Campaign).Assembly;
        _ = typeof(Game).Assembly;
        _ = typeof(TaleWorlds.Library.Common).Assembly;
        _ = typeof(IAutoRegistryFactory).Assembly;
        _ = typeof(MobileParty).Assembly;
        _ = typeof(ConfigRequest).Assembly;
        if (!AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "ImprovedGarrisons.CoopBootstrap"))
        {
            context.LoadFromAssemblyName(new AssemblyName("ImprovedGarrisons.CoopBootstrap"));
        }
    }

    private static List<string> ResolveHooks(IEnumerable<HookTarget> targets)
    {
        List<string> missing = new();
        foreach (HookTarget target in targets)
        {
            if (!Resolves(target))
            {
                missing.Add(target.Name);
            }
        }

        return missing;
    }

    private static bool Resolves(HookTarget target)
    {
        Type? type = AccessTools.TypeByName(target.TypeName);
        if (type == null)
        {
            return false;
        }

        switch (target.Kind)
        {
            case HookKind.Type:
                return true;
            case HookKind.Constructor:
                return type.GetConstructors(AnyMember).Length > 0;
            case HookKind.Field:
                return type.GetField(target.Member, AnyMember) != null;
            case HookKind.Property:
                return type.GetProperty(target.Member, AnyMember) != null;
            case HookKind.Method:
                return type.GetMethods(AnyMember).Any(method => method.Name == target.Member && ParametersMatch(method, target.Parameters));
            default:
                return false;
        }
    }

    private static bool ParametersMatch(MethodInfo method, string[]? expected)
    {
        if (expected == null)
        {
            return true;
        }

        ParameterInfo[] actual = method.GetParameters();
        return actual.Length == expected.Length
            && actual.Zip(expected, (parameter, name) => parameter.ParameterType.FullName == name).All(match => match);
    }
}

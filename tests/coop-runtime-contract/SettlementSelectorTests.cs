using System.Reflection;
using System.Runtime.CompilerServices;
using Common;
using HarmonyLib;
using ImprovedGarrisons.CoopIntegration.Protocol;
using ImprovedGarrisons.ImprovedGarrisonsUI;
using ImprovedGarrisons.Menu;
using ImprovedGarrisons.SaveSystem.SaveData.DataTypes;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace ImprovedGarrisons.CoopRuntimeContract;

public static partial class ContractRunner
{
    private sealed record SelectorCase(string Name, Settlement? Current, Settlement? LastEdited, int Expected);

    private static void RunSettlementSelectorTests()
    {
        Clan player = ScopingClan("selector-player-clan");
        Clan rival = ScopingClan("selector-rival-clan");
        Settlement alpha = SelectorTown("Alpha Town", "selector-alpha", player);
        Settlement beta = SelectorTown("Beta Castle", "selector-beta", player);
        Settlement gamma = SelectorTown("Gamma Town", "selector-gamma", player);
        Settlement foreign = SelectorTown("Foreign Town", "selector-foreign", rival);
        Settlement lost = SelectorTown("Lost Castle", "selector-lost", rival);
        Settlement twinA = SelectorTown("Twin Town", "selector-twin-a", player);
        Settlement twinB = SelectorTown("Twin Town", "selector-twin-b", player);
        List<Settlement> owned = new() { alpha, beta, gamma };

        SelectorCase[] cases =
        {
            new("inside an owned town", beta, gamma, 1),
            new("inside a town you do not own, after editing Gamma", foreign, gamma, 2),
            new("inside a town you do not own, nothing edited yet", foreign, null, 0),
            new("on the map after editing Beta", null, beta, 1),
            new("first open on the map", null, null, 0),
            new("last edited town lost to another clan", null, lost, 0),
            new("last edited town still listed but now owned by another clan", null, RetakenBy(gamma, rival), 0),
        };
        foreach (SelectorCase test in cases)
        {
            int actual = SettlementSelectorRules.ChooseStartIndex(owned, test.Current, test.LastEdited, player);
            Assert(actual == test.Expected, "Selector start, " + test.Name + ": expected entry " + test.Expected + ", got " + actual + ".");
        }
        Assert(SettlementSelectorRules.ChooseStartIndex(new List<Settlement>(), alpha, beta, player) == -1,
            "An empty settlement list produced a selection.");
        Assert(SettlementSelectorRules.ChooseStartIndex(new List<Settlement> { twinA, twinB }, twinB, null, player) == 1,
            "Two towns with the same display name were confused; the selector must match by settlement id.");

        TestSelectorViewModelKeepsSelectionAndEditedTownTogether(player, alpha, beta, gamma, foreign);
        Console.WriteLine("PASS SettlementSelector: current owned town, last edited, B after editing B, first on first open, first remaining after a loss; the selected entry and edited town always match");
    }

    private static void TestSelectorViewModelKeepsSelectionAndEditedTownTogether(Clan player, Settlement alpha, Settlement beta, Settlement gamma, Settlement foreign)
    {
        using SettingsTownFixture fixture = new();
        PropertyInfo campaignProperty = typeof(Campaign).GetProperty("Current", BindingFlags.Public | BindingFlags.Static)!;
        object? previousCampaign = campaignProperty.GetValue(null);
        try
        {
            Campaign campaign = (Campaign)RuntimeHelpers.GetUninitializedObject(typeof(Campaign));
            CampaignObjectManager objects = (CampaignObjectManager)RuntimeHelpers.GetUninitializedObject(typeof(CampaignObjectManager));
            typeof(CampaignObjectManager).GetProperty("Settlements")!.SetValue(objects, new MBList<Settlement> { alpha, foreign, beta, gamma });
            typeof(Campaign).GetProperty("CampaignObjectManager")!.SetValue(campaign, objects);
            campaignProperty.SetValue(null, campaign);
            Main.GarrisonBehavior.SettlementSettingsData.Clear();
            foreach (Settlement settlement in new[] { alpha, beta, gamma })
            {
                Main.GarrisonBehavior.SettlementSettingsData[settlement.Name.ToString()] = new GarrisonSettings();
            }

            ImprovedGarrisonsUIVM view = (ImprovedGarrisonsUIVM)RuntimeHelpers.GetUninitializedObject(typeof(ImprovedGarrisonsUIVM));
            FieldInfo listField = typeof(ImprovedGarrisonsUIVM).GetField("_selectorSettlements", BindingFlags.Instance | BindingFlags.NonPublic)!;
            listField.SetValue(view, new List<Settlement>());
            MethodInfo rebuild = typeof(ImprovedGarrisonsUIVM).GetMethod("RebuildSettlementSelector", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo apply = typeof(ImprovedGarrisonsUIVM).GetMethod("ApplySelection", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo selectorField = typeof(ImprovedGarrisonsUIVM).GetField("_playerSettlementsSelector", BindingFlags.Instance | BindingFlags.NonPublic)!;

            void Open(Settlement? current, string expected, string when)
            {
                rebuild.Invoke(view, new object?[] { current, player, false });
                object selector = selectorField.GetValue(view)!;
                object? item = selector.GetType().GetMethod("GetCurrentItem")!.Invoke(selector, null);
                string selected = (string?)item?.GetType().GetProperty("StringItem")!.GetValue(item) ?? "(none)";
                string edited = Main.GarrisonBehavior.CurrentTownForSettings?.Name?.ToString() ?? "(none)";
                Assert(selected == expected && edited == expected,
                    "Opening " + when + " selected '" + selected + "' while editing '" + edited + "'; both should be '" + expected + "'.");
            }

            Main.GarrisonBehavior.CurrentTownForSettings = null;
            Open(null, "Alpha Town", "on the map the first time");
            Open(beta, "Beta Castle", "inside Beta Castle");
            Open(foreign, "Beta Castle", "inside a foreign town after editing Beta Castle");

            apply.Invoke(view, new object[] { 2 });
            Assert(Main.GarrisonBehavior.CurrentTownForSettings == gamma.Town, "Choosing the third entry did not edit Gamma Town.");
            Open(null, "Gamma Town", "on the map after choosing Gamma Town");

            // The real menu entry from a foreign town keeps the last edited town; from an owned town it edits that town.
            MainMenu.SelectTownForMenu(Main.GarrisonBehavior, foreign, playerOwnsSettlement: false);
            Assert(Main.GarrisonBehavior.CurrentTownForSettings == gamma.Town, "Opening IG from a foreign town's menu discarded the last edited town.");
            Open(foreign, "Gamma Town", "from a foreign town's menu after editing Gamma Town");
            MainMenu.SelectTownForMenu(Main.GarrisonBehavior, beta, playerOwnsSettlement: true);
            Open(beta, "Beta Castle", "from Beta Castle's own menu");
            MainMenu.SelectTownForMenu(Main.GarrisonBehavior, gamma, playerOwnsSettlement: true);

            TestSettingsSyncRefreshesTheSettlementList(gamma);
            // What RefreshSettlementList rebuilds with: no current town, so the edited town is kept while listed.
            Open(null, "Alpha Town", "after the sync removed Gamma Town");
        }
        finally
        {
            campaignProperty.SetValue(null, previousCampaign);
        }
    }

    // A Coop client skips its own ownership handlers, so the authoritative settings sync must refresh the dropdown
    // when it adds or removes a town, and leave it alone when the list is unchanged.
    private static void TestSettingsSyncRefreshesTheSettlementList(Settlement gamma)
    {
        Type store = typeof(ConfigRequest).Assembly.GetType("ImprovedGarrisons.CoopIntegration.Persistence.SettingsStateStore", true)!;
        FieldInfo remoteRevision = store.GetField("_remoteRevision", BindingFlags.NonPublic | BindingFlags.Static)!;
        PropertyInfo revision = store.GetProperty("Revision", BindingFlags.Public | BindingFlags.Static)!;
        object? previousRemote = remoteRevision.GetValue(null);
        object? previousRevision = revision.GetValue(null);
        bool previousServer = ModInformation.IsServer;
        Harmony harmony = new("improvedgarrisons.tests.selector.sync");
        harmony.Patch(typeof(UIManager).GetMethod(nameof(UIManager.RefreshSettlementList))!,
            prefix: new HarmonyMethod(typeof(ContractRunner).GetMethod(nameof(CountSettlementListRefresh), BindingFlags.Static | BindingFlags.NonPublic)!));
        try
        {
            ModInformation.IsServer = false;
            SettlementListRefreshes = 0;
            Dictionary<string, GarrisonSettings> data = Main.GarrisonBehavior.SettlementSettingsData;
            GarrisonSettings removed = data[gamma.Name.ToString()];
            data.Remove(gamma.Name.ToString());
            string withoutGamma = (string)store.GetMethod("BuildSettingsText")!.Invoke(null, new object?[] { null })!;
            data[gamma.Name.ToString()] = removed;
            MethodInfo applyState = store.GetMethod("ApplyState", BindingFlags.Public | BindingFlags.Static)!;

            applyState.Invoke(null, new object[] { withoutGamma, string.Empty, 1_000_000L });
            Assert(!data.ContainsKey(gamma.Name.ToString()) && SettlementListRefreshes == 1,
                "A settings sync that removed Gamma Town did not refresh the settlement dropdown.");
            applyState.Invoke(null, new object[] { withoutGamma, string.Empty, 1_000_001L });
            Assert(SettlementListRefreshes == 1, "A settings sync with an unchanged town list rebuilt the dropdown.");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            remoteRevision.SetValue(null, previousRemote);
            revision.SetValue(null, previousRevision);
            ModInformation.IsServer = previousServer;
        }
    }

    private static int SettlementListRefreshes;

    private static bool CountSettlementListRefresh()
    {
        SettlementListRefreshes++;
        return false;
    }

    private static Clan ScopingClan(string id)
    {
        Clan clan = (Clan)RuntimeHelpers.GetUninitializedObject(typeof(Clan));
        clan.StringId = id;
        return clan;
    }

    private static Settlement SelectorTown(string name, string id, Clan owner)
    {
        (Settlement settlement, Clan _) = ScopingTown(name, owner.StringId, id);
        SettingsSetField(settlement.Town, "_ownerClan", owner);
        return settlement;
    }

    private static Settlement RetakenBy(Settlement settlement, Clan newOwner)
    {
        Settlement copy = SelectorTown(settlement.Name.ToString(), settlement.StringId, newOwner);
        return copy;
    }
}

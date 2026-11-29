using System.Reflection;
using System.Runtime.CompilerServices;
using ImprovedGarrisons.ImprovedGarrisonsUI;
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

            Main.GarrisonBehavior.SettlementSettingsData.Remove("Gamma Town");
            Open(null, "Alpha Town", "after Gamma Town was lost");
        }
        finally
        {
            campaignProperty.SetValue(null, previousCampaign);
        }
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

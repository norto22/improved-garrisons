using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using ImprovedGarrisons.ActivityLogging;
using ImprovedGarrisons.AI.AIManagers;
using ImprovedGarrisons.Models;
using ImprovedGarrisons.SaveSystem.Configuration;
using ImprovedGarrisons.SaveSystem.SaveData;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ImprovedGarrisons.CoopRuntimeContract;

public static partial class ContractRunner
{
    private const float EarlierGoldChange = 1000f;
    private const float TrainingCost = 400f;
    private const float RecruitmentCost = 150f;
    private const float RecruiterCost = 90f;
    private const int GuardWage = 200;
    private const int GarrisonWage = 300;
    private const string RecruiterName = "Veron Castle recruiters";

    // Drives the real GarrisonCostModel through CalculateClanGoldChange / CalculateClanExpenses only,
    // on top of an earlier finance model, with a clan that owns Veron Castle, one guard party and one garrison.
    private static void RunGarrisonCostTests()
    {
        using SettingsTownFixture fixture = new();
        PropertyInfo campaignProperty = typeof(Campaign).GetProperty("Current", BindingFlags.Public | BindingFlags.Static)!;
        object? previousCampaign = campaignProperty.GetValue(null);
        Config previousConfig = IgConfig;
        IGSaveData? previousSave = IGSaveData.Instance;
        ActivityLogManager? previousLogs = Main.ActivityLogManager;
        PartyManager? previousParties = Main.PartyManagement;
        try
        {
            SettingsSetField(fixture.Settlement, "_name", new TextObject("Veron Castle"));
            SettingsSetField(fixture.Town, "_isCastle", true);
            Clan clan = fixture.Clan;
            SettingsSetField(clan, "_fiefsCache", new MBList<TaleWorlds.CampaignSystem.Settlements.Town> { fixture.Town });
            Hero leader = (Hero)RuntimeHelpers.GetUninitializedObject(typeof(Hero));
            leader.Gold = 50000;
            SettingsSetField(clan, "_leader", leader);

            MobileParty guard = CostParty("mobilegarrison_Veron Castle_1", clan, garrison: false);
            MobileParty garrison = CostParty("veron_castle_garrison", clan, garrison: true);
            SettingsSetField(garrison, "_currentSettlement", fixture.Settlement);

            Campaign campaign = (Campaign)RuntimeHelpers.GetUninitializedObject(typeof(Campaign));
            CampaignObjectManager objects = (CampaignObjectManager)RuntimeHelpers.GetUninitializedObject(typeof(CampaignObjectManager));
            typeof(CampaignObjectManager).GetProperty("Settlements")!.SetValue(objects, new MBList<TaleWorlds.CampaignSystem.Settlements.Settlement> { fixture.Settlement });
            SettingsSetField(objects, "_mobileParties", new MBList<MobileParty> { guard, garrison });
            typeof(Campaign).GetProperty("CampaignObjectManager")!.SetValue(campaign, objects);
            GameModels models = (GameModels)RuntimeHelpers.GetUninitializedObject(typeof(GameModels));
            typeof(GameModels).GetProperty("PartyWageModel")!.SetValue(models, new FixedWageModel());
            SettingsSetField(campaign, "_gameModels", models);
            campaignProperty.SetValue(null, campaign);

            IGSaveData.Instance = new IGSaveData();
            // Its constructor needs the game's text database; the cost model only reads ActivityLogs (IGSaveData).
            Main.ActivityLogManager = (ActivityLogManager)RuntimeHelpers.GetUninitializedObject(typeof(ActivityLogManager));
            Main.PartyManagement = new PartyManager();
            GarrisonCostModel model = new();
            model.Initialize(new EarlierFinanceModel());

            TestDailyChargeAtEachMultiplier(model, clan, guard);
            TestPreviewChangesNothing(model, clan, leader);
        }
        finally
        {
            campaignProperty.SetValue(null, previousCampaign);
            IgConfig = previousConfig;
            IGSaveData.Instance = previousSave;
            Main.ActivityLogManager = previousLogs;
            Main.PartyManagement = previousParties;
        }
    }

    private static void TestDailyChargeAtEachMultiplier(GarrisonCostModel model, Clan clan, MobileParty guard)
    {
        // The game pays wages only for the leader's party, caravans, war parties and garrisons; an IG guard party
        // is created without a party component, so IG's guard line is the guard's whole wage charge.
        Assert(guard.PartyComponent == null && guard.WarPartyComponent == null && !guard.IsGarrison && !guard.IsCaravan,
            "The guard party would also be charged by the game's own party wage loop.");

        foreach (float multiplier in new[] { 1f, 0.5f, 0f })
        {
            IgConfig = new Config { GarrisonTrainingMultiplier = multiplier, GarrisonGuardsWageMultiplier = multiplier, GarrisonWageMultiplier = 1f };
            ActivityLog log = SeedCosts();

            float charged = EarlierGoldChange - model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: true).ResultNumber;
            float expected = TrainingCost * multiplier + RecruitmentCost + RecruiterCost + GuardWage * multiplier;
            Assert(Math.Abs(charged - expected) < 0.01f,
                "At multiplier " + Text(multiplier) + " the day charged " + Text(charged) + " instead of " + Text(expected)
                + " (training x multiplier, recruitment and recruiter in full, guard wage x multiplier).");
            Assert(log.UnitUpgradeCosts == 0f && log.RecruitmentCosts == 0f && log.RecruiterCosts.Count == 0,
                "At multiplier " + Text(multiplier) + " the charged costs were not cleared.");

            float again = EarlierGoldChange - model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: true).ResultNumber;
            Assert(Math.Abs(again - GuardWage * multiplier) < 0.01f,
                "At multiplier " + Text(multiplier) + " a second charge took " + Text(again) + "; recorded costs were charged twice.");
        }
        Console.WriteLine("PASS GarrisonCost: daily charge takes training at 1/0.5/0, recruitment and recruiter costs in full, guard wages at 1/0.5/0, clears what it charged and never charges twice");
    }

    private static void TestPreviewChangesNothing(GarrisonCostModel model, Clan clan, Hero leader)
    {
        IgConfig = new Config { GarrisonTrainingMultiplier = 1f, GarrisonGuardsWageMultiplier = 1f, GarrisonWageMultiplier = 0.5f };
        ActivityLog log = SeedCosts();
        int leaderGold = leader.Gold;

        ExplainedNumber first = model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: false, includeDetails: true);
        ExplainedNumber second = model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: false, includeDetails: true);
        ExplainedNumber expenses = model.CalculateClanExpenses(clan, includeDescriptions: true);
        Assert(first.ResultNumber == second.ResultNumber, "Two previews returned different totals.");
        Assert(leader.Gold == leaderGold, "A preview changed hero gold.");
        Assert(log.UnitUpgradeCosts == TrainingCost && log.RecruitmentCosts == RecruitmentCost && log.RecruiterCosts[RecruiterName] == RecruiterCost,
            "A preview cleared pending costs.");
        float expected = EarlierGoldChange - TrainingCost - RecruitmentCost - RecruiterCost - GuardWage + 0.5f * GarrisonWage;
        Assert(Math.Abs(first.ResultNumber - expected) < 0.01f, "The preview total was " + Text(first.ResultNumber) + " instead of " + Text(expected) + ".");

        List<string> lines = first.GetLines().Select(line => line.name).ToList();
        string[] wanted =
        {
            "Improved Garrisons: training at Veron Castle",
            "Improved Garrisons: recruitment for Veron Castle",
            "Improved Garrisons: " + RecruiterName + " recruiting",
            "Improved Garrisons: guard wages (Veron Castle)",
            "Improved Garrisons: garrison wage discount (Veron Castle)"
        };
        foreach (string line in wanted)
        {
            Assert(lines.Contains(line), "The finance preview has no line '" + line + "'. Lines: " + string.Join(" | ", lines));
        }
        Assert(!lines.Any(line => line.Contains("finance help", StringComparison.OrdinalIgnoreCase)), "A finance line still reads 'finance help'.");
        List<string> expenseLines = expenses.GetLines().Select(line => line.name).ToList();
        Assert(expenseLines.Contains(wanted[0]) && expenseLines.Contains(wanted[1]),
            "The clan screen's expense preview does not list IG's costs.");
        Console.WriteLine("PASS GarrisonCost: preview twice keeps gold and pending costs, equal totals, plain 'Improved Garrisons: ...' lines and no 'finance help'");
    }

    private static ActivityLog SeedCosts()
    {
        ActivityLog log = new();
        log.AddUpgradeCosts(TrainingCost);
        log.AddRecruitmentCosts(RecruitmentCost);
        log.AddRecruiterCosts(RecruiterName, RecruiterCost);
        Main.ActivityLogManager.ActivityLogs["Veron Castle"] = log;
        return log;
    }

    private static MobileParty CostParty(string id, Clan clan, bool garrison)
    {
        MobileParty party = SurplusParty(TroopRoster.CreateDummyTroopRoster());
        party.StringId = id;
        party.IsActive = true;
        SettingsSetField(party, "_actualClan", clan);
        SettingsSetField(party, "<IsGarrison>k__BackingField", garrison);
        return party;
    }

    private static string Text(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private sealed class FixedWageModel : PartyWageModel
    {
        public override int MaxWagePaymentLimit => 10000;
        public override int GetCharacterWage(CharacterObject character) => 0;
        public override ExplainedNumber GetTotalWage(MobileParty mobileParty, TroopRoster troopRoster, bool includeDescriptions = false)
            => new(mobileParty.IsGarrison ? GarrisonWage : GuardWage);
        public override ExplainedNumber GetTroopRecruitmentCost(CharacterObject troop, Hero buyerHero, bool withoutItemCost = false) => new(0f);
    }
}

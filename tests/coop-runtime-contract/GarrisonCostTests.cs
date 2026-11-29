using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Autofac;
using GameInterface;
using GameInterface.Services.Clans;
using ImprovedGarrisons.ActivityLogging;
using ImprovedGarrisons.CoopIntegration.Protocol;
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
            TestDailyChargeMatchesItsPreview(model, clan);
            TestExpensePreviewNeverWithdraws(model, clan, leader);
            TestEachFiefPaysFromItsOwnLogOnly(model, clan, fixture.Town);
            TestCoopFrozenGoldChargesNothing(model, clan, leader);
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

    // What the finance tooltip shows for the day is what the day takes: a charge that scaled training or the wage
    // discount differently from its preview would fail here.
    private static void TestDailyChargeMatchesItsPreview(GarrisonCostModel model, Clan clan)
    {
        foreach (float multiplier in new[] { 1f, 0.5f, 0f })
        {
            IgConfig = new Config { GarrisonTrainingMultiplier = multiplier, GarrisonGuardsWageMultiplier = multiplier, GarrisonWageMultiplier = 0.5f };
            SeedCosts();
            ExplainedNumber preview = model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: false);
            ExplainedNumber charge = model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: true);
            Assert(Math.Abs(preview.ResultNumber - charge.ResultNumber) < 0.01f,
                "At multiplier " + Text(multiplier) + " the preview showed " + Text(preview.ResultNumber) + " but the day charged " + Text(charge.ResultNumber) + ".");
            float expected = EarlierGoldChange - TrainingCost * multiplier - RecruitmentCost - RecruiterCost - GuardWage * multiplier + 0.5f * GarrisonWage;
            Assert(Math.Abs(charge.ResultNumber - expected) < 0.01f,
                "At multiplier " + Text(multiplier) + " with a half garrison wage the day came to " + Text(charge.ResultNumber) + " instead of " + Text(expected) + ".");
            List<string> previewLines = preview.GetLines().Select(line => line.name).OrderBy(name => name).ToList();
            List<string> chargeLines = charge.GetLines().Select(line => line.name).OrderBy(name => name).ToList();
            Assert(previewLines.SequenceEqual(chargeLines),
                "At multiplier " + Text(multiplier) + " the charge's lines differ from the preview's: " + string.Join(" | ", chargeLines) + " vs " + string.Join(" | ", previewLines));
        }
        Console.WriteLine("PASS GarrisonCost: the daily charge equals its preview, line for line, at training and guard multipliers 1/0.5/0 with a half garrison wage");
    }

    // The clan screen's expense total is a preview even when a caller asks it to withdraw: it never takes gold,
    // so clearing pending costs there would lose them unpaid.
    private static void TestExpensePreviewNeverWithdraws(GarrisonCostModel model, Clan clan, Hero leader)
    {
        IgConfig = new Config { GarrisonTrainingMultiplier = 1f, GarrisonGuardsWageMultiplier = 1f, GarrisonWageMultiplier = 0.5f };
        ActivityLog log = SeedCosts();
        int leaderGold = leader.Gold;
        model.CalculateClanExpenses(clan, includeDescriptions: true, applyWithdrawals: true);
        Assert(log.UnitUpgradeCosts == TrainingCost && log.RecruitmentCosts == RecruitmentCost
            && log.RecruiterCosts.TryGetValue(RecruiterName, out float recruiter) && recruiter == RecruiterCost,
            "The clan screen's expense total cleared pending costs that were never charged.");
        Assert(leader.Gold == leaderGold, "The clan screen's expense total changed hero gold.");
        float charged = EarlierGoldChange - model.CalculateClanGoldChange(clan, applyWithdrawals: true).ResultNumber;
        float expected = TrainingCost + RecruitmentCost + RecruiterCost + GuardWage - 0.5f * GarrisonWage;
        Assert(Math.Abs(charged - expected) < 0.01f,
            "After the clan screen was opened the day charged " + Text(charged) + " instead of " + Text(expected) + ".");
        Console.WriteLine("PASS GarrisonCost: the clan screen's expense total never clears pending costs, even when asked to withdraw");
    }

    // A clan pays for the towns it owns, each from that town's own log; another clan's town log is never charged
    // to it or cleared by its day (two player clans share one server's logs).
    private static void TestEachFiefPaysFromItsOwnLogOnly(GarrisonCostModel model, Clan clan, TaleWorlds.CampaignSystem.Settlements.Town veron)
    {
        (TaleWorlds.CampaignSystem.Settlements.Settlement keep, Clan _) = ScopingTown("Alpha Keep", clan.StringId, "cost-alpha-keep");
        object? previousFiefs = typeof(Clan).GetField("_fiefsCache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(clan);
        try
        {
            SettingsSetField(clan, "_fiefsCache", new MBList<TaleWorlds.CampaignSystem.Settlements.Town> { veron, keep.Town });
            IgConfig = new Config { GarrisonTrainingMultiplier = 1f, GarrisonGuardsWageMultiplier = 0f, GarrisonWageMultiplier = 1f };
            ActivityLog veronLog = SeedCosts();
            ActivityLog keepLog = new();
            keepLog.AddUpgradeCosts(70f);
            keepLog.AddRecruitmentCosts(30f);
            ActivityLog foreignLog = new();
            foreignLog.AddUpgradeCosts(5000f);
            foreignLog.AddRecruitmentCosts(5000f);
            foreignLog.AddRecruiterCosts("Foreign Keep recruiters", 5000f);
            Main.ActivityLogManager.ActivityLogs["Alpha Keep"] = keepLog;
            Main.ActivityLogManager.ActivityLogs["Foreign Keep"] = foreignLog;

            ExplainedNumber day = model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: true);
            float charged = EarlierGoldChange - day.ResultNumber;
            float expected = TrainingCost + RecruitmentCost + RecruiterCost + 70f + 30f;
            Assert(Math.Abs(charged - expected) < 0.01f,
                "A clan with two castles was charged " + Text(charged) + " instead of " + Text(expected) + " (each castle's own costs, nothing from another clan's town).");
            List<string> lines = day.GetLines().Select(line => line.name).ToList();
            Assert(lines.Contains("Improved Garrisons: training at Alpha Keep") && lines.Contains("Improved Garrisons: recruitment for Alpha Keep")
                && lines.Contains("Improved Garrisons: training at Veron Castle"),
                "Each castle's costs are not listed under its own name: " + string.Join(" | ", lines));
            Assert(!lines.Any(line => line.Contains("Foreign Keep", StringComparison.Ordinal)), "Another clan's town was listed on this clan's finances.");
            Assert(veronLog.UnitUpgradeCosts == 0f && keepLog.UnitUpgradeCosts == 0f && keepLog.RecruitmentCosts == 0f,
                "A charged castle's costs were not cleared.");
            Assert(foreignLog.UnitUpgradeCosts == 5000f && foreignLog.RecruitmentCosts == 5000f && foreignLog.RecruiterCosts.Count == 1,
                "Another clan's pending costs were cleared by this clan's day.");
            Console.WriteLine("PASS GarrisonCost: each owned castle pays from its own log under its own name; another clan's town is neither charged nor cleared");
        }
        finally
        {
            SettingsSetField(clan, "_fiefsCache", previousFiefs!);
            Main.ActivityLogManager.ActivityLogs.Remove("Alpha Keep");
            Main.ActivityLogManager.ActivityLogs.Remove("Foreign Keep");
        }
    }

    // Coop freezes a clan's gold (for example a disconnected player) through IClanFinance.CanChangeGold.
    // While frozen, IG must neither charge nor clear its costs; once allowed again, the full backlog is charged.
    private static void TestCoopFrozenGoldChargesNothing(GarrisonCostModel model, Clan clan, Hero leader)
    {
        IgConfig = new Config { GarrisonTrainingMultiplier = 1f, GarrisonGuardsWageMultiplier = 1f, GarrisonWageMultiplier = 1f };
        SettingsSetField(leader, "_clan", clan);
        Type gate = typeof(ConfigRequest).Assembly.GetType("ImprovedGarrisons.CoopIntegration.Runtime.CoopGoldGate", true)!;
        IClanFinance finance = DispatchProxy.Create<IClanFinance, FrozenGoldProxy>();
        FrozenGoldProxy frozen = (FrozenGoldProxy)(object)finance;
        ContainerBuilder builder = new();
        builder.RegisterInstance(finance).As<IClanFinance>();
        using IContainer container = builder.Build();
        try
        {
            ContainerProvider.SetContainer(container);
            gate.GetMethod("Install", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
            ActivityLog log = SeedCosts();

            frozen.CanChange = false;
            float frozenDay = model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: true).ResultNumber;
            Assert(frozenDay == EarlierGoldChange, "While Coop froze the clan's gold, IG still charged " + Text(EarlierGoldChange - frozenDay) + ".");
            Assert(log.UnitUpgradeCosts == TrainingCost && log.RecruitmentCosts == RecruitmentCost && log.RecruiterCosts.ContainsKey(RecruiterName),
                "While Coop froze the clan's gold, IG cleared costs it never charged.");

            frozen.CanChange = true;
            float thawedDay = EarlierGoldChange - model.CalculateClanGoldChange(clan, includeDescriptions: true, applyWithdrawals: true).ResultNumber;
            float expected = TrainingCost + RecruitmentCost + RecruiterCost + GuardWage;
            Assert(Math.Abs(thawedDay - expected) < 0.01f, "Once Coop allowed gold changes again the day charged " + Text(thawedDay) + " instead of " + Text(expected) + ".");
            Console.WriteLine("PASS GarrisonCost: while Coop freezes a clan's gold nothing is charged or cleared; the backlog is charged once it thaws");
        }
        finally
        {
            GarrisonCostModel.CanChargeClan = null;
            ContainerProvider.Clear();
        }
    }

    public class FrozenGoldProxy : DispatchProxy
    {
        public bool CanChange { get; set; } = true;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "CanChangeGold")
            {
                return CanChange;
            }

            Type returnType = targetMethod?.ReturnType ?? typeof(void);
            return returnType == typeof(void) || !returnType.IsValueType ? null : Activator.CreateInstance(returnType);
        }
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

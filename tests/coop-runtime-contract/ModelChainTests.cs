using System.Reflection;
using System.Runtime.CompilerServices;
using ImprovedGarrisons.Models;
using ImprovedGarrisons.SaveSystem.Configuration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Core;

namespace ImprovedGarrisons.CoopRuntimeContract;

public static partial class ContractRunner
{
    // Registers stand-ins for models another module (War Sails, for example) adds before Improved Garrisons,
    // then runs IG's own registration and checks each IG model answers with the earlier model's values.
    private static void RunModelChainTests()
    {
        Config previousConfig = IgConfig;
        GarrisonCostModel? previousCost = Main.GarrisonCostModel;
        GarrisonFoodModel? previousFood = Main.FoodModel;
        try
        {
            IgConfig = new Config
            {
                LoadCustomPartySizeModel = true,
                LoadCustomPartySpeedModel = true,
                LoadFoodGatheringModule = true
            };
            Main.GarrisonCostModel = new GarrisonCostModel();
            Main.FoodModel = new GarrisonFoodModel();

            CampaignGameStarter starter = new(null, null);
            starter.AddModel<ClanFinanceModel>(new EarlierFinanceModel());
            starter.AddModel<PartySizeLimitModel>(new EarlierSizeModel());
            starter.AddModel<PartySpeedModel>(new EarlierSpeedModel());
            starter.AddModel<SettlementFoodModel>(new EarlierFoodModel());

            Main main = (Main)RuntimeHelpers.GetUninitializedObject(typeof(Main));
            typeof(Main).GetMethod("AddModels", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, new object[] { starter });

            ClanFinanceModel finance = starter.GetModel<ClanFinanceModel>();
            PartySizeLimitModel size = starter.GetModel<PartySizeLimitModel>();
            PartySpeedModel speed = starter.GetModel<PartySpeedModel>();
            SettlementFoodModel food = starter.GetModel<SettlementFoodModel>();
            Assert(finance is GarrisonCostModel && size.GetType().Name == "GarrisonpartySizeLimitModel"
                && speed.GetType().Name == "GarrisonSpeedModel" && food is GarrisonFoodModel,
                "Improved Garrisons did not register its four models on top of the earlier ones.");

            Assert(finance.PartyGoldLowerThreshold == 4321 && finance.RevenueSmoothenFraction() == 0.25f
                && finance.CalculateTownIncomeFromProjects(null!) == 17
                && finance.CalculateClanIncome(null!).ResultNumber == 900f,
                "The finance model ignored the finance model registered before it.");
            Assert(size.MinimumNumberOfVillagersAtVillagerParty == 9
                && size.GetPartyPrisonerSizeLimit(null!).ResultNumber == 33f
                && size.GetIdealVillagerPartySize(null!) == 21
                && size.GetPartyMemberSizeLimit(null!, isCurrentlyAtSea: true).ResultNumber == 444f,
                "The party size model ignored the size model registered before it (sea-going party sizes would be lost).");
            Assert(speed.BaseSpeed == 7f && speed.MinimumSpeed == 3f && speed.GetSkeletalCrewCount(null!) == 11
                && speed.CalculateFinalSpeed(null!, new ExplainedNumber(5f)).ResultNumber == 6.5f,
                "The party speed model ignored the speed model registered before it (ship speeds would be lost).");
            Assert(food.FoodStocksUpperLimit == 123 && food.NumberOfProsperityToEatOneFood == 45
                && food.NumberOfMenOnGarrisonToEatOneFood == 6 && food.CastleFoodStockUpperLimitBonus == 78,
                "The food model ignored the food model registered before it.");

            GarrisonCostModel alone = new();
            DefaultClanFinanceModel vanilla = new();
            Assert(alone.PartyGoldLowerThreshold == vanilla.PartyGoldLowerThreshold
                && alone.RevenueSmoothenFraction() == vanilla.RevenueSmoothenFraction(),
                "With no earlier model, the finance model did not fall back to the game's default model.");
            Console.WriteLine("PASS ModelChain: IG's finance, party size, speed and food models build on the model registered before them");
        }
        finally
        {
            IgConfig = previousConfig;
            Main.GarrisonCostModel = previousCost;
            Main.FoodModel = previousFood;
        }
    }

    // ConfigManager is internal to the mod, so the live config is read and replaced through its public-shaped properties.
    private static Config IgConfig
    {
        get => (Config)ConfigProperty.GetValue(ConfigManagerInstance)!;
        set => ConfigProperty.SetValue(ConfigManagerInstance, value);
    }

    private static object ConfigManagerInstance =>
        typeof(Main).Assembly.GetType("ImprovedGarrisons.SaveSystem.Configuration.ConfigManager", true)!
            .GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static PropertyInfo ConfigProperty => ConfigManagerInstance.GetType().GetProperty("Config", BindingFlags.Public | BindingFlags.Instance)!;

    private sealed class EarlierFinanceModel : ClanFinanceModel
    {
        public override int PartyGoldLowerThreshold => 4321;
        public override ExplainedNumber CalculateClanGoldChange(Clan clan, bool includeDescriptions = false, bool applyWithdrawals = false, bool includeDetails = false) => new(1000f, includeDescriptions);
        public override ExplainedNumber CalculateClanIncome(Clan clan, bool includeDescriptions = false, bool applyWithdrawals = false, bool includeDetails = false) => new(900f, includeDescriptions);
        public override ExplainedNumber CalculateClanExpenses(Clan clan, bool includeDescriptions = false, bool applyWithdrawals = false, bool includeDetails = false) => new(-100f, includeDescriptions);
        public override ExplainedNumber CalculateTownIncomeFromTariffs(Clan clan, Town town, bool applyWithdrawals = false) => new(0f);
        public override int CalculateTownIncomeFromProjects(Town town) => 17;
        public override int CalculateNotableDailyGoldChange(Hero hero, bool applyWithdrawals) => 0;
        public override int CalculateVillageIncome(Clan clan, Village village, bool applyWithdrawals = false) => 0;
        public override int CalculateOwnerIncomeFromCaravan(MobileParty caravan) => 0;
        public override int CalculateOwnerIncomeFromWorkshop(Workshop workshop) => 0;
        public override float RevenueSmoothenFraction() => 0.25f;
    }

    private sealed class EarlierSizeModel : PartySizeLimitModel
    {
        public override int MinimumNumberOfVillagersAtVillagerParty => 9;
        public override ExplainedNumber GetPartyMemberSizeLimit(PartyBase party, bool isCurrentlyAtSea, bool includeDescriptions = false) => new(isCurrentlyAtSea ? 444f : 400f);
        public override ExplainedNumber GetPartyPrisonerSizeLimit(PartyBase party, bool includeDescriptions = false) => new(33f);
        public override ExplainedNumber CalculateGarrisonPartySizeLimit(Settlement settlement, bool includeDescriptions = false) => new(200f);
        public override int GetClanTierPartySizeEffectForHero(Hero hero) => 0;
        public override int GetNextClanTierPartySizeEffectChangeForHero(Hero hero) => 0;
        public override int GetAssumedPartySizeForLordParty(Hero leaderHero, IFaction partyMapFaction, Clan actualClan) => 0;
        public override int GetIdealVillagerPartySize(Village village) => 21;
        public override TroopRoster FindAppropriateInitialRosterForMobileParty(MobileParty party, PartyTemplateObject partyTemplate) => null!;
        public override List<Ship> FindAppropriateInitialShipsForMobileParty(MobileParty party, PartyTemplateObject partyTemplate) => new();
    }

    private sealed class EarlierSpeedModel : PartySpeedModel
    {
        public override float BaseSpeed => 7f;
        public override float MinimumSpeed => 3f;
        public override ExplainedNumber CalculateBaseSpeed(MobileParty party, bool includeDescriptions = false, int additionalTroopOnFootCount = 0, int additionalTroopOnHorseCount = 0) => new(5f);
        public override ExplainedNumber CalculateFinalSpeed(MobileParty mobileParty, ExplainedNumber finalSpeed) => new(finalSpeed.ResultNumber + 1.5f);
        public override int GetSkeletalCrewCount(MobileParty party) => 11;
    }

    private sealed class EarlierFoodModel : SettlementFoodModel
    {
        public override int FoodStocksUpperLimit => 123;
        public override int NumberOfProsperityToEatOneFood => 45;
        public override int NumberOfMenOnGarrisonToEatOneFood => 6;
        public override int CastleFoodStockUpperLimitBonus => 78;
        public override ExplainedNumber CalculateTownFoodStocksChange(Town town, bool includeMarketStocks = true, bool includeDescriptions = false) => new(0f);
    }
}

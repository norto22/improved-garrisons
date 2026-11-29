using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ImprovedGarrisons.ActivityLogging;
using ImprovedGarrisons.Behaviours;
using ImprovedGarrisons.Debugging.LogFileSystem;
using ImprovedGarrisons.SaveSystem.Configuration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ImprovedGarrisons.Models
{
	// Adds Improved Garrisons' own costs to the clan's daily gold change:
	// - training, scaled by the training multiplier;
	// - garrison recruitment and recruiter-party recruitment, in full (they have no slider);
	// - guard-party wages, scaled by the guard wage multiplier (the game itself never pays these parties);
	// - a discount on the game's garrison wages when the garrison wage multiplier is below 1.
	// Only a withdrawal (the daily tick) clears the recorded costs or gives hero gold; every other call is a
	// preview that changes nothing.
	public class GarrisonCostModel : ClanFinanceModel
	{
		private ClanFinanceModel _fallback;

		// Set by the Coop integration: false while Coop has frozen the clan's gold, so IG neither charges nor clears costs.
		public static Func<Clan, bool> CanChargeClan { get; set; }

		private ClanFinanceModel Inner => BaseModel ?? _fallback ?? (_fallback = new DefaultClanFinanceModel());

		public override int PartyGoldLowerThreshold => Inner.PartyGoldLowerThreshold;

		public override ExplainedNumber CalculateClanIncome(Clan clan, bool includeDescriptions = false, bool applyWithdrawals = false, bool includeDetails = false)
		{
			return Inner.CalculateClanIncome(clan, includeDescriptions, applyWithdrawals, includeDetails);
		}

		public override ExplainedNumber CalculateTownIncomeFromTariffs(Clan clan, Town town, bool applyWithdrawals = false)
		{
			return Inner.CalculateTownIncomeFromTariffs(clan, town, applyWithdrawals);
		}

		public override int CalculateTownIncomeFromProjects(Town town)
		{
			return Inner.CalculateTownIncomeFromProjects(town);
		}

		public override int CalculateNotableDailyGoldChange(Hero hero, bool applyWithdrawals)
		{
			return Inner.CalculateNotableDailyGoldChange(hero, applyWithdrawals);
		}

		public override int CalculateVillageIncome(Clan clan, Village village, bool applyWithdrawals = false)
		{
			return Inner.CalculateVillageIncome(clan, village, applyWithdrawals);
		}

		public override int CalculateOwnerIncomeFromCaravan(MobileParty caravan)
		{
			return Inner.CalculateOwnerIncomeFromCaravan(caravan);
		}

		public override int CalculateOwnerIncomeFromWorkshop(Workshop workshop)
		{
			return Inner.CalculateOwnerIncomeFromWorkshop(workshop);
		}

		public override float RevenueSmoothenFraction()
		{
			return Inner.RevenueSmoothenFraction();
		}

		// The clan screen's expense total: IG's lines are shown here too, but only ever as a preview.
		public override ExplainedNumber CalculateClanExpenses(Clan clan, bool includeDescriptions = false, bool applyWithdrawals = false, bool includeDetails = false)
		{
			ExplainedNumber result = Inner.CalculateClanExpenses(clan, includeDescriptions, applyWithdrawals, includeDetails);
			AddImprovedGarrisonCosts(clan, ref result, applyWithdrawals: false);
			return result;
		}

		public override ExplainedNumber CalculateClanGoldChange(Clan clan, bool includeDescriptions = false, bool applyWithdrawals = false, bool includeDetails = false)
		{
			ExplainedNumber result = Inner.CalculateClanGoldChange(clan, includeDescriptions, applyWithdrawals, includeDetails);
			AddImprovedGarrisonCosts(clan, ref result, applyWithdrawals);
			return result;
		}

		private void AddImprovedGarrisonCosts(Clan clan, ref ExplainedNumber result, bool applyWithdrawals)
		{
			if (clan == null)
			{
				return;
			}
			try
			{
				if (CanChargeClan != null && !CanChargeClan(clan))
				{
					return;
				}
				AddActivityCosts(clan, ref result, applyWithdrawals);
				List<MobileParty> clanParties = GarrisonPartyBehavior.GetAllClanParties(clan);
				if (clanParties != null)
				{
					AddGuardWages(clanParties, ref result);
					AddGarrisonWageDiscount(clan, clanParties, ref result, applyWithdrawals);
				}
			}
			catch (Exception ex)
			{
				LogFileManager.WriteErrorLogEntry(MethodBase.GetCurrentMethod().Name, ex);
			}
		}

		private static void AddActivityCosts(Clan clan, ref ExplainedNumber result, bool applyWithdrawals)
		{
			Dictionary<string, ActivityLog> logs = Main.ActivityLogManager?.ActivityLogs;
			if (logs == null || clan.Fiefs == null)
			{
				return;
			}
			float trainingMultiplier = Multiplier(ConfigManager.Instance.Config.GarrisonTrainingMultiplier);
			foreach (Town fief in clan.Fiefs)
			{
				if (fief == null || (!fief.IsCastle && !fief.IsTown) || !logs.TryGetValue(fief.Name.ToString(), out ActivityLog activityLog) || activityLog == null)
				{
					continue;
				}
				float training = activityLog.UnitUpgradeCosts * trainingMultiplier;
				if (training > 0f)
				{
					result.Add(0f - training, SettlementLine("{=ig_finance_training}Improved Garrisons: training at {SETTLEMENT}", fief));
				}
				if (applyWithdrawals && activityLog.UnitUpgradeCosts != 0f)
				{
					activityLog.ResetUpgradeCosts();
				}
				if (activityLog.RecruitmentCosts > 0f)
				{
					result.Add(0f - activityLog.RecruitmentCosts, SettlementLine("{=ig_finance_recruitment}Improved Garrisons: recruitment for {SETTLEMENT}", fief));
					if (applyWithdrawals)
					{
						activityLog.ResetRecruitmentCosts();
					}
				}
				foreach (KeyValuePair<string, float> recruiter in activityLog.RecruiterCosts.ToList())
				{
					if (recruiter.Value > 0f)
					{
						TextObject line = new TextObject("{=ig_finance_recruiter}Improved Garrisons: {PARTY} recruiting");
						line.SetTextVariable("PARTY", recruiter.Key);
						result.Add(0f - recruiter.Value, line);
					}
					if (applyWithdrawals)
					{
						activityLog.ResetRecruiterCosts(recruiter.Key);
					}
				}
			}
		}

		private static void AddGuardWages(List<MobileParty> clanParties, ref ExplainedNumber result)
		{
			float guardMultiplier = Multiplier(ConfigManager.Instance.Config.GarrisonGuardsWageMultiplier);
			if (guardMultiplier <= 0f)
			{
				return;
			}
			foreach (MobileParty party in clanParties)
			{
				if (party == null || !party.IsActive || !Main.PartyManagement.mobileGarrisonManagement.IsMobileGarrisonParty(party) || !TryGetTotalWage(party, out int totalWage) || totalWage <= 0)
				{
					continue;
				}
				Settlement home = Main.PartyManagement.mobileGarrisonManagement.GetMobileGarrisonHome(party);
				if (home != null)
				{
					result.Add(0f - guardMultiplier * (float)totalWage, SettlementLine("{=ig_finance_guard_wages}Improved Garrisons: guard wages ({SETTLEMENT})", home));
				}
			}
		}

		private static void AddGarrisonWageDiscount(Clan clan, List<MobileParty> clanParties, ref ExplainedNumber result, bool applyWithdrawals)
		{
			float wageMultiplier = Multiplier(ConfigManager.Instance.Config.GarrisonWageMultiplier);
			if (wageMultiplier >= 1f)
			{
				return;
			}
			foreach (MobileParty garrison in clanParties)
			{
				if (garrison == null || !garrison.IsActive || !garrison.IsGarrison || !TryGetTotalWage(garrison, out int totalWage) || totalWage <= 0)
				{
					continue;
				}
				Settlement settlement = garrison.CurrentSettlement ?? garrison.HomeSettlement;
				TextObject line = settlement != null
					? SettlementLine("{=ig_finance_wage_discount}Improved Garrisons: garrison wage discount ({SETTLEMENT})", settlement)
					: SettlementLine("{=ig_finance_wage_discount}Improved Garrisons: garrison wage discount ({SETTLEMENT})", garrison.Name);
				result.Add((1f - wageMultiplier) * (float)totalWage, line);
				if (applyWithdrawals)
				{
					TopUpGarrisonLeader(clan, garrison, totalWage, result.ResultNumber);
				}
			}
		}

		// A garrison led by a hero other than the clan leader keeps a small purse topped up while the clan can afford its wages.
		private static void TopUpGarrisonLeader(Clan clan, MobileParty garrison, int totalWage, float goldChangeSoFar)
		{
			Hero leader = garrison.LeaderHero;
			if (leader == null || leader == clan.Leader || garrison.IsCaravan || leader.Gold >= 5000)
			{
				return;
			}
			int topUp = (int)((float)(5000 - leader.Gold) / 10f);
			if (topUp > 0 && (float)clan.Gold + goldChangeSoFar > (float)(totalWage + topUp))
			{
				GiveGoldAction.ApplyBetweenCharacters(null, leader, topUp, disableNotification: true);
			}
		}

		private static float Multiplier(float value)
		{
			return MathF.Clamp(value, 0f, 1f);
		}

		private static TextObject SettlementLine(string text, Settlement settlement)
		{
			return SettlementLine(text, settlement.Name);
		}

		private static TextObject SettlementLine(string text, Town town)
		{
			return SettlementLine(text, town.Name);
		}

		private static TextObject SettlementLine(string text, TextObject name)
		{
			TextObject line = new TextObject(text);
			line.SetTextVariable("SETTLEMENT", name);
			return line;
		}

		private static bool TryGetTotalWage(MobileParty party, out int totalWage)
		{
			totalWage = 0;
			try
			{
				if (party == null || party.Party == null || party.MemberRoster == null)
				{
					return false;
				}
				totalWage = party.TotalWage;
				return true;
			}
			catch (Exception ex)
			{
				LogFileManager.WriteErrorLogEntry(MethodBase.GetCurrentMethod().Name, ex);
				return false;
			}
		}
	}
}

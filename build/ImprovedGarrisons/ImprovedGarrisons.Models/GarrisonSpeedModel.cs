using System;
using System.Reflection;
using ImprovedGarrisons.Debugging.LogFileSystem;
using ImprovedGarrisons.SaveSystem.Configuration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

namespace ImprovedGarrisons.Models
{
	internal class GarrisonSpeedModel : PartySpeedModel
	{
		private PartySpeedModel _fallback;

		private PartySpeedModel Inner => BaseModel ?? _fallback ?? (_fallback = new DefaultPartySpeedCalculatingModel());

		public override float BaseSpeed => Inner.BaseSpeed;

		public override float MinimumSpeed => Inner.MinimumSpeed;

		public override ExplainedNumber CalculateBaseSpeed(MobileParty party, bool includeDescriptions = false, int additionalTroopOnFootCount = 0, int additionalTroopOnHorseCount = 0)
		{
			return Inner.CalculateBaseSpeed(party, includeDescriptions, additionalTroopOnFootCount, additionalTroopOnHorseCount);
		}

		public override int GetSkeletalCrewCount(MobileParty party)
		{
			return Inner.GetSkeletalCrewCount(party);
		}

		public override ExplainedNumber CalculateFinalSpeed(MobileParty mobileParty, ExplainedNumber finalSpeed)
		{
			ExplainedNumber result = Inner.CalculateFinalSpeed(mobileParty, finalSpeed);
			try
			{
				float customGuardAndTransferPartySpeed = ConfigManager.Instance.Config.CustomGuardAndTransferPartySpeed;
				if (mobileParty != null && customGuardAndTransferPartySpeed > result.ResultNumber && (Main.PartyManagement.mobileGarrisonManagement.IsMobileGarrisonParty(mobileParty) || Main.PartyManagement.transferPartyManagement.IsTransferParty(mobileParty) || Main.PartyManagement.garrisonRecruiterPartyManagement.IsRecruiterParty(mobileParty)))
				{
					result.Add(customGuardAndTransferPartySpeed - result.ResultNumber, new TextObject("Improved Garrisons custom minimum speed"));
				}
			}
			catch (Exception ex)
			{
				LogFileManager.WriteErrorLogEntry(MethodBase.GetCurrentMethod().Name, ex);
			}
			return result;
		}
	}
}

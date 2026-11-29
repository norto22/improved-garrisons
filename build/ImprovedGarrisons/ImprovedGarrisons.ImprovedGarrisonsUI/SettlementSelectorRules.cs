using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace ImprovedGarrisons.ImprovedGarrisonsUI
{
	public static class SettlementSelectorRules
	{
		// The settlement dropdown opens on the town the player is in when their clan owns it, otherwise on the
		// town they last edited while their clan still owns it, otherwise on the first town. Settlements are
		// matched by StringId because two settlements can share a translated display name.
		public static int ChooseStartIndex(IList<Settlement> settlements, Settlement current, Settlement lastEdited, Clan playerClan)
		{
			if (settlements == null || settlements.Count == 0)
			{
				return -1;
			}
			int index = IndexOfOwned(settlements, current, playerClan);
			if (index >= 0)
			{
				return index;
			}
			index = IndexOfOwned(settlements, lastEdited, playerClan);
			if (index >= 0)
			{
				return index;
			}
			return 0;
		}

		public static int IndexOf(IList<Settlement> settlements, Settlement settlement)
		{
			if (settlements == null || settlement == null || string.IsNullOrEmpty(settlement.StringId))
			{
				return -1;
			}
			for (int i = 0; i < settlements.Count; i++)
			{
				if (settlements[i] != null && settlements[i].StringId == settlement.StringId)
				{
					return i;
				}
			}
			return -1;
		}

		private static int IndexOfOwned(IList<Settlement> settlements, Settlement settlement, Clan playerClan)
		{
			if (settlement == null || (playerClan != null && settlement.OwnerClan != playerClan))
			{
				return -1;
			}
			return IndexOf(settlements, settlement);
		}
	}
}

using GameInterface;
using GameInterface.Services.Clans;
using ImprovedGarrisons.Models;
using TaleWorlds.CampaignSystem;

namespace ImprovedGarrisons.CoopIntegration.Runtime
{
    // Coop freezes a clan's daily gold change (a disconnected player, or one in a settlement or battle when
    // the server's options say so) by skipping the game's gold calculation. IG's costs follow the same rule:
    // while the clan's gold is frozen nothing is charged or cleared, so the costs are charged once it thaws.
    internal static class CoopGoldGate
    {
        public static void Install()
        {
            GarrisonCostModel.CanChargeClan = CanCharge;
        }

        public static bool CanCharge(Clan clan)
        {
            Hero? leader = clan?.Leader;
            if (leader?.Clan != clan)
            {
                return false;
            }

            return !ContainerProvider.TryResolve(out IClanFinance finance) || finance.CanChangeGold(leader);
        }
    }
}

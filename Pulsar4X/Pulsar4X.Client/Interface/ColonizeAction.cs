using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The "Colonize" action shared by the System window and the entity card: when a body may
    /// take a new colony, and the command that founds it. Mirrors CreateColonyOrder.IsValidCommand.
    /// </summary>
    public static class ColonizeAction
    {
        /// <summary>
        /// True when the player can found a colony here: surveyed to recon, colonisable, and the
        /// player has no colony on it yet (other factions' colonies do not block).
        /// </summary>
        public static bool CanColonize(EntitySnapshot? body, bool playerHasColonyOnBody)
        {
            if (body == null || playerHasColonyOnBody)
                return false;
            return GeoSurveyUi.CanFoundColony(body.GetView<GeoSurveyView>()) && body.HasView<ColonizableView>();
        }

        /// <summary>Sends the same CreateColonyCommand the System window always sent.</summary>
        internal static void Submit(IGameClient? client, int bodyId)
        {
            if (client == null)
                return;
            client.SubmitCommandAsync(new CreateColonyCommand(client.Session.FactionId, bodyId));
        }
    }
}

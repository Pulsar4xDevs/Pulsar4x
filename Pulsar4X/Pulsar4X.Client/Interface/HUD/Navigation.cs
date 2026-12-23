using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>Selecting things the same way from the Navigator, the breadcrumb and the function bar.</summary>
    internal static class Navigation
    {
        static GlobalUIState UiState => UniquePulsarGuiWindow._uiState;

        /// <summary>What an entity sits under in the Navigator: a colony's planet, else what it orbits or is positioned on.</summary>
        internal static int? ParentOf(EntitySnapshot e)
            => e.Kind == BodyKind.Colony
                ? e.GetView<ColonyView>()?.PlanetEntityId ?? e.GetView<PositionView>()?.ParentId
                : e.GetView<OrbitView>()?.ParentId ?? e.GetView<PositionView>()?.ParentId;

        /// <summary>Selected, zoomed to and pinned, with its detail pane open. Switches the map's system when needed.</summary>
        internal static void Select(EntitySnapshot e, string systemId) => Focus(e.Id, systemId);

        /// <summary>
        /// Selects an entity as a map click would, then zooms and pins as the entity card's zoom icon does
        /// (<see cref="MapZoomTo.ZoomAndPin(GlobalUIState, int, string)"/>).
        /// </summary>
        internal static void Focus(int entityId, string systemId)
        {
            if (UiState.SelectedStarSystemId != systemId)
                UiState.SetActiveSystem(systemId);

            var snapshot = UiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(entityId);
            if (snapshot == null) return;

            UiState.EntityClicked(entityId, systemId, MouseButtons.Primary);
            MapZoomTo.ZoomAndPin(UiState, entityId, systemId);
        }

        /// <summary>
        /// The colony the selection points at: a selected own colony, or the own colony on a selected body.
        /// Null when the selection is neither.
        /// </summary>
        internal static (int ColonyId, string SystemId)? SelectedColony()
        {
            var selected = UiState.LastClickedEntity;
            if (selected?.StarSystemId is not { } systemId) return null;
            var system = UiState.GameClient?.Galaxy.GetSystem(systemId);
            var e = system?.GetEntity(selected.Id);
            if (system == null || e == null) return null;

            if (e.Kind == BodyKind.Colony)
                return e.Relation == OwnerRelation.Owned ? (e.Id, systemId) : null;

            foreach (var other in system.Entities)
            {
                if (other.Kind == BodyKind.Colony && other.Relation == OwnerRelation.Owned
                    && other.GetView<ColonyView>()?.PlanetEntityId == e.Id)
                    return (other.Id, systemId);
            }
            return null;
        }

        /// <summary>The selected entity when it is a ship of yours.</summary>
        internal static int? SelectedOwnShip()
        {
            var selected = UiState.LastClickedEntity;
            if (selected?.StarSystemId is not { } systemId) return null;
            var e = UiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(selected.Id);
            return e is { Kind: BodyKind.Ship, Relation: OwnerRelation.Owned } ? e.Id : null;
        }
    }
}

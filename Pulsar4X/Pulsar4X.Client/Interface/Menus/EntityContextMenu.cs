using System;
using ImGuiNET;

namespace Pulsar4X.Client
{

    public class EntityContextMenu
    {
        GlobalUIState _state;
        EntityState? _entityState;

        public EntityContextMenu(GlobalUIState state, int entityGuid)
        {
            _state = state;
            var systemId = state.SelectedStarSystemId;
            var snapshot = state.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(entityGuid);
            if (snapshot != null)
                _entityState = new EntityState(snapshot, systemId);
        }

        internal void Display()
        {
            if (_entityState == null) return;

            ImGui.BeginGroup();

            void ContextButton(Type T)
            {
                //Creates a context button if it is valid
                if(EntityUIWindows.CheckIfCanOpenWindow(T, _entityState, _state))
                {
                    if (ImGui.SmallButton(GlobalUIState.NamesForMenus[T]))
                    {
                        EntityUIWindows.OpenUIWindow(T, _entityState, _state, true ,true);
                    }
                }
            }

            //Creates all the context buttons
            ContextButton(typeof(SelectPrimaryBlankMenuHelper));
            ContextButton(typeof(ZoomToThisBlankMenuHelper));
            ContextButton(typeof(PinCameraBlankMenuHelper));
            ContextButton(typeof(RenameWindow));
            ContextButton(typeof(CreateTransferWindow));
            ContextButton(typeof(GotoSystemBlankMenuHelper));
            ContextButton(typeof(WarpOrderWindow));
            ContextButton(typeof(ChangeCurrentOrbitWindow));
            ContextButton(typeof(NavWindow));
            // A ship's queue is in the fleet window's Orders tab (Give orders); other entities keep their own list.
            if (_entityState.BodyType != UserOrbitSettings.OrbitBodyType.Ship)
                ContextButton(typeof(OrdersListWindow));
            if (_entityState.BodyType == UserOrbitSettings.OrbitBodyType.Ship
                && ImGui.SmallButton("Give orders"))
            {
                FleetWindow.GetInstance().ShowOrders(_entityState.Id);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndGroup();

        }
    }
}

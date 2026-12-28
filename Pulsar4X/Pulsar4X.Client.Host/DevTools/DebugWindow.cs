using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;
using Pulsar4X.Extensions;
using Vector3 = Pulsar4X.Orbital.Vector3;
using System.Linq;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Damage;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Weapons;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Storage;
using SDL3;
using Stringify = Pulsar4X.Api.Stringify;

using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    public class DebugWindow : UniquePulsarGuiWindow<DebugWindow>
    {
        EntityState? _selectedEntityState;

        private Entity? _selectedEntity;
        private Entity? SelectedEntity
        {
            get { return _selectedEntity;}
            set
            {
                if (_selectedEntity != value)
                {

                    _selectedEntity = value;

                    if(_selectedEntity != null)
                    {
                        _selectedEntityName = _selectedEntity.HasDataBlob<NameDB>() ? (_selectedEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(GameLifecycle.Instance!.Faction!) : "Unknown";
                        if(SystemState != null && !string.IsNullOrEmpty(_uiState.SelectedStarSystemId))
                        {
                            _uiState.EntityClicked(_selectedEntity.Id, _uiState.SelectedStarSystemId, MouseButtons.Primary);
                            _selectedEntityState = _uiState.LastClickedEntity;
                        }
                    }
                    else
                    {
                        _selectedEntityState = null;
                        _selectedEntityName = null;
                    }
                }
            }
        }

        private string? _selectedEntityName;

        public SystemState? SystemState { get; set; }

        bool _drawSOI = false;
        bool _drawParentSOI = false;

        List<(string name, Entity entity)> _factionOwnedEntites = new List<(string name, Entity entity)>();
        List<(string name, Entity entity, string faction)> _allEntites = new List<(string name, Entity entity, string faction)>();


        private List<(string name, int count)> _listfoo = new List<(string, int)>()
        {
            ("Item1", 5),
            ("Item2", 8),
            ("Item3", 9),
            ("Item4", 3),
            ("Item5", 1)

        };

        private DebugWindow()
        {
            _uiState.OnStarSystemChanged += RefreshFactionEntites;
        }
        internal static DebugWindow GetInstance()
        {
            if(!_uiState.WindowManager.TryGetUniqueWindow<DebugWindow>(out var window))
            {
                window = _uiState.WindowManager.AddUniqueWindow(new DebugWindow());
            }

            if(_uiState.IsGameLoaded)
            {
                window.RefreshFactionEntites(_uiState);

                if(!string.IsNullOrEmpty(_uiState.SelectedStarSystemId))
                {
                    // TODO: Remove dependency on GameLifecycle Sinleton.
                    window.SystemState = GameLifecycle.Instance?.SelectedSystemState;
                }
                else
                {
                    window.SystemState = null;
                }
            }
            return window;
        }

        internal void SetGameEvents()
        {
            if (GameLifecycle.Instance?.Game != null)
            {
                //_uiState.EntityClickedEvent += UIStateEntityClicked;
            }
        }

        private void UIStateEntityClicked(EntityState entityState, MouseButtons btn)
        {
            if(btn == MouseButtons.Primary)
            {
                SelectedEntity = entityState.GetEntity();
            }
        }





        Orbital.Vector3 pos = new Orbital.Vector3();
        double truAnomoly = 0;

        internal override void Display()
        {
            if (!IsActive) return;

            using (var w = Window.Scope("Debug Window", ref IsActive))
            {
                if (w.Visible)
                {
                    var tutorialEditor = TutorialEditorWindow.GetInstance();
                    bool showTutorialEditor = tutorialEditor.GetActive();
                    if (ImGui.Checkbox("Tutorial Steps / Editor", ref showTutorialEditor))
                        tutorialEditor.SetActive(showTutorialEditor);

                    if(ImGui.BeginTabBar("DebugTabs"))
                    {
                        DisplayInfoTab();
                        DisplayEntitiesTab();
                        DisplaySystemsTab();
                        DisplayInstanceProcessorsTab();
                        DisplayHotLoopProcessorsTab();

                        ImGui.EndTabBar();
                    }
            
                }
            }

        }

        private void DisplayEntitiesTab()
        {
            if (ImGui.BeginTabItem("Entities"))
            {
                var size = ImGui.GetContentRegionAvail();
                var firstChildSize = new System.Numerics.Vector2(size.X * 0.33f, 0);
                var secondChildSize = new System.Numerics.Vector2(size.X * 0.67f, 0);

                if (ImGui.BeginChild("Enttiy Selector", firstChildSize))
                {
                    if(ImGui.BeginTable("EntityTable", 3, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.4f);
                        ImGui.TableSetupColumn("ID", ImGuiTableColumnFlags.None, 0.2f);
                        ImGui.TableSetupColumn("Faction", ImGuiTableColumnFlags.None, 0.4f);
                        ImGui.TableHeadersRow();
                        for (int i = 0; i < _allEntites.Count; i++)
                        {
                            ImGui.TableNextRow();
                            ImGui.TableSetColumnIndex(0);
                            if (ImGui.Selectable(_allEntites[i].name + "##" + i, SelectedEntity != null && SelectedEntity.Id == _allEntites[i].entity.Id))
                            {
                                SelectedEntity = _allEntites[i].entity;
                            }
                            ImGui.TableSetColumnIndex(1);
                            ImGui.Text(_allEntites[i].entity.Id.ToString());
                            ImGui.TableSetColumnIndex(2);
                            ImGui.Text(_allEntites[i].faction);
                        }
                        ImGui.EndTable();
                    }
                }
                ImGui.EndChild();

                ImGui.SameLine();

                if (SelectedEntity != null && SelectedEntity.IsValid && ImGui.BeginChild("Entity Inspector", secondChildSize))
                {
                    if (ImGui.CollapsingHeader("Selected Entity: " + _selectedEntityName + "###NameHeader", ImGuiTreeNodeFlags.DefaultOpen))
                    {

                        ImGui.Text(SelectedEntity.Id.ToString());
                        if (SelectedEntity.TryGetDataBlob<PositionDB>(out var positionDB))
                        {
                            ImGui.Text($"Position x: {Stringify.Distance(positionDB.AbsolutePosition.X)}, y: {Stringify.Distance(positionDB.AbsolutePosition.Y)}, z: {Stringify.Distance(positionDB.AbsolutePosition.Z)}");

                            if (positionDB.Parent != null)
                            {
                                if (!positionDB.Parent.TryGetDataBlob<NameDB>(out var parentNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                                ImGui.Text("Parent: " + parentNameDB.DefaultName);

                                ImGui.Text("Distance To Parent: " + Stringify.Distance(positionDB.RelativePosition.Length()));
                            }

                            (Vector3 position, Vector3 Velocity) relativeState;
                            try
                            {
                                relativeState = MoveMath.GetRelativeState(SelectedEntity);
                            }
                            catch (Exception)
                            {
                                relativeState.Velocity = Vector3.Zero;
                            }

                            ImGui.Text("Relative Velocity: " + relativeState.Velocity);
                            ImGui.Text("Relative Speed: " + Stringify.Velocity(relativeState.Velocity.Length()));
                        }

                        if (ImGui.CollapsingHeader("DataBlob List"))
                        {
                            EntityInspector.DisplayDatablobs(SelectedEntity);
                            ImGui.NewLine();
                        }

                        if (AgentDebugDisplay.Applies(SelectedEntity)
                            && ImGui.CollapsingHeader("Agent###AgentHeader", ImGuiTreeNodeFlags.DefaultOpen))
                        {
                            AgentDebugDisplay.Display(SelectedEntity, _uiState.GameSettings.GetDateTimeFormat());
                        }





                        if (SelectedEntity.TryGetDataBlob<MassVolumeDB>(out var mvdb))
                        {
                            if (ImGui.CollapsingHeader("MassVolumeDB: ###MassVolDBHeader", ImGuiTreeNodeFlags.CollapsingHeader))
                            {
                                ImGui.Text("Mass " + Stringify.Mass(mvdb.MassDry));
                                ImGui.Text("Volume " + Stringify.Velocity(mvdb.Volume_m3));
                                ImGui.Text("Density " + mvdb.DensityDry_gcm + "g/cm^3");
                                ImGui.Text("Radius " + Stringify.Distance(mvdb.RadiusInM));
                            }

                        }
                        if (SelectedEntity.TryGetDataBlob<CargoStorageDB>(out var storeDB))
                        {
                            if (ImGui.CollapsingHeader("CargoStorageDB: ###VolStorDBHeader", ImGuiTreeNodeFlags.CollapsingHeader))
                            {
                                ImGui.Indent();

                                if(_selectedEntity != null)
                                    storeDB.Display(_selectedEntity, _uiState);

                                ImGui.Text("Total Stored Mass inc. escro: " + Stringify.Mass(storeDB.TotalStoredMass));
                                ImGui.Text("Transfer Range: " + Stringify.Velocity(storeDB.TransferRangeDv_mps));
                                ImGui.Text("Transfer Rate: " + Stringify.Mass(storeDB.TransferRate));
                                double totalMassIncEscro = 0;
                                double totalMassLesEscro = 0;
                                // double totalVolumeIncEscro = 0;
                                // double totalVolumeLesEscro = 0;
                                long totalCountIncEscro = 0;
                                long totalCountLesEscro = 0;
                                foreach (var store in storeDB.TypeStores)
                                {
                                    foreach (var icargoable in store.Value.GetCargoables().Values)
                                    {
                                        totalMassIncEscro += CargoMath.GetMassStored(storeDB, icargoable, true);
                                        totalMassLesEscro += CargoMath.GetMassStored(storeDB, icargoable, false);
                                        totalCountIncEscro += CargoMath.GetUnitsStored(storeDB, icargoable, true);
                                        totalCountLesEscro += CargoMath.GetUnitsStored(storeDB, icargoable, false);
                                    }

                                }
                                ImGui.Text("Total Units Inc Escro: " + Stringify.Quantity(totalCountIncEscro));
                                ImGui.Text("Total Units less Escro: " + Stringify.Quantity(totalCountLesEscro));
                                ImGui.Text("Total Mass Inc Escro: " + Stringify.Quantity(totalMassIncEscro));
                                ImGui.Text("Total Mass less Escro: " + Stringify.Quantity(totalMassIncEscro));
                                ImGui.Unindent();
                            }
                        }
                        if (SelectedEntity.HasDataBlob<OrbitDB>() || SelectedEntity.HasDataBlob<OrbitUpdateOftenDB>())
                        {
                            if (ImGui.CollapsingHeader("OrbitDB: ###OrbitDBHeader", ImGuiTreeNodeFlags.CollapsingHeader))
                            {


                                if (!SelectedEntity.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));

                                if (orbitDB == null)
                                {
                                    if (!SelectedEntity.TryGetDataBlob<OrbitUpdateOftenDB>(out var orbitUpdateOftenDB)) throw new KeyNotFoundException(nameof(OrbitUpdateOftenDB));
                                    orbitDB = orbitUpdateOftenDB;
                                }
                                //if (_uiState.CurrentSystemDateTime != lastDate)
                                //{
                                pos = OrbitMath.GetAbsolutePosition(orbitDB,_uiState.PrimarySystemDateTime);
                                truAnomoly = orbitDB.GetTrueAnomaly(_uiState.PrimarySystemDateTime);
                                //lastDate = _uiState.PrimarySystemDateTime;
                                //}


                                ImGui.Text("x: " + Stringify.Distance(pos.X));
                                ImGui.Text("y: " + Stringify.Distance(pos.Y));
                                ImGui.Text("z: " + Stringify.Distance(pos.Z));

                                ImGui.Text("MeanMotion: " + Angle.ToDegrees(orbitDB.MeanMotion) + " in Deg/s");
                                ImGui.Text("MeanVelocity: " + Stringify.Velocity(orbitDB.MeanOrbitalVelocityInm()));

                                ImGui.Text("SOI Radius: " + Stringify.Distance(SelectedEntity.GetSOI_m()));
                                ImGui.Text("Orbital Period:" + orbitDB.OrbitalPeriod);
                                ImGui.Text("Orbital Period:" + orbitDB.OrbitalPeriod.TotalSeconds);

                                var ke = OrbitMath.KeplerFromOrbitDB(orbitDB);
                                ImGui.Columns(3, "##debug-entities", true);
                                ImGui.SetColumnWidth(0, 128);
                                ImGui.SetColumnWidth(1, 128);
                                ImGui.SetColumnWidth(2, 128);

                                ImGui.Text("Eccentricity:");
                                ImGui.NextColumn();
                                ImGui.Text(orbitDB.Eccentricity.ToString());
                                ImGui.NextColumn();
                                ImGui.Text(ke.Eccentricity.ToString());
                                ImGui.NextColumn();


                                ImGui.Text("AoP:");
                                ImGui.NextColumn();
                                ImGui.Text(Angle.ToDegrees(orbitDB.ArgumentOfPeriapsis).ToString());
                                ImGui.NextColumn();
                                ImGui.Text(ke.AoP.ToString());
                                ImGui.NextColumn();


                                ImGui.Text("TrueAnomaly:");
                                ImGui.NextColumn();
                                ImGui.Text(truAnomoly.ToString());
                                ImGui.NextColumn();
                                ImGui.Text(ke.TrueAnomalyAtEpoch.ToString());
                                ImGui.NextColumn();


                                ImGui.Text("SemiMajAxis:");
                                ImGui.NextColumn();
                                ImGui.Text(Stringify.Distance(orbitDB.SemiMajorAxis));
                                ImGui.NextColumn();
                                ImGui.Text(Stringify.Distance(ke.SemiMajorAxis));
                                ImGui.NextColumn();


                                ImGui.Text("Periapsis: ");
                                ImGui.NextColumn();
                                ImGui.Text(Stringify.Distance(orbitDB.Periapsis));
                                ImGui.NextColumn();
                                ImGui.Text(Stringify.Distance(ke.Periapsis));
                                ImGui.NextColumn();


                                ImGui.Text("Appoapsis: ");
                                ImGui.NextColumn();
                                ImGui.Text(Stringify.Distance(orbitDB.Apoapsis));
                                ImGui.NextColumn();
                                ImGui.Text(Stringify.Distance(ke.Apoapsis));
                                ImGui.NextColumn();


                                ImGui.Columns(1);





                                if (orbitDB.Parent != null)
                                {
                                    if (!orbitDB.Parent.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
                                    ImGui.Text("Parent: " + nameDB.DefaultName);
                                }
                                if (orbitDB.Children.Count > 0)
                                {
                                    foreach (var item in orbitDB.Children)
                                    {
                                        if (!item.TryGetDataBlob<NameDB>(out var itemNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                                        ImGui.Text(itemNameDB.DefaultName);
                                    }

                                }



                                var relativeState = MoveMath.GetRelativeState(SelectedEntity);
                                //var globalvec = OrbitMath.OrbitToGlobalVector(relativeState.Velocity, orbitDB.LongitudeOfAscendingNode, orbitDB.Inclination);
                                var progradeVec = new Vector3(0, 100, 0);
                                //var thrustvec = OrbitMath.OrbitToGlobalVector(progradeVec, pos, relativeState.Velocity);
                                //var thrustvec2 = OrbitMath.OrbitToGlobalVector(progradeVec, orbitDB.LongitudeOfAscendingNode, orbitDB.Inclination);
                                var thrustvec3 = OrbitMath.ProgradeToStateVector(progradeVec, truAnomoly, orbitDB.ArgumentOfPeriapsis, orbitDB.LongitudeOfAscendingNode, orbitDB.Inclination);
                                var thrustvec4 = OrbitMath.ProgradeToStateVector(orbitDB.GravitationalParameter_m3S2, progradeVec, pos, relativeState.Velocity);
                                ImGui.Text("stateVec: " + relativeState.Velocity);
                                //ImGui.Text("globalVec: " + globalvec);
                                //ImGui.Text("thrustvec: " + thrustvec);
                                //ImGui.Text("thrustvec2: " + thrustvec2);
                                ImGui.Text("thrustvec3: " + thrustvec3);
                                ImGui.Text("trhustvec4: " + thrustvec4);

                            }
                            if (ImGui.Checkbox("Draw SOI", ref _drawSOI))
                            {
                                SimpleCircle cir;
                                if (_drawSOI)
                                {
                                    var soiradius = SelectedEntity.GetSOI_AU();
                                    var colour = new SDL.Color() { R = 0, G = 255, B = 0, A = 100 };
                                    if (!SelectedEntity.TryGetDataBlob<PositionDB>(out var selectedEntityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                                    cir = new SimpleCircle(new PositionDBAdapter(selectedEntityPositionDB), soiradius, colour);

                                    _uiState.SelectedSysMapRender?.UIWidgets.Add(nameof(cir), cir);
                                }
                                else
                                    _uiState.SelectedSysMapRender?.UIWidgets.Remove(nameof(cir));
                            }
                        }

                        if (SelectedEntity.HasDataBlob<NewtonMoveDB>())
                        {
                            if (ImGui.Checkbox("Draw Parent SOI", ref _drawParentSOI))
                            {
                                SimpleCircle psoi;
                                SimpleLine psoilin;
                                if (_drawParentSOI)
                                {
                                    _drawParentSOI = EnableDrawSOI();
                                }
                                else
                                {
                                    _uiState.SelectedSysMapRender?.UIWidgets.Remove(nameof(psoi));
                                    _uiState.SelectedSysMapRender?.UIWidgets.Remove(nameof(psoilin));
                                }
                            }

                        }


                        if (SelectedEntity.TryGetDataBlob<EnergyGenAbilityDB>(out var powerDB))
                        {
                            if (ImGui.CollapsingHeader("Power ###PowerHeader", ImGuiTreeNodeFlags.CollapsingHeader))
                            {
                                ImGui.Text("Generates " + powerDB.EnergyType.Name);

                                ImGui.Text("Reactor : " + Stringify.Power(powerDB.MaxOutputFromReactor));
                                ImGui.Text("Solar   : " + Stringify.Power(powerDB.MaxOutputFromSolar));

                                ImGui.Text("Max of: " + Stringify.Power(powerDB.TotalOutputMax) + "/s");
                                if(!string.IsNullOrEmpty(powerDB.TotalFuelUseAtMax.type))
                                {
                                    if (!SelectedEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                                    string fueltype = factionInfoDB.Data.CargoGoods.GetMaterial(powerDB.TotalFuelUseAtMax.type).Name;
                                    ImGui.Text("Burning " + powerDB.TotalFuelUseAtMax.maxUse + " of " + fueltype);
                                    ImGui.Text("With " + powerDB.LocalFuel + " remaining reactor fuel");
                                }


                                foreach (var etype in powerDB.EnergyStored)
                                {
                                    if (!SelectedEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                                    string etypename = getFactionOwnerFactionInfoDB.Data.CargoGoods.GetMaterial(etype.Key).Name;
                                    ImGui.Text(etypename);

                                    ImGui.Text(etype.Value.ToString() + "/" + powerDB.EnergyStoreMax[etype.Key].ToString());
                                }
                            }
                        }


                        if (SelectedEntity.TryGetDataBlob<WarpAbilityDB>(out var warpDB))
                        {
                            if (ImGui.CollapsingHeader("Warp: ###WarpHeader", ImGuiTreeNodeFlags.CollapsingHeader))
                            {
                                ImGui.Text("Max Speed: " + Stringify.Velocity(warpDB.MaxSpeed));
                                //ImGui.Text("Energy type: " + warpDB.EnergyType);
                                if (!SelectedEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                                ImGui.Text(factionInfoDB2.Data.CargoGoods.GetMaterial(warpDB.EnergyType).Name);

                                ImGui.Text("Creation Cost: " + warpDB.BubbleCreationCost.ToString());
                                ImGui.Text("Sustain Cost: " + warpDB.BubbleSustainCost.ToString());
                                ImGui.Text("Collapse Cost: " + warpDB.BubbleCollapseCost.ToString());

                            }


                        }
                        if (SelectedEntity.TryGetDataBlob<NewtonMoveDB>(out var nmdb) && SelectedEntity.TryGetDataBlob<NewtonThrustAbilityDB>(out var ntdb))
                        {
                            if (ImGui.CollapsingHeader("NewtonMove: ###NewtHeader", ImGuiTreeNodeFlags.CollapsingHeader))
                            {
                                ImGui.Text("Manuver Vector: " + nmdb.ManuverDeltaV);
                                ImGui.Text("Total Manuver DV: " + Stringify.Distance(nmdb.ManuverDeltaVLen) + "/s");
                                if (!nmdb.SOIParent.TryGetDataBlob<NameDB>(out var sOIParentNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                                ImGui.Text("Parent Body: " + sOIParentNameDB.DefaultName);
                                ImGui.Text("Current Vector:");
                                ImGui.Text("X:" + Stringify.Velocity(nmdb.CurrentVector_ms.X));
                                ImGui.Text("Y:" + Stringify.Velocity(nmdb.CurrentVector_ms.Y));
                                ImGui.Text("Z:" + Stringify.Velocity(nmdb.CurrentVector_ms.Z));
                                ImGui.Text("Speed: " + Stringify.Velocity(nmdb.CurrentVector_ms.Length()));
                                ImGui.Text("Remaining Dv:" + Stringify.Distance(ntdb.DeltaV) + "/s");
                                ImGui.Text("Exhaust Velocity: " + ntdb.ExhaustVelocity);
                                ImGui.Text("BurnRate: " + ntdb.FuelBurnRate);
                                ImGui.Text("Thrust: " + ntdb.ThrustInNewtons);
                            }

                        }

                        if (SelectedEntity.TryGetDataBlob<WarpMovingDB>(out var db))
                        {
                            if (ImGui.CollapsingHeader("Transit: ###TransitHeader", ImGuiTreeNodeFlags.CollapsingHeader))
                            {
                                ImGui.Text("EntryPoint: ");
                                ImGui.Text("X:" + Stringify.Distance(db.EntryPointAbsolute.X));
                                ImGui.Text("Y:" + Stringify.Distance(db.EntryPointAbsolute.Y));
                                ImGui.Text("Z:" + Stringify.Distance(db.EntryPointAbsolute.Z));


                                ImGui.Text("ExitPoint: ");
                                ImGui.Text("X:" + Stringify.Distance(db.ExitPointAbsolute.X));
                                ImGui.Text("Y:" + Stringify.Distance(db.ExitPointAbsolute.Y));
                                ImGui.Text("Z:" + Stringify.Distance(db.ExitPointAbsolute.Z));

                                ImGui.Text("Relitive ExitPoint: ");
                                ImGui.Text("X:" + Stringify.Distance(db.ExitPointrelative.X));
                                ImGui.Text("Y:" + Stringify.Distance(db.ExitPointrelative.Y));
                                ImGui.Text("Z:" + Stringify.Distance(db.ExitPointrelative.Z));

                                ImGui.Text("CurrentVector: " + db.CurrentNonNewtonionVectorMS);
                                ImGui.Text("Current Speed: " + db.CurrentNonNewtonionVectorMS.Length());
                                ImGui.Text("NewtonionVector " + db.SavedNewtonionVector);

                                ImGui.Text("EDA " + DateDisplay.FormatDateTime(db.PredictedExitTime, seconds: true));
                                double distance = Distance.DistanceBetween(db.EntryPointAbsolute, db.ExitPointAbsolute);
                                ImGui.Text("Distance " + Stringify.Distance(distance));
                                ImGui.SameLine();
                                var timeToTarget = db.PredictedExitTime - _uiState.PrimarySystemDateTime;
                                ImGui.Text("Remaining TTT " + timeToTarget);
                                var totalTime = db.PredictedExitTime - db.EntryDateTime;
                                ImGui.Text("Total TTT  " + totalTime);
                                double speed = ((distance) / totalTime.TotalSeconds);
                                ImGui.Text("speed2 " + speed);
                                ImGui.Text("LastDateTime: ");
                                ImGui.Text(DateDisplay.FormatDateTime(db.LastProcessDateTime, seconds: true));
                                ImGui.Text("Time Since Last: ");
                                var timelen = _uiState.PrimarySystemDateTime - db.LastProcessDateTime;
                                ImGui.Text(timelen.ToString());

                            }
                        }

                        if (SelectedEntity.TryGetDataBlob<SensorProfileDB>(out var profile) && ImGui.CollapsingHeader("SensorProfile"))
                        {
                            ImGui.Text("Target CrossSection: " + profile.TargetCrossSection_msq + " m^2");
                            ImGui.Text("Emitted Count: " + profile.EmittedEMSpectra.Count);
                            ImGui.Text("Reflected Count: " + profile.ReflectedEMSpectra.Count);

                            double highestMagnatude = 0;
                            double atWavelength = 0;
                            foreach (var kvp in profile.EmittedEMSpectra)
                            {
                                if (kvp.Magnitude > highestMagnatude)
                                {
                                    highestMagnatude = kvp.Magnitude;
                                    atWavelength = kvp.WaveForm.WavelengthAverage_nm;
                                }
                            }

                            ImGui.Text("Highest Emitted Signal: " + highestMagnatude + " kw");
                            ImGui.Text("at wavelength : " + atWavelength + " nm");

                            highestMagnatude = 0;
                            atWavelength = 0;
                            foreach (var kvp in profile.ReflectedEMSpectra)
                            {
                                if (kvp.Magnitude > highestMagnatude)
                                {
                                    highestMagnatude = kvp.Magnitude;
                                    atWavelength = kvp.WaveForm.WavelengthAverage_nm;
                                }
                            }

                            ImGui.Text("Highest Reflected Signal: " + highestMagnatude + " kw");
                            ImGui.Text("at wavelength : " + atWavelength + " nm");

                        }

                        if (SelectedEntity.TryGetDataBlob<GenericFiringWeaponsDB>(out var genericFiringWeaponsDB))
                        {
                            if (ImGui.CollapsingHeader("Firing Weapons"))
                            {
                                for (int i = 0; i < genericFiringWeaponsDB.WpnIDs.Length; i++)
                                {
                                    float reloadAmount = genericFiringWeaponsDB.InternalMagQty[i];
                                    float reloadMax = genericFiringWeaponsDB.InternalMagSizes[i];
                                    float reloadPerShot = genericFiringWeaponsDB.AmountPerShot[i];
                                    float minShots = genericFiringWeaponsDB.MinShotsPerfire[i];

                                    float percFull = reloadAmount / reloadMax;
                                    float percToFire = reloadAmount / (minShots * reloadPerShot);
                                    float percPerSec = genericFiringWeaponsDB.ReloadAmountsPerSec[i] / reloadMax;
                                    System.Numerics.Vector2 pbsize = new System.Numerics.Vector2(200, 5);

                                    float maxShots = reloadMax / reloadPerShot;
                                    ImGui.Text("Max shots per burst: " + maxShots);
                                    ImGui.Text("Min shots per burst: " + minShots);

                                    ImGui.Text("Reload Amount Per Sec:" + genericFiringWeaponsDB.ReloadAmountsPerSec[i]);
                                    ImGui.Text("Reload Percent Per Sec:" + percPerSec);

                                    ImGui.Text("Reload Progress " + reloadAmount + "/" + reloadMax);
                                    ImGui.ProgressBar(percFull, pbsize);
                                    ImGui.Text("Reload Progress to min fire");
                                    ImGui.ProgressBar(percToFire, pbsize);


                                    var firingShots = genericFiringWeaponsDB.ShotsFiredThisTick[i];
                                    ImGui.Text("Firing " + firingShots + " this tick");

                                }
                            }
                        }

                        if (SelectedEntity.TryGetDataBlob<SensorInfoDB>(out var sensorInfoDB))
                        {
                            var actualEntity = sensorInfoDB.DetectedEntity;

                            if (actualEntity.IsValid && actualEntity.TryGetDataBlob<AsteroidDamageDB>(out var dmgDB))
                            {
                                ImGui.Text("Remaining HP: " + dmgDB.Health.ToString());
                            }
                        }

                        DoomAsteroidTools(SelectedEntity);
                    }

                    ImGui.EndChild();
                }

                ImGui.EndTabItem();
            }
        }

        private void DisplaySystemsTab()
        {
            if (GameLifecycle.Instance?.Game == null) return;

            if (ImGui.BeginTabItem("Systems"))
            {
                var game = GameLifecycle.Instance!.Game!;
                ImGui.Text($"Total Systems: {game.Systems.Count}");
                ImGui.Text($"Global Time: {DateDisplay.FormatDateTime(game.TimePulse.GameGlobalDateTime, seconds: true)}");

                int stasisCount = game.Systems.Count(s => s.ActivityState == SystemActivityState.Stasis);
                int bgCount = game.Systems.Count(s => s.ActivityState == SystemActivityState.Background);
                int fgCount = game.Systems.Count(s => s.ActivityState == SystemActivityState.Foreground);
                ImGui.Text($"Stasis: {stasisCount}  Background: {bgCount}  Foreground: {fgCount}");

                ImGui.Separator();

                if (ImGui.BeginTable("SystemsTable", 6, Styles.TableFlags))
                {
                    ImGui.TableSetupColumn("System Name");
                    ImGui.TableSetupColumn("Activity State");
                    ImGui.TableSetupColumn("System Time");
                    ImGui.TableSetupColumn("Time Lag");
                    ImGui.TableSetupColumn("Entities");
                    ImGui.TableSetupColumn("Freq Multiplier");
                    ImGui.TableHeadersRow();

                    foreach (var system in game.Systems)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui.Text(system.NameDB?.DefaultName ?? system.ID);
                        ImGui.TableSetColumnIndex(1);
                        ImGui.Text(system.ActivityState.ToString());
                        ImGui.TableSetColumnIndex(2);
                        ImGui.Text(DateDisplay.FormatDateTime(system.StarSysDateTime, seconds: true));
                        ImGui.TableSetColumnIndex(3);
                        var lag = game.TimePulse.GameGlobalDateTime - system.StarSysDateTime;
                        ImGui.Text(lag.TotalSeconds > 0 ? lag.ToString() : "-");
                        ImGui.TableSetColumnIndex(4);
                        ImGui.Text(system.EntityCount.ToString());
                        ImGui.TableSetColumnIndex(5);
                        ImGui.Text(system.ManagerSubpulses.FrequencyMultiplier.ToString("F1"));
                    }
                    ImGui.EndTable();
                }
                ImGui.EndTabItem();
            }
        }

        private void DisplayInfoTab()
        {
            if (ImGui.BeginTabItem("Info"))
            {
                BorderGroup.Begin("Debug Info", ImGui.ColorConvertFloat4ToU32(new Vector4(0.5f, 0.5f, 0.5f, 1.0f)));

                ImGui.Text("GitHash: " + AssemblyInfo.GetGitHash());

                BorderGroup.End();
                ImGui.NewLine();

                if (ImGui.CollapsingHeader("Camera Functions", ImGuiTreeNodeFlags.CollapsingHeader))
                {
                    var cam = _uiState.Camera;
                    if (cam.IsPinnedToEntity)
                    {
                        var entyName = SystemState != null && GameLifecycle.Instance?.Faction is { } pinFaction && SystemState.StarSystem.TryGetEntityById(_uiState.Camera.PinnedEntityGuid, out var pinnedEntity) ? (pinnedEntity.TryGetDataBlob<NameDB>(out var pinnedEntityNameDB) ? pinnedEntityNameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(pinFaction) : "<null>";
                        ImGui.Text("Camera is pinned to:");
                        ImGui.SameLine();
                        ImGui.Text(entyName);
                    }
                    else
                    {
                        ImGui.Text("Camera is not pinned to an entity.");
                    }

                    ImGui.Text("Zoom: " + cam.ZoomLevel);

                    ImGui.Text("Raw Cursor Coordinate");
                    System.Numerics.Vector2 mouseCoord = ImGui.GetMousePos();
                    ImGui.Text("x: " + mouseCoord.X);
                    ImGui.SameLine();
                    ImGui.Text("y: " + mouseCoord.Y);

                    ImGui.Text("Cursor World Coordinate:");
                    var mouseWorldCoord = cam.MouseWorldCoordinate_m();
                    ImGui.Text("x" + Stringify.Distance(mouseWorldCoord.X));
                    ImGui.SameLine();
                    ImGui.Text("y" + Stringify.Distance(mouseWorldCoord.Y));
                    var mouseWorldCoord_AU = Distance.MToAU(cam.MouseWorldCoordinate_AU());
                    ImGui.Text("x" + mouseWorldCoord_AU.X + " AU");
                    ImGui.SameLine();
                    ImGui.Text("y" + mouseWorldCoord_AU.Y + " AU");

                    ImGui.Text("Cursor View Coordinate:");
                    ImGui.Text("(WorldCoord - CameraWorldPos) * zoomLevel + viewportCenter");
                    ImGui.Text("(" + mouseWorldCoord.X + "-" + cam.CameraWorldPosition.X + ") *" + cam.ZoomLevel + "+" + cam.ViewPortCenter.X);
                    var mouseViewCoord = cam.ViewCoordinate_m(mouseWorldCoord);
                    ImGui.Text("x" + mouseViewCoord.X + " p");
                    ImGui.SameLine();
                    ImGui.Text("y" + mouseViewCoord.Y + " p");
                    var mouseviewCoord_AU = cam.ViewCoordinate_AU(mouseWorldCoord);
                    ImGui.Text("x" + mouseviewCoord_AU.X + " p");
                    ImGui.SameLine();
                    ImGui.Text("y" + mouseviewCoord_AU.Y + " p");

                    ImGui.Text("Camrera WorldPosition");
                    var camWorldCoord_m = cam.CameraWorldPosition;
                    ImGui.Text("x" + camWorldCoord_m.X + " m");
                    ImGui.SameLine();
                    ImGui.Text("y" + camWorldCoord_m.Y + " m");
                    var camWorldCoord_AU = Distance.MToAU(cam.CameraWorldPosition);
                    ImGui.Text("x" + camWorldCoord_AU.X + " AU");
                    ImGui.SameLine();
                    ImGui.Text("y" + camWorldCoord_AU.Y + " AU");

                }




                ImGui.Text("Suported Special Chars");
                ImGui.Text("Ω, ω, ν, Δ, θ");



                if (ImGui.CollapsingHeader("GraphicTests", ImGuiTreeNodeFlags.CollapsingHeader))
                {
                    var window = GraphicDebugWindow.GetWindow(_uiState);
                    window.Display();
                    window.Enable(true, _uiState);
                }




                // if (ImGui.CollapsingHeader("UI Examples"))
                // {
                //     ImGui.Text("ReOrderable List Exampeles");

                //     ImGui.Text("HoverButtons");
                //     HoverButtons();

                //     ImGui.Text("Static Buttons");
                //     StaticButtons();

                //     ImGui.Text("Buttons Group");
                //     ButtonBox();

                //     ImGui.NewLine();
                //     //ImGui.Text("BorderListOptionsWidget");
                //     BorderListOptionsWiget();

                //     ImGui.NewLine();
                // }

                ImGui.Text("Selected Star System: " + _uiState.SelectedStarSystemId);
                ImGui.Text("Number Of Entites: " + (GameLifecycle.Instance?.SelectedSystem?.EntityCount ?? 0));
                if (GameLifecycle.Instance?.Game == null)
                    ImGui.Text("No local engine game (this is a hosted or joined session).");
                if (ImGui.CollapsingHeader("Log"))
                {
                    ImGui.BeginChild("LogChild", new System.Numerics.Vector2(800, 300), ImGuiChildFlags.Borders);
                    ImGui.Columns(4, "Events", true);
                    ImGui.Text("DateTime");
                    ImGui.NextColumn();
                    ImGui.Text("Faction");
                    ImGui.NextColumn();
                    ImGui.Text("Entity");
                    ImGui.NextColumn();
                    ImGui.Text("Event Message");
                    ImGui.NextColumn();

                    // foreach (var gameEvent in StaticRefLib.EventLog.GetAllEvents())
                    // {

                    //     string entityStr = "";
                    //     if (gameEvent.Entity != null)
                    //     {
                    //         if (gameEvent.EntityName.IsNullOrWhitespace() && gameEvent.Entity.IsValid)
                    //         {
                    //             if (gameEvent.Entity.HasDataBlob<NameDB>())
                    //                 entityStr = gameEvent.Entity.GetDataBlob<NameDB>().DefaultName;
                    //             else
                    //                 entityStr = gameEvent.Entity.Guid.ToString();
                    //         }
                    //         else
                    //         {
                    //             entityStr = gameEvent.EntityName;
                    //         }
                    //     }


                    //     string factionStr = "";
                    //     if (gameEvent.Faction != null)
                    //         if (gameEvent.Faction.HasDataBlob<NameDB>())
                    //             factionStr = gameEvent.Faction.GetDataBlob<NameDB>().DefaultName;
                    //         else
                    //             factionStr = gameEvent.Faction.Guid.ToString();

                    //     ImGui.Separator();
                    //     ImGui.Text(gameEvent.Time.ToString());
                    //         ImGui.NextColumn();
                    //     ImGui.Text(factionStr);
                    //         ImGui.NextColumn();
                    //     ImGui.Text(entityStr);
                    //         ImGui.NextColumn();
                    //     ImGui.TextWrapped(gameEvent.Message);

                    //         ImGui.NextColumn();


                    // }
                    //ImGui.Separator();
                    //ImGui.Columns();
                    ImGui.EndChild();
                }

                ImGui.EndTabItem();
            }
        }

        private void DisplayInstanceProcessorsTab()
        {
            if(SystemState == null) return;

            if(ImGui.BeginTabItem("Instance Processors"))
            {
                if(ImGui.BeginTable("InstanceProcessors", 3, Styles.TableFlags))
                {
                    ImGui.TableSetupColumn("Next Run Time", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("System", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Processor", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableHeadersRow();
                    foreach(var qi in SystemState.StarSystem.ManagerSubpulses.InstanceProcessorsQueue)
                    {
                        var instanceProcess = qi.Item;
                        var s = instanceProcess.Item1;
                        var e = instanceProcess.Item2;

                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui.Text(DateDisplay.FormatDateTime(qi.Time, seconds: true));
                        ImGui.TableSetColumnIndex(1);
                        ImGui.Text(s);
                        ImGui.TableSetColumnIndex(2);
                        ImGui.Text(e.DebuggerDisplay);
                    }
                    ImGui.EndTable();
                }

                ImGui.EndTabItem();
            }
        }

        private void DisplayHotLoopProcessorsTab()
        {
            if(SystemState == null) return;

            if(ImGui.BeginTabItem("HotLoop Processors"))
            {
                if(ImGui.BeginTable("HotLoopProcessors", 4, Styles.TableFlags))
                {
                    ImGui.TableSetupColumn("Next Run Time", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Processor", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Run Frequency", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableHeadersRow();
                    foreach(var (type, dateTime) in SystemState.StarSystem.ManagerSubpulses.HotLoopProcessorsNextRun)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui.Text((dateTime is { } dt ? DateDisplay.FormatDateTime(dt, seconds: true) : "N/A"));
                        ImGui.TableSetColumnIndex(1);
                        ImGui.Text("System");
                        ImGui.TableSetColumnIndex(2);
                        ImGui.Text(type.Name);
                        ImGui.TableSetColumnIndex(3);
                        var runFrequency = SystemState.StarSystem.ManagerSubpulses.GetProcessorRunFrequency(type);
                        ImGui.Text(runFrequency?.ToString() ?? "N/A");
                    }
                    ImGui.EndTable();
                }

                ImGui.EndTabItem();
            }
        }

        private bool EnableDrawSOI()
        {
            if(SelectedEntity == null) return false;
            if (!SelectedEntity.TryGetDataBlob<PositionDB>(out var myPos)) throw new KeyNotFoundException(nameof(PositionDB));

            if(myPos.Parent == null) return false;
            var parent = myPos.Parent;
            if (!SelectedEntity.TryGetDataBlob<NewtonMoveDB>(out var cnmve)) throw new KeyNotFoundException(nameof(NewtonMoveDB));

            var soiradius = parent.GetSOI_AU();
            var colour = new SDL.Color() { R = 0, G = 255, B = 0, A = 100 };
            if (!parent.TryGetDataBlob<PositionDB>(out var parentPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var psoi = new SimpleCircle(new PositionDBAdapter(parentPositionDB), soiradius, colour);
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var pmass = massVolumeDB.MassDry;
            if (!SelectedEntity.TryGetDataBlob<MassVolumeDB>(out var selectedEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var mymass = selectedEntityMassVolumeDB.MassDry;

            var sgp = GeneralMath.StandardGravitationalParameter(pmass + mymass);
            var vel = Distance.KmToM(cnmve.CurrentVector_ms);
            var cpos = myPos.RelativePosition;
            var eccentVector = OrbitMath.EccentricityVector(sgp, cpos, vel);
            double ce = eccentVector.Length();
            var r = cpos.Length();
            var v = vel.Length();

            var ca = 1 / (2 / r - Math.Pow(v, 2) / sgp);
            var cp = EllipseMath.SemiLatusRectum(ca, ce);

            var cAoP = Math.Atan2(eccentVector.Y, eccentVector.X);

            /*
            var pa = pObt.SemiMajorAxis;
            var pe = pObt.Eccentricity;
            var pp = EllipseMath.SemiLatusRectum(pa, pe);
            */
            double θ = EllipseMath.TrueAnomalyAtRadus(soiradius, cp, ce);
            θ += cAoP;

            var x = soiradius * Math.Cos(θ);
            var y = soiradius * Math.Sin(θ);
            if (!parent.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var psoilin = new SimpleLine(new PositionDBAdapter(positionDB), new Orbital.Vector2() { X = x, Y = y }, colour);

            _uiState.SelectedSysMapRender?.UIWidgets.Add(nameof(psoi), psoi);
            _uiState.SelectedSysMapRender?.UIWidgets.Add(nameof(psoilin), psoilin);
            return true;
        }

        // A hosted or joined game has no local engine Game. Clear the lists and leave the
        // window usable rather than throwing (GetInstance runs this on every game load).
        internal void RefreshFactionEntites(GlobalUIState uiState)
        {
            var life = GameLifecycle.Instance;
            if (life?.Game == null || life.Faction == null || life.SelectedSystem == null)
            {
                SystemState = null;
                _factionOwnedEntites = new List<(string name, Entity entity)>();
                _allEntites = new List<(string name, Entity entity, string faction)>();
                return;
            }

            SystemState = life.SelectedSystemState;
            _factionOwnedEntites = new List<(string name, Entity entity)>();
            var factionEntites = life.SelectedSystem.GetFilteredEntities(DataStructures.EntityFilter.Friendly, life.Faction.Id);
            foreach (var entity in factionEntites.ToArray())
            {
                string name = entity.Id.ToString();
                if (entity.TryGetDataBlob<NameDB>(out var entityNameDB))
                {
                    name = entityNameDB.GetName(life.Faction);
                }
                _factionOwnedEntites.Add((name, entity));
            }

            _allEntites = new List<(string name, Entity entity, string faction)>();

            foreach (var entity in life.Game.Factions)
            {
                addEntity(entity.Value);
            }

            foreach (var entity in life.SelectedSystem.GetAllEntites())
            {
                addEntity(entity);
            }

            void addEntity(Entity entity)
            {
                if(entity == null || GameLifecycle.Instance?.Game == null)
                    return;
                string name = entity.Id.ToString();
                if (entity.TryGetDataBlob<NameDB>(out var nameDB))
                {
                    name = nameDB.OwnersName;
                }

                string factionOwner = Guid.Empty.ToString();
                if(entity.FactionOwnerID == Game.NeutralFactionId)
                {
                    factionOwner = "Neutral";
                }
                else if(GameLifecycle.Instance!.Game!.Factions.ContainsKey(entity.FactionOwnerID))
                {
                    if (!GameLifecycle.Instance!.Game!.Factions[entity.FactionOwnerID].TryGetDataBlob<NameDB>(out var nameDB2)) throw new KeyNotFoundException(nameof(NameDB));
                    factionOwner = nameDB2.OwnersName;
                }
                _allEntites.Add((name, entity, factionOwner));
            }
        }

                private int _hvSelectedIndex = -1;
        void HoverButtons()
        {

            ImGui.BeginChild("Hover Buttons");

            int loopto = _listfoo.Count;
            if (_hvSelectedIndex >= _listfoo.Count)
                _hvSelectedIndex = -1;
            if (_hvSelectedIndex > -1)
                loopto = _hvSelectedIndex;


            float heightt = ImGui.GetTextLineHeightWithSpacing() * loopto;

            var spacingH = ImGui.GetTextLineHeightWithSpacing() - ImGui.GetTextLineHeight();

            float hoverHeigt = ImGui.GetTextLineHeightWithSpacing() + spacingH * 3;

            float heightb = ImGui.GetTextLineHeightWithSpacing() * (_listfoo.Count - loopto - 1);
            float colomnWidth0 = 300;

            for (int i = 0; i < loopto; i++)
            {
                ImGui.BeginChild("TopItems", new System.Numerics.Vector2(400, heightt));
                ImGui.Columns(2, "##debug-top-" + i, true);
                ImGui.SetColumnWidth(0, 300);

                ImGui.BeginGroup();
                var cpos = ImGui.GetCursorPos();
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ChildBg));
                ImGui.Button("##ht"+i, new System.Numerics.Vector2(colomnWidth0 - spacingH, ImGui.GetTextLineHeightWithSpacing()));
                ImGui.PopStyleColor();
                ImGui.SetCursorPos(cpos);
                ImGui.Text(_listfoo[i].name);
                ImGui.EndGroup();

                if (ImGui.IsItemHovered())
                {
                    _hvSelectedIndex = i;
                }

                ImGui.NextColumn();
                ImGui.NextColumn();


                ImGui.EndChild();
            }


            if (_hvSelectedIndex > -1)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0.5f);
                ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 2f);
                ImGui.BeginChild("Buttons", new System.Numerics.Vector2(400, hoverHeigt), ImGuiChildFlags.Borders);
                ImGui.Columns(2, "##debug-hover-buttons", true);
                ImGui.SetColumnWidth(0, 300);

                var queueItem = _listfoo[_hvSelectedIndex];

                ImGui.BeginGroup();
                ImGui.Text(_listfoo[_hvSelectedIndex].name);
                ImGui.EndGroup();

                ImGui.NextColumn();

                ImGui.BeginGroup();

                if (ImGui.SmallButton("^" + "##hv" + _hvSelectedIndex) && _hvSelectedIndex > 0)
                {
                    _listfoo.RemoveAt(_hvSelectedIndex);
                    _listfoo.Insert(_hvSelectedIndex - 1, queueItem);
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("v" + "##hv" + _hvSelectedIndex) && _hvSelectedIndex < _listfoo.Count - 1)
                {

                    _listfoo.RemoveAt(_hvSelectedIndex);
                    _listfoo.Insert(_hvSelectedIndex + 1, queueItem);
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("x" + "##hv" + _hvSelectedIndex))
                {
                    _listfoo.RemoveAt(_hvSelectedIndex);
                }

                ImGui.EndGroup();
                if (ImGui.IsItemHovered())
                {
                    //_hvSelectedIndex = _hvSelectedIndex;
                }

                ImGui.NextColumn();

                ImGui.EndChild();
                ImGui.PopStyleVar(2);


                for (int i = _hvSelectedIndex + 1; i < _listfoo.Count; i++)
                {
                    ImGui.BeginChild("Bottom", new System.Numerics.Vector2(400, heightb));
                    ImGui.Columns(2, "##debug-bottom-" + i, true);
                    ImGui.SetColumnWidth(0, 300);

                    ImGui.BeginGroup();
                    var cpos = ImGui.GetCursorPos();
                    ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ChildBg));
                    ImGui.Button("##hb" + i, new System.Numerics.Vector2(colomnWidth0 - spacingH, ImGui.GetTextLineHeightWithSpacing()));
                    ImGui.PopStyleColor();
                    ImGui.SetCursorPos(cpos);
                    ImGui.Text(_listfoo[i].name);
                    ImGui.EndGroup();

                    if (ImGui.IsItemHovered())
                    {
                        _hvSelectedIndex = i;
                    }

                    ImGui.NextColumn();
                    ImGui.NextColumn();

                    ImGui.EndChild();
                }

            }
        }

        void StaticButtons()
        {
                int selectedItem = -1;
                for (int i = 0; i < _listfoo.Count; i++)
                {
                    string name = _listfoo[i].name;
                    int number = _listfoo[i].count;

                    /*
                    if (ImGui.Selectable(name, selectedItem == i, ImGuiSelectableFlags.SpanAllColumns))
                    {
                        selectedItem = i;
                    }
                    */
                    ImGui.Text(name);

                    bool hovered = ImGui.IsItemHovered();
                    if (hovered)
                        selectedItem = i;

                    ImGui.NextColumn();
                    ImGui.Text(number.ToString());


                    ImGui.SameLine();
                    if (ImGui.SmallButton("+##sb" + i)) //todo: imagebutton
                    {
                        _listfoo[i] = (name, _listfoo[i].count + 1);

                    }
                    ImGui.SameLine();
                    if (ImGui.SmallButton("-##sb" + i) && number > 0) //todo: imagebutton
                    {
                        _listfoo[i] = (name, _listfoo[i].count - 1);

                    }
                    ImGui.SameLine();
                    if (ImGui.SmallButton("x##sb" + i)) //todo: imagebutton
                    {
                        _listfoo.RemoveAt(i);

                    }

                    if (i > 0)
                    {
                        ImGui.SameLine();
                        if (ImGui.SmallButton("^##sb" + i)) //todo: imagebutton
                        {

                            (string name, int count) item = _listfoo[i];
                            _listfoo.RemoveAt(i);
                            _listfoo.Insert(i - 1, item);


                        }
                    }


                    if (_listfoo.Count <= i)
                    {
                        ImGui.SameLine();
                        if (ImGui.SmallButton("v##sb" + i)) //todo: imagebutton
                        {
                            (string name, int count) item = _listfoo[i];
                            _listfoo.RemoveAt(i);
                            _listfoo.Insert(i + 1, item);
                        }
                    }

                    ImGui.NextColumn();

                }
        }

        private (string name, int count) _bbselectedItem;
        private int _bbSelectedIndex = -1;
        void ButtonBox()
        {

            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4f);
            ImGui.BeginChild("ButtonBoxList", new System.Numerics.Vector2(280, 100), ImGuiChildFlags.Borders, ImGuiWindowFlags.ChildWindow);
            ImGui.Columns(2, "##debug-button-box", true);
            for (int i = 0; i < _listfoo.Count; i++)
            {

                bool selected = _bbSelectedIndex == i;

                if (ImGui.Selectable(_listfoo[i].name, ref selected))
                {
                    _bbselectedItem = _listfoo[i];
                    _bbSelectedIndex = i;
                }

            }


            ImGui.EndChild();
            ImGui.SameLine();

            ImGui.BeginChild("Buttons##bb", new System.Numerics.Vector2(116, 100), ImGuiChildFlags.Borders, ImGuiWindowFlags.ChildWindow);
            ImGui.BeginGroup();
            //if (ImGui.ImageButton(_uiState.UpImg(), new Vector2(16, 8)))
            if (ImGui.Button("^" + "##bb" + _bbSelectedIndex))
            {
                (string name, int count) item = _listfoo[_bbSelectedIndex];
                _listfoo.RemoveAt(_bbSelectedIndex);
                _listfoo.Insert(_bbSelectedIndex - 1, item);
                _bbSelectedIndex--;
            }
            //if (ImGui.ImageButton(_uiState.DnImg(), new Vector2(16, 8)))
            if (ImGui.Button("v" + "##bb" + _bbSelectedIndex))
            {
                (string name, int count) item = _listfoo[_bbSelectedIndex];
                _listfoo.RemoveAt(_bbSelectedIndex);
                _listfoo.Insert(_bbSelectedIndex + 1, item);
                _bbSelectedIndex++;
            }
            ImGui.EndGroup();
            ImGui.SameLine();
            //if (ImGui.ImageButton(_uiState.RepeatImg(), new Vector2(16, 16)))
            if (ImGui.Button("+" + "##bb" + _bbSelectedIndex))
            {
                //_refineryVM.CurrentJobSelectedItem.ChangeRepeat(!_refineryVM.CurrentJobSelectedItem.Repeat);
                _listfoo[_bbSelectedIndex] = (_bbselectedItem.name, _bbselectedItem.count + 1);
            }

            ImGui.SameLine();
            //if (ImGui.ImageButton(_uiState.CancelImg(), new Vector2(16, 16)))
            if (ImGui.Button("-" + "##bb" + _bbSelectedIndex))
            {
                //_refineryVM.CurrentJobSelectedItem.CancelJob();
                _listfoo[_bbSelectedIndex] = (_bbselectedItem.name, _bbselectedItem.count - 1);
            }



            ImGui.EndGroup();

            ImGui.EndChild();


            ImGui.PopStyleVar();

        }

        private int _bloSelectedIndex = -1;
        void BorderListOptionsWiget()
        {


            string[] items = new string[_listfoo.Count];
            for (int i = 0; i < _listfoo.Count; i++)
            {
                items[i] = _listfoo[i].name;
            }
            ImGui.Indent(5);
            BorderGroup.Begin("List Options: ");
            BorderListOptions.Begin("blo", items, ref _bloSelectedIndex, 64);
            var s1 = ImGui.GetCursorPos();
            if(_bloSelectedIndex >=0)
            {
                if (ImGui.Button("^"))
                {
                    (string name, int count) item = _listfoo[_bloSelectedIndex];
                    _listfoo.RemoveAt(_bloSelectedIndex);
                    _listfoo.Insert(_bloSelectedIndex - 1, item);
                    _bloSelectedIndex--;
                }

                ImGui.SameLine();
                if (ImGui.Button("v"))
                {
                    (string name, int count) item = _listfoo[_bloSelectedIndex];
                    _listfoo.RemoveAt(_bloSelectedIndex);
                    _listfoo.Insert(_bloSelectedIndex + 1, item);
                    _bloSelectedIndex++;
                }

                ImGui.Text(_listfoo[_bloSelectedIndex].count.ToString());
                ImGui.SameLine();
                if (ImGui.Button("+"))
                {

                    _listfoo[_bloSelectedIndex] = (_listfoo[_bloSelectedIndex].name, _listfoo[_bloSelectedIndex].count + 1);
                }

                ImGui.SameLine();
                if (ImGui.Button("-"))
                {
                    _listfoo[_bloSelectedIndex] = (_listfoo[_bloSelectedIndex].name, _listfoo[_bloSelectedIndex].count - 1);
                }
            }

            var s2 = ImGui.GetCursorPos();
            BorderListOptions.End(s2-s1);

            BorderGroup.End(137);
            ImGui.Unindent(5);

        }

        /// <summary>
        /// Dev tools for a doom asteroid: its state, a scan and a detection (officer comms) for the player's faction, and impact now (no 50-year wait).
        /// The entity may be the asteroid itself or a sensor contact on it.
        /// </summary>
        static void DoomAsteroidTools(Entity selected)
        {
            var entity = selected.TryGetDataBlob<SensorInfoDB>(out var contact) ? contact.DetectedEntity : selected;
            if (!entity.IsValid || !entity.TryGetDataBlob<Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB>(out var doom))
                return;
            ImGui.Separator();
            ImGui.Text($"Doom asteroid: {doom.State}, impact on {doom.TargetName} {doom.PredictedImpactDate:yyyy-MM-dd}");
            ImGui.Text($"Mass {doom.MassKg:E3} kg ({doom.MassKg / doom.InitialMassKg:P3}), integrity {doom.Integrity:P2}, "
                       + $"delta-v {doom.DeflectionDeltaVMs * 1000:N3} mm/s, miss {Pulsar4X.DoomAsteroid.DoomAsteroidDamage.PredictedMissDistanceM(doom, entity.StarSysDateTime) / 1000:N0} km");
            ImGui.Text($"Alien core: {(doom.AlienCoreDestroyed ? "destroyed" : "intact")}, found by {doom.AlienTechFoundBy.Count} faction(s), {doom.HitCount} hits"
                       + (doom.LastHitOutcome.Length > 0 ? $" (last: {doom.LastHitOutcome})" : "") + "; "
                       + $"detected by {doom.DetectedBy.Count} faction(s)"
                       + (doom.LateDiscoveryDate is { } late ? $"; an NPC makes it public {late:yyyy-MM-dd}" : "")
                       + (doom.LateDiscoveryBy is { } by ? $"; made public by faction {by}" : ""));
            var faction = GameLifecycle.Instance?.Faction;
            if (faction != null && ImGui.Button("Scan for alien tech"))
                Pulsar4X.DoomAsteroid.DoomAsteroidScan.Scan(entity, faction.Id, entity.StarSysDateTime);
            ImGui.SameLine();
            if (faction != null && doom.IsThreat && !doom.DetectedBy.ContainsKey(faction.Id) && ImGui.Button("Detect now"))
                Pulsar4X.DoomAsteroid.DoomAsteroidComms.Detected(entity, faction.Id, entity.StarSysDateTime);
            ImGui.SameLine();
            if (doom.IsThreat && ImGui.Button("Impact now"))
                Pulsar4X.DoomAsteroid.DoomAsteroidProcessor.Impact(entity);
        }

        public override void OnSystemTickChange(DateTime newDate)
        {

            if(SystemState == null) return;
        }
    }
}

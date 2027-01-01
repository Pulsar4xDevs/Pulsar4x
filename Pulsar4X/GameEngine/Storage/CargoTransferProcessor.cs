using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Orbital;
using Pulsar4X.Extensions;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Storage
{
    public class CargoTransferProcessor : IHotloopProcessor
    {
        public static CargoDefinitionsLibrary CargoDefs;

        public TimeSpan RunFrequency
        {
            get { return TimeSpan.FromMinutes(1); }
        }

        public TimeSpan FirstRunOffset => TimeSpan.FromHours(0);

        public Type GetParameterType => typeof(CargoTransferDB);

        public void Init(Game game)
        {
            //unneeded
        }
        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            List<CargoTransferDB> dblist = manager.GetAllDataBlobsOfType<CargoTransferDB>();
            // Cargo transfer rate 1219: deltaSeconds is only the time since the system's previous sub-step. This pass runs once per
            // RunFrequency (ten times that in a Background system), so it can span many sub-steps: each transfer is paid for the
            // time since its own last pass instead. The sub-step this pass runs at, as OrbitProcessor reads it (the system's date
            // is still the previous sub-step's while the hotloops run).
            DateTime now = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            foreach(var db in dblist)
            {
                var seconds = new int[db.Lines.Count];
                for (int i = 0; i < db.Lines.Count; i++)
                {
                    var line = db.Lines[i];
                    seconds[i] = deltaSeconds;
                    if (line.PaidUpTo == default)
                        line.PaidUpTo = now;
                    else
                    {
                        // Whole seconds; the part of a second left over stays owed to the next pass.
                        seconds[i] = Math.Max(0, (int)(now - line.PaidUpTo).TotalSeconds);
                        line.PaidUpTo = line.PaidUpTo.AddSeconds(seconds[i]);
                    }
                }
                ProcessLines(db, i => seconds[i]);
            }
            return dblist.Count;
        }
        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (!entity.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            ProcessEntity(cargoTransferDB, deltaSeconds);
        }

        /// <summary>Every line of <paramref name="transferDB"/> for <paramref name="deltaSeconds"/>, the end's rate shared between them.</summary>
        public void ProcessEntity(CargoTransferDB transferDB, int deltaSeconds)
            => ProcessLines(transferDB, _ => deltaSeconds);

        /// <summary>
        /// Concurrent transfers 1222: an end moves at its own rate however many transfers it runs, so each line still moving gets an
        /// even share of it (fuel beside cargo on one ship; a colony loading two ships). A line with nothing left in escrow takes no
        /// share, so the end's total never goes over its rate.
        /// </summary>
        void ProcessLines(CargoTransferDB transferDB, Func<int, int> secondsOf)
        {
            var lines = transferDB.Lines.ToArray();
            double share = ShareOf(transferDB);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!StillMoving(lines[i].TransferData))
                    continue;
                ProcessLine(transferDB, lines[i], secondsOf(i), share);
            }
        }

        /// <summary>Concurrent transfers 1222: the share of an end's rate each of its moving lines gets (1 for one line).</summary>
        internal static double ShareOf(CargoTransferDB transferDB)
            => 1.0 / Math.Max(1, transferDB.Lines.Count(line => StillMoving(line.TransferData)));

        /// <summary>How many ordered transfers are moving cargo at this end now.</summary>
        internal static int MovingLines(Entity end)
            => end.TryGetDataBlob<CargoTransferDB>(out var transferDB) ? transferDB.Lines.Count(line => StillMoving(line.TransferData)) : 0;

        static bool StillMoving(CargoTransferDataDB data)
        {
            if (data == null)
                return false;
            foreach (var held in data.EscroHeldInPrimary)
                if (held.count > 0)
                    return true;
            foreach (var held in data.EscroHeldInSecondary)
                if (held.count > 0)
                    return true;
            return false;
        }

        void ProcessLine(CargoTransferDB transferDB, CargoTransferLine line, int deltaSeconds, double share)
        {
            var transferData = line.TransferData;
            var primary = transferData.PrimaryEntity;
            var secondary = transferData.SecondaryEntity;
            var store = transferDB.ParentStorageDB;
            var self = transferDB.OwningEntity;
            // Shuttlebay rework 1219: only this end's bays whose own range covers the delta-v work the transfer.
            // Spaceport rework 1219: between a colony on the ground and orbit each way has its own rate (SurfaceLaunch).
            // Crew plan phase 3: a ship's shuttlebays short of crew move cargo at F² (rate only, not range).
            // Concurrent transfers 1222: times this line's share of the end's rate.
            var leg = SurfaceLaunch.LegOf(primary, secondary);
            double crew = (self is { } owner ? Pulsar4X.Ships.ShipCrew.WorkRate(owner) : 1) * share;
            double toSecondary = SurfaceLaunch.EndRate(self!, store, primary, secondary, leg) * crew;
            double toPrimary = leg.Surface == null ? toSecondary : SurfaceLaunch.EndRate(self!, store, secondary, primary, leg) * crew;
            // Overlap audit M5: a rack's hoists move only ordnance, out of their own budget, before the ordinary rate takes the rest.
            MoveByHoists(transferData, line, OrdnanceHoistAtb.RateOf(self, leg) * crew * deltaSeconds);
            // ADA-352: a colony's own Spaceport burns its launch fuel for what it moves, per kg (SpaceportFuel); what the fuel left
            // cannot pay for waits. The way up is paid first.
            string? launchFuel = null;
            double fuelPerKgToSecondary = 0, fuelPerKgToPrimary = 0, fuelLeft = 0;
            if (SpaceportFuel.Burns(self, store, leg))
            {
                launchFuel = SpaceportFuel.FuelIdOf(self!);
                double ve = SpaceportFuel.ExhaustVelocity_mps(self!, launchFuel);
                double up = SpaceportFuel.FuelPerKg(SpaceportFuel.UpDv_mps(leg), ve);
                double down = SpaceportFuel.FuelPerKg(SpaceportFuel.DownDv_mps(leg), ve);
                bool upIsToSecondary = primary == self;
                fuelPerKgToSecondary = upIsToSecondary ? up : down;
                fuelPerKgToPrimary = upIsToSecondary ? down : up;
                fuelLeft = SpaceportFuel.Available_kg(self!, launchFuel);
                double seconds = Math.Max(1, deltaSeconds);
                double upRate = upIsToSecondary ? toSecondary : toPrimary;
                if (up > 0)
                    upRate = Math.Min(upRate, fuelLeft / up / seconds);
                double afterUp = Math.Max(0, fuelLeft - upRate * seconds * up);
                double downRate = upIsToSecondary ? toPrimary : toSecondary;
                if (down > 0)
                    downRate = Math.Min(downRate, afterUp / down / seconds);
                toSecondary = upIsToSecondary ? upRate : downRate;
                toPrimary = upIsToSecondary ? downRate : upRate;
            }
            double escrowToSecondary = launchFuel != null ? EscrowMass(transferData.EscroHeldInPrimary) : 0;
            double escrowToPrimary = launchFuel != null ? EscrowMass(transferData.EscroHeldInSecondary) : 0;
            // Prefab drop pods 1219: drop pods going down from orbit also have their own way (DropPods), and take the better one.
            double podsToSecondary = leg.Surface == null ? 0 : DropPods.EndRate(self!, store, primary, secondary, leg) * crew;
            double podsToPrimary = leg.Surface == null ? 0 : DropPods.EndRate(self!, store, secondary, primary, leg) * crew;
            if (podsToSecondary <= toSecondary)
                podsToSecondary = 0;
            if (podsToPrimary <= toPrimary)
                podsToPrimary = 0;
            if (toSecondary <= 0 && toPrimary <= 0 && podsToSecondary <= 0 && podsToPrimary <= 0)
                return;//early out if we're out of range or no more mass to move.

            // Work done on a unit that one pass could not pay for is kept for the next pass.
            // Without it a unit heavier than rate x pass length (a 2000 kg prefab on a 3 kg/s ship
            // gets 180 kg a minute) never moved, because only whole units move.
            double heaviestPending;
            double leftover;
            if (podsToSecondary > 0 || podsToPrimary > 0)
            {
                // Each way its own budget at the better of its two rates; drop pods spend it first, other cargo only up to the
                // ordinary rate. The carried work goes with the way that moves (down first).
                double outRate = Math.Max(toSecondary, podsToSecondary), inRate = Math.Max(toPrimary, podsToPrimary);
                double outward = outRate > 0 ? outRate * deltaSeconds + line.CarriedWork_kg : 0;
                double inward = inRate > 0 ? inRate * deltaSeconds + (outRate > 0 ? 0 : line.CarriedWork_kg) : 0;
                if (outward > 0)
                    outward -= MoveWay(transferData.EscroHeldInPrimary, transferData.SecondaryStorageDB, transferData.PrimaryStorageDB, outward,
                        toSecondary * deltaSeconds, podsToSecondary > 0, leg, transferData.PackingIds);
                if (inward > 0)
                    inward -= MoveWay(transferData.EscroHeldInSecondary, transferData.PrimaryStorageDB, transferData.SecondaryStorageDB, inward,
                        toPrimary * deltaSeconds, podsToPrimary > 0, leg, transferData.PackingIds);
                heaviestPending = Math.Max(outRate > 0 ? HeaviestPendingUnit(transferData.EscroHeldInPrimary, toSecondary <= 0 ? DropPods.IsDropPod : null) : 0,
                    inRate > 0 ? HeaviestPendingUnit(transferData.EscroHeldInSecondary, toPrimary <= 0 ? DropPods.IsDropPod : null) : 0);
                leftover = outward + inward;
            }
            else if (toSecondary == toPrimary)
            {
                double massTransferable = toSecondary * deltaSeconds + line.CarriedWork_kg;
                massTransferable -= MoveFromEscro(transferData.EscroHeldInPrimary, transferData.SecondaryStorageDB, transferData.PrimaryStorageDB, massTransferable, transferData.PackingIds);
                massTransferable -= MoveFromEscro(transferData.EscroHeldInSecondary, transferData.PrimaryStorageDB, transferData.SecondaryStorageDB, massTransferable, transferData.PackingIds);
                heaviestPending = Math.Max(HeaviestPendingUnit(transferData.EscroHeldInPrimary), HeaviestPendingUnit(transferData.EscroHeldInSecondary));
                leftover = massTransferable;
            }
            else
            {
                // Each way its own budget; the carried work goes with the way that moves (down first).
                double outward = toSecondary > 0 ? toSecondary * deltaSeconds + line.CarriedWork_kg : 0;
                double inward = toPrimary > 0 ? toPrimary * deltaSeconds + (toSecondary > 0 ? 0 : line.CarriedWork_kg) : 0;
                if (outward > 0)
                    outward -= MoveFromEscro(transferData.EscroHeldInPrimary, transferData.SecondaryStorageDB, transferData.PrimaryStorageDB, outward, transferData.PackingIds);
                if (inward > 0)
                    inward -= MoveFromEscro(transferData.EscroHeldInSecondary, transferData.PrimaryStorageDB, transferData.SecondaryStorageDB, inward, transferData.PackingIds);
                heaviestPending = Math.Max(toSecondary > 0 ? HeaviestPendingUnit(transferData.EscroHeldInPrimary) : 0,
                    toPrimary > 0 ? HeaviestPendingUnit(transferData.EscroHeldInSecondary) : 0);
                leftover = outward + inward;
            }

            // Carry only what could still be part-way into one unit of what is left in escrow.
            line.CarriedWork_kg = heaviestPending > 0 ? Math.Clamp(leftover, 0, heaviestPending) : 0;

            if (launchFuel != null)
            {
                double movedToSecondary = Math.Max(0, escrowToSecondary - EscrowMass(transferData.EscroHeldInPrimary));
                double movedToPrimary = Math.Max(0, escrowToPrimary - EscrowMass(transferData.EscroHeldInSecondary));
                double burn = movedToSecondary * fuelPerKgToSecondary + movedToPrimary * fuelPerKgToPrimary;
                SpaceportFuel.Burn(self!, launchFuel, Math.Min(burn, fuelLeft));
            }

            // Prefab drop pods exit 1219: a pass of a drop, noted on the end that drops for the map's drop pods (visual only).
            if (podsToSecondary > 0 && self == primary)
                DropPodExits.Note(primary, secondary, line, leg, podsToSecondary);
            else if (podsToPrimary > 0 && self == secondary)
                DropPodExits.Note(secondary, primary, line, leg, podsToPrimary);

            UpdateMassFuelAndDeltaV(primary);
            UpdateMassFuelAndDeltaV(secondary);
            // Passengers the colony could not take were put back in the hold (PutUnitsBack): rebook their life support.
            Pulsar4X.Ships.ShipCrew.RefreshLifeSupport(primary);
            Pulsar4X.Ships.ShipCrew.RefreshLifeSupport(secondary);
        }

        /// <summary>Overlap audit M5: one end's ordnance hoists (<see cref="OrdnanceHoistAtb"/>) move <paramref name="work_kg"/> of the line's ordnance, either way; what does not pay for a whole missile is kept for the next pass.</summary>
        private void MoveByHoists(CargoTransferDataDB transferData, CargoTransferLine line, double work_kg)
        {
            if (work_kg <= 0)
                return;
            double budget = work_kg + line.CarriedHoistWork_kg;
            double left = budget;
            left -= MoveFromEscro(transferData.EscroHeldInPrimary, transferData.SecondaryStorageDB, transferData.PrimaryStorageDB, left, transferData.PackingIds, OrdnanceHoistAtb.Moves);
            left -= MoveFromEscro(transferData.EscroHeldInSecondary, transferData.PrimaryStorageDB, transferData.SecondaryStorageDB, left, transferData.PackingIds, OrdnanceHoistAtb.Moves);
            double heaviestPending = Math.Max(HeaviestPendingUnit(transferData.EscroHeldInPrimary, OrdnanceHoistAtb.Moves),
                HeaviestPendingUnit(transferData.EscroHeldInSecondary, OrdnanceHoistAtb.Moves));
            line.CarriedHoistWork_kg = Math.Clamp(left, 0, heaviestPending);
            if (left < budget)
            {
                UpdateMassFuelAndDeltaV(transferData.PrimaryEntity);
                UpdateMassFuelAndDeltaV(transferData.SecondaryEntity);
            }
        }

        /// <summary>ADA-352: the mass (kg) still waiting in <paramref name="escroList"/>.</summary>
        private static double EscrowMass(SafeList<(ICargoable item, long count, double mass)> escroList)
        {
            double mass = 0;
            for (int index = 0; index < escroList.Count; index++)
                mass += escroList[index].mass;
            return mass;
        }

        /// <summary>
        /// The most work one pass may have to carry over for <paramref name="escroList"/>: its heaviest unit, or for packed cargo a
        /// whole drop pod of packs (it is dropped in whole pods).
        /// </summary>
        private static double HeaviestPendingUnit(SafeList<(ICargoable item, long count, double mass)> escroList, Func<ICargoable, bool>? only = null)
        {
            double heaviest = 0;
            for (int index = 0; index < escroList.Count; index++)
            {
                var tuple = escroList[index];
                if (tuple.item == null || tuple.count <= 0 || (only != null && !only(tuple.item)))
                    continue;
                double unit = tuple.item is PackedCargo packed ? Math.Min(tuple.count, PacksPerPod(packed)) * packed.MassPerUnit : tuple.item.MassPerUnit;
                heaviest = Math.Max(heaviest, unit);
            }
            return heaviest;
        }

        /// <summary>Cargo drop pods 1219: packs of <paramref name="packed"/> in one drop pod (<see cref="Pulsar4X.Api.DropPodPacking.KgPerPod"/> of goods).</summary>
        private static long PacksPerPod(PackedCargo packed)
            => Math.Max(1, (long)(Pulsar4X.Api.DropPodPacking.KgPerPod / packed.ContentKgPerPack + 1e-9));

        /// <summary>
        /// Prefab drop pods 1219: one way of a transfer where drop pods do better than the ordinary rate (<paramref name="podsDropped"/>):
        /// the drop pods first, out of the whole <paramref name="budget"/>, then other cargo with what is left, up to
        /// <paramref name="ordinaryBudget"/> (the ordinary rate's share). Returns the mass accounted.
        /// </summary>
        private double MoveWay(SafeList<(ICargoable item, long count, double mass)> escroList, CargoStorageDB moveTo, CargoStorageDB moveFrom,
            double budget, double ordinaryBudget, bool podsDropped, SurfaceLaunch.Leg leg, HashSet<int> packing)
        {
            if (!podsDropped)
                return MoveFromEscro(escroList, moveTo, moveFrom, budget, packing);
            double spent = MoveFromEscro(escroList, moveTo, moveFrom, budget, packing, DropPods.IsDropPod, leg);
            double rest = Math.Min(budget - spent, ordinaryBudget);
            if (rest > 0)
                spent += MoveFromEscro(escroList, moveTo, moveFrom, rest, packing, item => !DropPods.IsDropPod(item));
            return spent;
        }

        /// <summary>
        /// Moves what <paramref name="massTransferable"/> pays for out of escrow into <paramref name="moveTo"/>. Cargo drop pods 1219:
        /// a <see cref="PackedCargo"/> line in <paramref name="packing"/> was taken from <paramref name="moveFrom"/> as the open goods;
        /// packed cargo reaching a colony unpacks there (<see cref="DropPods.Unpack"/>).
        /// </summary>
        private double MoveFromEscro(SafeList<(ICargoable item, long count, double mass)> escroList, CargoStorageDB moveTo, CargoStorageDB moveFrom, double massTransferable,
            HashSet<int> packing, Func<ICargoable, bool>? only = null, SurfaceLaunch.Leg? droppedAcross = null)
        {
            double totalMassXfered = 0;
            for (int index = 0; index < escroList.Count; index++)
            {
                (ICargoable cargoItem, long count, double mass) tuple = escroList[index];
                var cargoItem = tuple.cargoItem;
                if (cargoItem == null || tuple.count <= 0 || cargoItem.MassPerUnit <= 0)
                    continue;
                if (only != null && !only(cargoItem))
                    continue;

                double itemMassPerUnit = cargoItem.MassPerUnit;
                double massToXfer = Math.Min(massTransferable, tuple.mass);
                // Cargo drop pods 1219: what the source gave up, the open goods when the line is packed as it leaves.
                var packedCargo = cargoItem as PackedCargo;
                var sourceItem = packedCargo != null && packing.Contains(packedCargo.ID) ? packedCargo.Contents : cargoItem;
                long sourcePerUnit = sourceItem == cargoItem ? 1 : packedCargo!.UnitsPerPack;
                long partsPerUnit = sourceItem == cargoItem ? 0 : packedCargo!.ShellKg;
                bool unpacks = DropPods.UnpacksOn(cargoItem, moveTo.OwningEntity);
                // People land on a colony's books. The colony has no passenger store, so its free
                // mass is not the limit. Warehouse goods still stop at the destination's free mass.
                bool landing = IsPassengerLanding(cargoItem, moveTo);
                bool fromBooks = IsPassengerBooks(cargoItem, moveFrom);
                // Prefab drop pods 1219: a drop-pod facility arriving at a colony is never refused for room (DropPods.Land).
                bool deploys = DropPods.DeploysOn(cargoItem, moveTo.OwningEntity);
                if (!landing && !deploys && !unpacks)
                    massToXfer = Math.Min(massToXfer, CargoMath.GetFreeMass(moveTo, cargoItem));

                // Whole units only. Ceiling left one unit in escrow forever when a float remainder
                // was just under one item, and that leftover was then subtracted from free space again.
                long affordable = (long)Math.Floor((massToXfer + 1e-6) / itemMassPerUnit);
                long countToXfer = Math.Min(tuple.count, Math.Max(0, affordable));
                // Cargo drop pods 1219: dropped packed cargo leaves in whole pods; only the last may be part full.
                if (droppedAcross != null && packedCargo != null && countToXfer < tuple.count)
                    countToXfer -= countToXfer % PacksPerPod(packedCargo);
                long itemsLeft = tuple.count - countToXfer;
                double massLeft = itemsLeft == 0 ? 0 : tuple.mass - countToXfer * itemMassPerUnit;
                if (massLeft < 0)
                    massLeft = 0;
                escroList[index] = (cargoItem, itemsLeft, massLeft);

                long moved;
                if (countToXfer <= 0)
                {
                    moved = 0;
                }
                else if (landing)
                {
                    var colony = moveTo.OwningEntity!;
                    var ship = moveFrom.OwningEntity!;
                    long landed = PassengerAdapter.LandAvailable(colony, ship, (SpeciesCargo)cargoItem, countToXfer);
                    long staying = countToXfer - landed;
                    // Volume was never freed. Put the people the colony cannot take back in the hold.
                    if (staying > 0)
                        PutUnitsBack(moveFrom, cargoItem, staying);
                    moved = landed;
                    // Construction bay seeding 1219: colonists dropped in drop pods, for the colony view's landing animation.
                    if (landed > 0 && droppedAcross is { } peopleLeg)
                        DropPods.RecordLanding(colony, cargoItem, landed, deployed: false, peopleLeg);
                }
                else if (deploys)
                {
                    // Construction bay seeding 1219: a self-deploying prefab dropped by drop pod sets itself up; any other lands packed,
                    // in the warehouse or on the ground beside it. Its pods become part of the facility, so they leave no scrap.
                    var colony = moveTo.OwningEntity!;
                    var (packed, setUp) = DropPods.Land(colony, moveTo, cargoItem, countToXfer, dropped: droppedAcross != null);
                    moved = packed + setUp;
                    if (moved < countToXfer)
                        PutUnitsBack(moveFrom, cargoItem, countToXfer - moved);
                    if (droppedAcross is { } leg)
                    {
                        // Recorded for the colony view's landing animation: a pass's units of one design are one salvo.
                        if (packed > 0)
                            DropPods.RecordLanding(colony, cargoItem, packed, deployed: false, leg);
                        if (setUp > 0)
                            DropPods.RecordLanding(colony, cargoItem, setUp, deployed: true, leg);
                    }
                }
                else if (unpacks)
                {
                    // Cargo drop pods 1219: the goods go into the colony's stores, the shells of dropped pods become scrap.
                    var colony = moveTo.OwningEntity!;
                    moved = DropPods.Unpack(moveTo, packedCargo!, countToXfer);
                    if (moved < countToXfer)
                    {
                        PutUnitsBack(moveFrom, sourceItem, (countToXfer - moved) * sourcePerUnit);
                        DropPods.ReturnParts(moveFrom, (countToXfer - moved) * partsPerUnit);
                    }
                    if (moved > 0 && droppedAcross is { } cargoLeg)
                    {
                        DropPods.ScrapShells(colony, packedCargo!, moved, cargoLeg.Atmosphere);
                        DropPods.RecordLanding(colony, cargoItem, moved, deployed: false, cargoLeg);
                    }
                }
                else
                {
                    // Cargo drop pods 1219: packs stack with the ones the destination already holds of those goods, with the same shell.
                    var arriving = packedCargo != null ? PackedCargo.All(moveTo, packedCargo.Contents.ID).Find(p => p.ShellKg == packedCargo.ShellKg) ?? packedCargo : cargoItem;
                    long before = moveTo.GetUnitsStored(arriving, false);
                    long added = moveTo.AddCargoByUnit(arriving, countToXfer);
                    // A blended good (scrap, food, luxuries) carries the source pile's shares (a proportional slice).
                    if (packedCargo == null && Blends.IsBlended(cargoItem))
                        Blends.Received(moveTo, cargoItem, before, added, Blends.Of(moveFrom, cargoItem));
                    long staying = countToXfer - added;
                    if (added > 0 && droppedAcross is { } leg && moveTo.OwningEntity is { } colony && DropPods.IsDropPod(cargoItem))
                        DropPods.RecordLanding(colony, cargoItem, added, deployed: false, leg);
                    if (staying > 0)
                    {
                        if (fromBooks && cargoItem is SpeciesCargo passengers)
                            ReturnPeople(moveFrom.OwningEntity!, passengers, staying);
                        else
                        {
                            PutUnitsBack(moveFrom, sourceItem, staying * sourcePerUnit);
                            DropPods.ReturnParts(moveFrom, staying * partsPerUnit);
                        }
                    }
                    moved = added;
                }

                // Escrow only took the units. Release the reserved volume once, and take the mass
                // off the source once, for the units that actually left. A colony's books are not
                // a store: boarding must not change its warehouse mass or volume.
                if (!fromBooks && moved > 0 && moveFrom.TypeStores.TryGetValue(sourceItem.CargoTypeID, out var store))
                {
                    store.FreeVolume += moved * sourcePerUnit * sourceItem.VolumePerUnit;
                    moveFrom.TotalStoredMass -= moved * sourcePerUnit * sourceItem.MassPerUnit;
                    if (moveFrom.TotalStoredMass < 0 && moveFrom.TotalStoredMass > -1e-6)
                        moveFrom.TotalStoredMass = 0;
                    // Escrow left the source's entry at 0 while the units were in transit. Once the last of them
                    // has gone, drop the emptied entry as RemoveCargoByUnit would; until then it shows what is in transit.
                    if (CargoMath.GetUnitCountInEscro(moveFrom, sourceItem) == 0)
                    {
                        CargoMath.DropIfEmpty(store, sourceItem.ID);
                        CargoMath.ClearBlendIfEmpty(moveFrom, store, sourceItem);
                    }
                }

                double massAccounted = countToXfer * itemMassPerUnit;
                if (massAccounted > massTransferable)
                    massAccounted = massTransferable;
                massTransferable -= massAccounted;
                totalMassXfered += massAccounted;
            }
            return totalMassXfered;
        }

        static bool IsPassengerLanding(ICargoable cargo, CargoStorageDB dest)
        {
            return cargo is SpeciesCargo
                && dest?.OwningEntity is { IsValid: true } colony
                && colony.HasDataBlob<ColonyInfoDB>();
        }

        static bool IsPassengerBooks(ICargoable cargo, CargoStorageDB source)
        {
            return cargo is SpeciesCargo
                && source?.OwningEntity is { IsValid: true } colony
                && colony.HasDataBlob<ColonyInfoDB>();
        }

        static void PutUnitsBack(CargoStorageDB store, ICargoable item, long count)
        {
            if (count <= 0 || store == null || item == null)
                return;
            if (!store.TypeStores.TryGetValue(item.CargoTypeID, out var type))
                return;
            if (type.CurrentStoreInUnits.ContainsKey(item.ID))
                type.CurrentStoreInUnits[item.ID] += count;
            else
                type.CurrentStoreInUnits.Add(item.ID, count);
            if (!type.Cargoables.ContainsKey(item.ID))
                type.Cargoables.Add(item.ID, item);
        }

        static void ReturnPeople(Entity colony, SpeciesCargo passengers, long count)
        {
            if (count <= 0 || colony == null || !colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                return;
            if (info.Population.ContainsKey(passengers.SpeciesId))
                info.Population[passengers.SpeciesId] += count;
            else
                info.Population.Add(passengers.SpeciesId, count);
        }

        /// <summary>
        /// Add cargo and updates the entites MassTotal
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="item"></param>
        /// <param name="amountInMass"></param>
        internal static double AddCargoItems(Entity entity, ICargoable item, int amount)
        {
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double amountSuccess = cargo.AddCargoByUnit(item, amount);
            UpdateMassFuelAndDeltaV(entity);
            return amountSuccess;
        }

        /// <summary>
        /// Starting cargo of a component design is one instance per count.
        /// A stored design object is not a part the yard can mount.
        /// </summary>
        public static void AddStartingCount(Entity entity, ICargoable item, int amount)
        {
            if (item is Pulsar4X.Components.ComponentDesign design)
            {
                for (int i = 0; i < amount; i++)
                    AddCargoItems(entity, new Pulsar4X.Components.ComponentInstance(design), 1);
                return;
            }

            AddCargoItems(entity, item, amount);
        }

        /// <summary>
        /// Removes cargo and updates the entites MassTotal
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="item"></param>
        /// <param name="amountInMass"></param>
        internal static double RemoveCargoItems(Entity entity, ICargoable item, int amount)
        {
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double amountSuccess = cargo.RemoveCargoByUnit(item, amount);
            UpdateMassFuelAndDeltaV(entity);
            return amountSuccess;
        }

        /// <summary>
        /// Add or Removes cargo and updates the entites MassTotal
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="item"></param>
        /// <param name="amountInMass"></param>
        internal static double AddRemoveCargoMass(Entity entity, ICargoable item, double amountInMass)
        {
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double amountSuccess = cargo.AddRemoveCargoByMass(item, amountInMass);
            UpdateMassFuelAndDeltaV(entity);
            return amountSuccess;
        }
        /// <summary>
        /// Add or Removes cargo and updates the entites MassTotal
        /// </summary>
        /// <param name="storeDB"></param>
        /// <param name="item"></param>
        /// <param name="amountInMass"></param>
        internal static double AddRemoveCargoMass(CargoStorageDB storeDB, ICargoable item, double amountInMass)
        {
            double amountSuccess = storeDB.AddRemoveCargoByMass(item, amountInMass);
            UpdateMassFuelAndDeltaV(storeDB.OwningEntity!);
            return amountSuccess;
        }



        /// <summary>
        /// Add or Removes cargo and updates the entites MassTotal
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="item"></param>
        /// <param name="amountInVolume"></param>
        internal static double AddRemoveCargoVolume(Entity entity, ICargoable item, double amountInVolume)
        {
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double amountSuccess = cargo.AddRemoveCargoByVolume(item, amountInVolume);
            UpdateMassFuelAndDeltaV(entity);
            return amountSuccess;
        }

        internal static void UpdateMassFuelAndDeltaV(Entity entity)
        {
            if(!entity.TryGetDataBlob(out NewtonThrustAbilityDB? newtdb))
                return;
            if (!entity.TryGetDataBlob(out MassVolumeDB? massdb))
                return;
            if(!entity.TryGetDataBlob(out CargoStorageDB? storedb))
                return;

            massdb.UpdateMassTotal();
            var cargoLib = entity.GetFactionCargoDefinitions();
            var fuelTypeID = newtdb.FuelType;
            var fuelType = cargoLib?.GetAny(fuelTypeID);
            // An owner that does not know the fuel (a ship handed to another faction, or the game master)
            // cannot weigh it from the store; keep the fuel we last counted.
            if (fuelType == null)
            {
                newtdb.SetFuel(newtdb.TotalFuel_kg, massdb.MassTotal);
                return;
            }
            var fuelMass = storedb.GetMassStored(fuelType, false);
            newtdb.SetFuel(fuelMass, massdb.MassTotal);
        }

        /// <summary>
        /// Calculates a simplified difference in DeltaV between two enties who have the same parent
        /// for the purposes of calculating cargo transfer rate: a Hohmann between their radii, and the climb to orbit when one
        /// of them is a colony on the parent's surface (<see cref="SurfaceLaunch.LegOf"/>); infinite with no shared parent.
        /// </summary>
        /// <param name="entity1"></param>
        /// <param name="entity2"></param>
        /// <returns></returns>
        public static double CalcDVDifference_m(Entity entity1, Entity entity2)
            => SurfaceLaunch.LegOf(entity1, entity2).Dv_mps;



        /// <summary>
        /// Calculates a simplified difference in DeltaV between two enties who have the same parent
        /// for the purposes of calculating cargo transfer rate
        /// </summary>
        /// <param name="sgp"></param>
        /// <param name="state1"></param>
        /// <param name="state2"></param>
        /// <returns></returns>
        public static double CalcDVDifference_m(double sgp, (Vector3 pos, Vector3 Velocity) state1, (Vector3 pos, Vector3 Velocity) state2)
        {
            var r1 = state1.pos.Length();
            var r2 = state2.pos.Length();
            var hohmann = OrbitalMath.Hohmann(sgp, r1, r2);
            return hohmann[0].deltaV.Length() + hohmann[1].deltaV.Length();
        }


        /// <summary>
        /// The two ends' combined transfer rate (kg/s, before crew) at a delta-v of <paramref name="dvDifference_mps"/>: each end adds
        /// what its bays give there (<see cref="CargoStorageDB.RateAt"/>), as <see cref="ProcessEntity(CargoTransferDB, int)"/>
        /// works it. Inside both ends' range that is both ends' rate; where only the longer-range end reaches, that end's rate (shuttlebay
        /// rework 1219: it was the larger of the two rates); beyond both, 0.
        /// </summary>
        public static double CalcTransferRate(double dvDifference_mps, CargoStorageDB from, CargoStorageDB to)
            => from.RateAt(dvDifference_mps) + to.RateAt(dvDifference_mps);

        /// <summary>The range both ends reach (the shorter one's) and the combined rate there.</summary>
        public static (double bestDVRange, double bestRate) GetBestRangeRate(Entity from, Entity to)
        {
            if (!from.TryGetDataBlob<CargoStorageDB>(out var fromdb)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            if (!to.TryGetDataBlob<CargoStorageDB>(out var todb)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double bestXferRange_ms = Math.Min(fromdb.TransferRangeDv_mps, todb.TransferRangeDv_mps);
            return (bestXferRange_ms, CalcTransferRate(bestXferRange_ms, fromdb, todb));
        }

        /// <summary>The longest range either end reaches and the rate there (only that end's bays that reach it).</summary>
        public static (double maxDVRange, double lowRate) GetMaxRangeRate(Entity from, Entity to)
        {
            if (!from.TryGetDataBlob<CargoStorageDB>(out var fromdb)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            if (!to.TryGetDataBlob<CargoStorageDB>(out var todb)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double maxRange = Math.Max(fromdb.TransferRangeDv_mps, todb.TransferRangeDv_mps);
            return (maxRange, CalcTransferRate(maxRange, fromdb, todb));
        }
    }
}

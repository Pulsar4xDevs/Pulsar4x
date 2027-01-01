using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Storage
{
    /// <summary>
    /// One running transfer on one end: the shared transfer data, and this end's own bookkeeping for it.
    /// </summary>
    public class CargoTransferLine
    {
        /// <summary>
        /// This object is shared between two datablobs/entites
        /// </summary>
        [JsonProperty]
        internal CargoTransferDataDB TransferData { get; private set; }

        /// <summary>
        /// Transfer work (kg) already done towards a unit that was too heavy for one pass.
        /// Per side, because each side works at its own rate.
        /// </summary>
        [JsonProperty]
        internal double CarriedWork_kg { get; set; }

        /// <summary>As <see cref="CarriedWork_kg"/>, for this side's ordnance hoists (<see cref="OrdnanceHoistAtb"/>).</summary>
        [JsonProperty]
        internal double CarriedHoistWork_kg { get; set; }

        /// <summary>
        /// Cargo transfer rate 1219: the game date this side's transfer has been paid up to. A hotloop pass moves the rate
        /// times the time since then, however many sub-steps the pass spans. Default until the first pass.
        /// </summary>
        [JsonProperty]
        internal DateTime PaidUpTo { get; set; }

        [JsonConstructor]
        CargoTransferLine() { }

        internal CargoTransferLine(CargoTransferDataDB transferData)
        {
            TransferData = transferData;
        }
    }

    /// <summary>
    /// this datablob is active on an entity that is or will be transfering cargo.
    /// Concurrent transfers 1222: an end may run several transfers at once (fuel beside cargo, a colony loading two ships);
    /// each is a <see cref="CargoTransferLine"/>, and the end's transfer rate is shared between the lines still moving
    /// (<see cref="CargoTransferProcessor"/>).
    /// </summary>
    public class CargoTransferDB : BaseDataBlob
    {
        [JsonProperty]
        internal CargoStorageDB ParentStorageDB { get; set; }

        /// <summary>The transfers this end is running, oldest first.</summary>
        [JsonProperty]
        internal List<CargoTransferLine> Lines { get; private set; } = new();

        /// <summary>The oldest running transfer: what a reader that shows one transfer (the map's shuttles) takes.</summary>
        internal CargoTransferDataDB? TransferData => Lines.Count > 0 ? Lines[0].TransferData : null;

        /// <summary>This end's line for <paramref name="data"/>, or null.</summary>
        internal CargoTransferLine? LineOf(CargoTransferDataDB data)
        {
            foreach (var line in Lines)
                if (ReferenceEquals(line.TransferData, data))
                    return line;
            return null;
        }

        /// <summary>
        /// Starts <paramref name="data"/> on <paramref name="entity"/>: a line on its transfer blob, the blob made when it has none.
        /// </summary>
        internal static CargoTransferLine Start(Entity entity, CargoTransferDataDB data, DateTime at)
        {
            if (!entity.TryGetDataBlob<CargoTransferDB>(out var blob))
            {
                if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                blob = new CargoTransferDB { ParentStorageDB = cargoStorageDB };
                entity.SetDataBlob(blob);
            }
            var line = blob.LineOf(data);
            if (line == null)
            {
                line = new CargoTransferLine(data) { PaidUpTo = at };
                blob.Lines.Add(line);
            }
            return line;
        }

        /// <summary>
        /// Ends <paramref name="data"/> on <paramref name="entity"/>; the blob goes with its last line. False when it was not running there.
        /// </summary>
        internal static bool End(Entity entity, CargoTransferDataDB data)
        {
            if (entity == null || !entity.TryGetDataBlob<CargoTransferDB>(out var blob))
                return false;
            var line = blob.LineOf(data);
            if (line == null)
                return false;
            blob.Lines.Remove(line);
            if (blob.Lines.Count == 0)
                entity.RemoveDataBlob<CargoTransferDB>();
            return true;
        }

        /// <summary>
        /// Threadsafe gets items left to transfer, over every line. don't call this every ui frame!
        /// (or you could cause deadlock slowdowns with the processing)tr
        /// </summary>
        /// <returns></returns>
        public List<(ICargoable item, long unitCount)> GetItemsToTransfer()
        {
             List<(ICargoable item, long unitCount)> list = new();
             foreach (var line in Lines)
             {
                 bool isPrimary = OwningEntity == line.TransferData.PrimaryEntity;
                 foreach (var item in line.TransferData.EscroHeldInPrimary)
                 {
                     var count = item.count;
                     if (isPrimary)
                         count *= -1;
                     list.Add((item.item, count));
                 }
                 foreach (var item in line.TransferData.EscroHeldInSecondary)
                 {
                     var count = item.count;
                     if (!isPrimary)
                         count *= -1;
                     list.Add((item.item, count));
                 }
             }
             return list;
        }

        [JsonConstructor]
        public CargoTransferDB() { }

        public CargoTransferDB(CargoTransferDataDB transferDataDB)
        {
            Lines.Add(new CargoTransferLine(transferDataDB));
        }

        public override object Clone()
        {
            var copy = new CargoTransferDB { ParentStorageDB = ParentStorageDB };
            foreach (var line in Lines)
                copy.Lines.Add(new CargoTransferLine(line.TransferData) { CarriedWork_kg = line.CarriedWork_kg, CarriedHoistWork_kg = line.CarriedHoistWork_kg, PaidUpTo = line.PaidUpTo });
            return copy;
        }
    }

}

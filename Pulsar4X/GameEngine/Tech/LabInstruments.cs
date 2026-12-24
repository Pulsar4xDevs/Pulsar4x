using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Technology
{
    /// <summary>
    /// Laboratory instruments (industry progression plan v3): an optional consumable. A lab with a project uses
    /// <see cref="KgPerDay"/> from its colony's store each day it runs and gets <see cref="Boost"/> more research points.
    /// Without them it runs as before.
    /// </summary>
    public static class LabInstruments
    {
        public const string Id = "lab-instruments";
        /// <summary>The input only a Zero-G Module makes.</summary>
        public const string CrystalId = "zero-g-crystal";
        public const long KgPerDay = 10;
        public const double Boost = 0.2;

        /// <summary>Uses up a lab's instruments for the day. Returns the factor on the day's research points: 1 without any.</summary>
        internal static double UseDay(Entity lab, ResearcherDB researcher, FactionInfoDB faction)
        {
            if (faction.Data.CargoGoods.GetAny(Id) is not { } good
                || lab.Manager == null || !lab.Manager.TryGetEntityById(researcher.LocationId, out var colony)
                || !colony.TryGetDataBlob<CargoStorageDB>(out var storage)
                || storage.GetUnitsStored(good, false) < KgPerDay)
                return 1;
            storage.RemoveCargoByUnit(good, KgPerDay);
            return 1 + Boost;
        }
    }
}

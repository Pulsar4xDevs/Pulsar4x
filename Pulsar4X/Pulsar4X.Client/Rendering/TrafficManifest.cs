using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The cargo manifest shown while the camera follows a shuttle or drop pod (<see cref="TrafficFollowBar"/>): where the goods go
    /// (<see cref="Route"/>), what the vehicle is doing and whether it is loaded on this leg (<see cref="Status"/>), each good with its
    /// quantity and mass (<see cref="Goods"/>) and how far the whole transfer has got (<see cref="Total"/>, empty when not known). The
    /// goods are the whole transfer's: the game moves them at a rate and gives no single shuttle a load of its own.
    /// </summary>
    public sealed record TrafficManifest(string Route, string Status, IReadOnlyList<string> Goods, string Total)
    {
        /// <summary>The most goods listed; the rest are counted.</summary>
        public const int MaxGoods = 6;

        /// <summary>Of a shuttle for <paramref name="view"/>'s transfer at <paramref name="phase"/> (0..1) of its round trip (below 0:
        /// it has gone in): a colony Spaceport's ferry (<paramref name="ferry"/>), which starts at the other end, or the ship's own.</summary>
        public static TrafficManifest OfShuttle(CargoShuttleView view, bool ferry, double phase, string ship, string partner)
        {
            bool toShip = false, toPartner = false;
            foreach (var line in view.Manifest)
            {
                toShip |= line.ToShip;
                toPartner |= !line.ToShip;
            }
            string route = toShip && toPartner ? $"{partner} <-> {ship}" : toPartner ? $"{ship} -> {partner}" : $"{partner} -> {ship}";
            var (doing, legToShip) = phase < 0 ? ("Trip over", (bool?)null) : ferry ? FerryLeg(phase) : OwnLeg(phase, view.PartnerPositionId != view.PartnerId);
            string load = legToShip switch
            {
                true => toShip ? ", loaded" : ", empty (no cargo this leg)",
                false => toPartner ? ", loaded" : ", empty (no cargo this leg)",
                null => "",
            };
            string total = view.TotalKg > 0 && view.Progress is { } p ? $"{100 * p:0}% of {Mass(view.TotalKg)} moved" : "";
            return new TrafficManifest(route, doing + load, Lines(view.Manifest, toShip && toPartner), total);
        }

        /// <summary>Of a pod of the drop <paramref name="stream"/> at <paramref name="fall"/> (0..1) of its fall: loaded, and one way.</summary>
        public static TrafficManifest OfDrop(DropPodStreamView stream, double fall, string ship, string colony)
            => new($"{ship} -> {colony}", fall < 0 || fall >= DropPodDescent.TouchdownShare ? "Landed, unloading" : "Descending, loaded",
                Lines(stream.Manifest, false), stream.Pods == 1 ? "1 pod" : $"{stream.Pods:N0} pods");

        static (string Doing, bool? ToShip) FerryLeg(double phase) => SpaceportFerryFlight.StageAt(phase) switch
        {
            FerryStage.OnPad => ("On the pad", true),
            FerryStage.Ascent => ("Climbing to the ship", true),
            FerryStage.Approach => ("Approaching the ship", true),
            FerryStage.Docked => ("Docked, transferring cargo", null),
            FerryStage.Departure => ("Leaving the ship", false),
            FerryStage.Descent => ("Descending to the pad", false),
            _ => ("Landed", false),
        };

        static (string Doing, bool? ToShip) OwnLeg(double phase, bool lands)
            => phase < CargoShuttle.VisitorArriveShare ? (lands ? "Flying down" : "Outbound", false)
                : phase < CargoShuttle.VisitorLeaveShare ? ("At the far end, transferring cargo", null)
                : ("Returning to the ship", true);

        static IReadOnlyList<string> Lines(IReadOnlyList<CargoManifestLine> manifest, bool bothWays)
        {
            if (manifest.Count == 0)
                return new[] { "No cargo listed" };
            var lines = new List<string>();
            int shown = manifest.Count > MaxGoods ? MaxGoods - 1 : manifest.Count;
            for (int i = 0; i < shown; i++)
                lines.Add($"{manifest[i].Name}  x{manifest[i].Units:N0}  ({Mass(manifest[i].Kg)}){(!bothWays ? "" : manifest[i].ToShip ? " to ship" : " from ship")}");
            if (shown < manifest.Count)
                lines.Add($"and {manifest.Count - shown} more");
            return lines;
        }

        static string Mass(double kg) => Stringify.Mass(kg, "0.#");
    }
}

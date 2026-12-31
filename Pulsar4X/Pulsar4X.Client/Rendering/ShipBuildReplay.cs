namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A finished hull's build played again quickly (item 62), asked for from the Launch panel: which colony and design, and from what
    /// wall time (seconds). Its <see cref="Progress"/> runs 0..1 over <see cref="Seconds"/> for <see cref="ShipAssembly.Pose"/>.
    /// </summary>
    public sealed class ShipBuildReplay
    {
        /// <summary>How long a replay takes, wall seconds.</summary>
        public const double Seconds = 12;

        /// <summary>The one replay playing, or null.</summary>
        public static ShipBuildReplay? Playing { get; private set; }

        public int ColonyId { get; }
        public string DesignId { get; }
        public double StartedAt { get; }

        ShipBuildReplay(int colonyId, string designId, double startedAt)
        {
            ColonyId = colonyId;
            DesignId = designId;
            StartedAt = startedAt;
        }

        /// <summary>Starts a replay of <paramref name="designId"/> at <paramref name="colonyId"/>, in place of any other.</summary>
        public static ShipBuildReplay Start(int colonyId, string designId, double wallSeconds)
            => Playing = new ShipBuildReplay(colonyId, designId, wallSeconds);

        /// <summary>The build's progress at <paramref name="wallSeconds"/>, 0..1; null once it is over (and the replay is cleared).</summary>
        public static double? Progress(double wallSeconds)
        {
            if (Playing is not { } replay)
                return null;
            double share = (wallSeconds - replay.StartedAt) / Seconds;
            if (share > 1)
            {
                Playing = null;
                return null;
            }
            return share < 0 ? 0 : share;
        }
    }
}

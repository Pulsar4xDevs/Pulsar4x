using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// How a part is built to its place on a ship of hull sections: its length, width and height there, metres, and for one that fills a round
/// deck (<paramref name="Round"/>) its square zones made round.
/// </summary>
/// <param name="CollarM">For a solar array of several panels: how wide the section is that it closes round. The other sizes are then not used.</param>
/// <param name="SkirtM">For a hull port, or a section whose aft end is on a disk's rim: how far its tube goes on in under the skin there, to meet it all round. The other sizes are then not used.</param>
/// <param name="ForeSkirtM">The same at its fore end.</param>
public readonly record struct HullFit(double LengthM, double WidthM, double HeightM, bool Round = false, double CollarM = 0, double SkirtM = 0, double ForeSkirtM = 0)
{
    /// <summary>It is a section whose tube goes on under another's skin.</summary>
    public bool Skirted => SkirtM > 0 || ForeSkirtM > 0;

    /// <summary>It is built to the room it has inside a section, not to the skin it stands on.</summary>
    public bool Stowed => CollarM <= 0 && !Skirted;

    /// <summary>A solid of a part standing unturned at the origin at its own size, <paramref name="own"/>, as it is in this one. It holds as much.</summary>
    public ZoneSolid3D Apply(ZoneSolid3D solid, Vec3d own)
    {
        if (!Stowed || own.X <= 0 || own.Y <= 0 || own.Z <= 0)
            return solid;
        double x = LengthM / own.X, y = WidthM / own.Y, z = HeightM / own.Z;
        bool turnRound = Round && solid.Form == SolidForm.Cuboid;
        return solid with
        {
            Form = turnRound ? SolidForm.Cylinder : solid.Form,
            Elliptic = !turnRound && solid.Elliptic,
            CenterM = new Vec3d(solid.CenterM.X * x, solid.CenterM.Y * y, solid.CenterM.Z * z),
            LengthM = solid.LengthM * x, WidthM = solid.WidthM * y, HeightM = solid.HeightM * z,
            HollowLengthM = solid.HollowLengthM * x, HollowWidthM = solid.HollowWidthM * y,
            Section = null,
        };
    }
}

namespace Pulsar4X.Blueprints
{
    /// <summary>
    /// A damage resistance row from basemod's damageResistance.json. Loaded into <c>ModDataStore.DamageResists</c>;
    /// nothing reads it since the old bitmap damage sim was removed. Merge this into materials?
    /// </summary>
    public class DamageResistBlueprint : Blueprint
    {
        public byte IDCode;
        public int HitPoints;

        public int MeltingPoint;
        public float Density;

        public DamageResistBlueprint(byte iDCode, int hitPoints, float density)
        {
            IDCode = iDCode;
            HitPoints = hitPoints;
            Density = density; //kg/m^3
        }
    }
}

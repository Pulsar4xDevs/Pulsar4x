using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Ships;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// The old plan-view bitmap of a ship design (built by <see cref="ComponentPlacement"/>). Kept only as the Ship
    /// Designer's interim layout preview and for the armour outline (<see cref="ArmorVertex"/>) that
    /// <c>ShipDesign.GetArmorMass</c> reads, until the designer switches to <c>ShipLayout</c>. Damage no longer uses it.
    /// </summary>
    public class EntityDamageProfileDB : BaseDataBlob
    {
        public (ArmorBlueprint armorType, float thickness) Armor;
        /// <summary>
        /// This is a list of points where x is the length of a component and y the height.
        /// starting from the front of the ship and is 0,0
        /// </summary>
        public List<(int x, int y)> ArmorVertex = new List<(int x, int y)>();

        /// <summary>
        /// this is the same list as the ship design's List<(ComponentDesign design, int count)> Components
        /// except we're only storing the guid here.
        /// </summary>
        public List<(string id, int count)> PlacementOrder;


        /// <summary>
        /// this allows us to encode the green value of the ShipDamageProfile to a component instance.
        /// it's really a single dimensional version of the ship design's List<(ComponentDesign design, int count)> Components
        /// </summary>
        public List<ComponentInstance> ComponentLookupTable = new List<ComponentInstance>(255);
        public List<(string id, RawBmp bmp)> IndividualComponentBitmaps = new List<(string, RawBmp)>(255);

        //public List<(int index, int size)> Bulkheads; maybe connect armor/skin at these points.
        //if we get around to doing technical stuff like being able to break a ship into two pieces,
        //and having longditudinal structural parts...


        public RawBmp DamageProfile;


        [JsonConstructor]
        private EntityDamageProfileDB()
        {
        }


        public EntityDamageProfileDB(ShipDesign entityDesign)
        {
            var components = entityDesign.Components;
            var armor = entityDesign.Armor;
            Init(components, armor);
        }

        public EntityDamageProfileDB(List<(ComponentDesign component, int count)> components, (ArmorBlueprint armorSD, float thickness) armor)
        {
            Init(components, armor);
        }

        private void Init(List<(ComponentDesign component, int count)> components, (ArmorBlueprint armorSD, float thickness) armor)
        {
            var componentBitmaps = new List<(string, RawBmp)>(255);
            var placementOrder = new List<(string, int)>();
            var instances = new List<ComponentInstance>();

            ArmorVertex.Add((0, 0));
            foreach (var componenttype in components)
            {

                string typeGuid = componenttype.component.UniqueID;

                var volm3 = componenttype.component.VolumePerUnit;
                var area = Math.Cbrt(volm3);
                var len = Math.Sqrt(area * componenttype.component.AspectRatio);
                var wid = area / len;
                ArmorVertex.Add(((int)len,(int)(wid * (componenttype.count) * 0.5)));


                RawBmp compBmp = ComponentPlacement.CreateComponentByteArray(componenttype.component);
                componentBitmaps.Add((typeGuid, compBmp));


                placementOrder.Add((typeGuid, componenttype.count));
                for (int i = 0; i < componenttype.count; i++)
                {
                    ComponentInstance newInstance = new ComponentInstance(componenttype.component);
                    instances.Add(newInstance);
                }
            }


            PlacementOrder = placementOrder;
            IndividualComponentBitmaps = componentBitmaps;
            Armor = armor;
            ComponentLookupTable = instances;
            DamageProfile = ComponentPlacement.CreateShipBmp(this);
        }

        public EntityDamageProfileDB(EntityDamageProfileDB db )
        {
            Armor = db.Armor;
            ArmorVertex = db.ArmorVertex;
            PlacementOrder = db.PlacementOrder;
            IndividualComponentBitmaps = db.IndividualComponentBitmaps;
            DamageProfile = db.DamageProfile;
        }

        public override object Clone()
        {
            return new EntityDamageProfileDB(this);
        }
    }
}
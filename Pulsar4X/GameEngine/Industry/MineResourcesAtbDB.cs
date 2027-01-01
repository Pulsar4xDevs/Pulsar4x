using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.GeoSurveys;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Industry
{
    public class MineResourcesAtbDB : BaseDataBlob, IComponentDesignAttribute
    {
        public Dictionary<string, long> ResourcesPerEconTick { get; internal set; }

        /// <summary>
        /// "crust", "mantle" or "seabed". Tweaker templates bind this with
        /// <c>AtbConstrArgs(MineRateDict(...), 'mantle')</c> / <c>'seabed'</c>.
        /// Missing or unrecognised values load as crust (old designs and saves).
        /// </summary>
        [JsonProperty]
        public string Layer { get; internal set; } = GeoSurveyLevels.LayerCrust;

        public MineResourcesAtbDB() { }

        /// <summary>
        /// Component factory constructor. Layer defaults to crust so existing
        /// <c>AtbConstrArgs(MineRateDict(...))</c> templates stay unchanged.
        /// </summary>
        /// <param name="resources">values will be cast to longs!</param>
        public MineResourcesAtbDB(Dictionary<string, double> resources)
            : this(resources, GeoSurveyLevels.LayerCrust)
        { }

        /// <summary>
        /// Component factory constructor. Tweaker's layer mines call this via
        /// <c>Activator.CreateInstance</c> with a <c>string</c> layer.
        /// </summary>
        public MineResourcesAtbDB(Dictionary<string, double> resources, string layer)
        {
            Layer = GeoSurveyLevels.TryParseLayer(layer, out var parsed)
                ? GeoSurveyLevels.LayerKey(parsed)
                : GeoSurveyLevels.LayerCrust;
            ResourcesPerEconTick = new Dictionary<string, long>();
            foreach (var kvp in resources)
            {
                ResourcesPerEconTick.Add(kvp.Key,(long)kvp.Value);
            }
        }

        public MineResourcesAtbDB(MineResourcesAtbDB db)
        {
            ResourcesPerEconTick = db.ResourcesPerEconTick;
            Layer = db.Layer ?? GeoSurveyLevels.LayerCrust;
        }

        public override object Clone()
        {
            return new MineResourcesAtbDB(this);
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.TryGetDataBlob<MiningDB>(out var miningDB))
            {
                parentEntity.SetDataBlob(new MiningDB() { NumberOfMines = 1 });
            }
            else
            {
                miningDB.NumberOfMines++;
            }
            MineResourcesProcessor.CalcMaxRate(parentEntity);
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if(parentEntity.TryGetDataBlob<MiningDB>(out var miningDB))
            {
                miningDB.NumberOfMines--;

                if(miningDB.NumberOfMines == 0)
                {
                    parentEntity.RemoveDataBlob<MiningDB>();
                }
            }
        }

        public void OnComponentRemoved(Entity parentEntity, ComponentInstance componentInstance)
        {
            MineResourcesProcessor.CalcMaxRate(parentEntity);
        }

        public string AtbName()
        {
            return "Resource Mining";
        }

        public string AtbDescription()
        {
            // FIXME:
            //string time = StaticRefLib.Game.Settings.EconomyCycleTime.ToString();
            string desc = "Adds to Resource Mining Ability at Rates of: \n";
            foreach (var kvp in ResourcesPerEconTick)
            {
                //string resourceName = StaticRefLib.StaticData.CargoGoods.GetMineral(kvp.Key).Name;
                //desc += resourceName + "\t" + Stringify.Number(kvp.Value) + "\n";
            }

            return desc;// + "per " + time;
        }
    }
}
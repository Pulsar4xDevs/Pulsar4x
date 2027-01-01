using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Industry;

namespace Pulsar4X.Modding
{
    public class ModInstruction
    {
        public enum DataType
        {
            Armor,
            CargoType,
            ComponentTemplate,
            Gas,
            IndustryType,
            Mineral,
            ProcessedMaterial,
            SolarCell,
            SystemGenSettings,
            Tech,
            TechCategory,
            Theme,
            PartMat,
            Species,
            System,
            Star,
            SystemBody,
            Colony,
            Faction,
            ComponentDesign,
            ShipDesign,
            BootstrapDefaults,
            NpcCompanyKit,
            NpcCompanySettings,
            AsteroidInterior,
            BodyPlan,
            GroundRound,
            GroundComponent,
            GroundDesign,
            GroundGroup,
            GroundCombatRules,
            GroundFormation,
            GroundStructure,
            GroundKitTemplate,
            FacilityComplex,
        }
        public enum OperationType { Default, Remove }
        public enum CollectionOperationType { Add, Remove, Overwrite }
        public DataType Type { get; set; }
        public OperationType Operation { get; set; } = OperationType.Default;
        public CollectionOperationType? CollectionOperation { get; set;}

        [JsonIgnore]
        public Blueprint Data { get; set; }

        public JObject Payload { get; set; }
    }

    public class ModInstructionJsonConverter : JsonConverter
    {
        public override bool CanConvert(Type objectType)
        {
            return objectType == typeof(ModInstruction);
        }

        public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
        {
            JObject jObject = JObject.Load(reader);
            var instruction = new ModInstruction
            {
                Type = jObject["Type"].ToObject<ModInstruction.DataType>()
            };
            if(jObject["Operation"] != null)
            {
                instruction.Operation = jObject["Operation"].ToObject<ModInstruction.OperationType>();
            }
            if(jObject["CollectionOperation"] != null)
            {
                instruction.CollectionOperation = jObject["CollectionOperation"].ToObject<ModInstruction.CollectionOperationType>();
            }

            switch (instruction.Type)
            {
                case ModInstruction.DataType.Armor:
                    instruction.Data = jObject["Payload"].ToObject<ArmorBlueprint>();
                    break;
                case ModInstruction.DataType.CargoType:
                    instruction.Data = jObject["Payload"].ToObject<CargoTypeBlueprint>();
                    break;
                case ModInstruction.DataType.ComponentTemplate:
                    instruction.Data = jObject["Payload"].ToObject<ComponentTemplateBlueprint>();
                    break;
                case ModInstruction.DataType.Gas:
                    instruction.Data = jObject["Payload"].ToObject<GasBlueprint>();
                    break;
                case ModInstruction.DataType.IndustryType:
                    instruction.Data = jObject["Payload"].ToObject<IndustryTypeBlueprint>();
                    break;
                case ModInstruction.DataType.Mineral:
                    instruction.Data = jObject["Payload"].ToObject<Mineral>();
                    break;
                case ModInstruction.DataType.ProcessedMaterial:
                    instruction.Data = jObject["Payload"].ToObject<ProcessedMaterial>();
                    break;
                case ModInstruction.DataType.SolarCell:
                    instruction.Data = jObject["Payload"].ToObject<SolarCellBlueprint>();
                    break;
                case ModInstruction.DataType.SystemGenSettings:
                    instruction.Data = jObject["Payload"].ToObject<SystemGenSettingsBlueprint>(serializer);
                    break;
                case ModInstruction.DataType.Tech:
                    instruction.Data = jObject["Payload"].ToObject<TechBlueprint>();
                    break;
                case ModInstruction.DataType.TechCategory:
                    instruction.Data = jObject["Payload"].ToObject<TechCategoryBlueprint>();
                    break;
                case ModInstruction.DataType.Theme:
                    instruction.Data = jObject["Payload"].ToObject<ThemeBlueprint>();
                    break;
                case ModInstruction.DataType.PartMat:
                    instruction.Data = jObject["Payload"].ToObject<ParticleMaterialBlueprint>();
                    break;
                case ModInstruction.DataType.Species:
                    instruction.Data = jObject["Payload"].ToObject<SpeciesBlueprint>();
                    break;
                case ModInstruction.DataType.System:
                    instruction.Data = jObject["Payload"].ToObject<SystemBlueprint>();
                    break;
                case ModInstruction.DataType.Star:
                    instruction.Data = jObject["Payload"].ToObject<StarBlueprint>();
                    break;
                case ModInstruction.DataType.SystemBody:
                    instruction.Data = jObject["Payload"].ToObject<SystemBodyBlueprint>();
                    break;
                case ModInstruction.DataType.Colony:
                    instruction.Data = jObject["Payload"].ToObject<ColonyBlueprint>();
                    break;
                case ModInstruction.DataType.Faction:
                    instruction.Data = jObject["Payload"].ToObject<FactionBlueprint>();
                    break;
                case ModInstruction.DataType.ComponentDesign:
                    instruction.Data = jObject["Payload"].ToObject<ComponentDesignBlueprint>();
                    break;
                case ModInstruction.DataType.ShipDesign:
                    instruction.Data = jObject["Payload"].ToObject<ShipDesignBlueprint>();
                    break;
                case ModInstruction.DataType.BootstrapDefaults:
                    instruction.Data = jObject["Payload"].ToObject<BootstrapDefaultsBlueprint>();
                    break;
                case ModInstruction.DataType.NpcCompanyKit:
                    instruction.Data = jObject["Payload"].ToObject<NpcCompanyKitBlueprint>();
                    break;
                case ModInstruction.DataType.NpcCompanySettings:
                    instruction.Data = jObject["Payload"].ToObject<NpcCompanySettingsBlueprint>();
                    break;
                case ModInstruction.DataType.AsteroidInterior:
                    instruction.Data = jObject["Payload"].ToObject<AsteroidInteriorBlueprint>();
                    break;
                case ModInstruction.DataType.FacilityComplex:
                    instruction.Data = jObject["Payload"].ToObject<FacilityComplexBlueprint>();
                    break;
                case ModInstruction.DataType.BodyPlan:
                    instruction.Data = jObject["Payload"].ToObject<BodyPlanBlueprint>();
                    break;
                case ModInstruction.DataType.GroundRound:
                    instruction.Data = jObject["Payload"].ToObject<GroundRoundBlueprint>();
                    break;
                case ModInstruction.DataType.GroundComponent:
                    instruction.Data = jObject["Payload"].ToObject<GroundComponentBlueprint>();
                    break;
                case ModInstruction.DataType.GroundDesign:
                    instruction.Data = jObject["Payload"].ToObject<GroundDesignBlueprint>();
                    break;
                case ModInstruction.DataType.GroundGroup:
                    instruction.Data = jObject["Payload"].ToObject<GroundGroupBlueprint>();
                    break;
                case ModInstruction.DataType.GroundFormation:
                    instruction.Data = jObject["Payload"].ToObject<GroundFormationBlueprint>();
                    break;
                case ModInstruction.DataType.GroundStructure:
                    instruction.Data = jObject["Payload"].ToObject<GroundStructureBlueprint>();
                    break;
                case ModInstruction.DataType.GroundKitTemplate:
                    instruction.Data = jObject["Payload"].ToObject<GroundKitTemplateBlueprint>();
                    break;
                case ModInstruction.DataType.GroundCombatRules:
                    instruction.Data = jObject["Payload"].ToObject<GroundCombatRulesBlueprint>();
                    break;
                default:
                    // Left null for the loader to report with the mod and file it is reading.
                    break;
            }

            return instruction;
        }

        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
        {
            if (value == null)
            {
                writer.WriteNull();
                return;
            }

            ModInstruction modInstruction = (ModInstruction)value;

            JObject jObject = new JObject
            {
                { "Type", modInstruction.Type.ToString() },
                { "Payload", JObject.FromObject(modInstruction.Data) }
            };

            jObject.WriteTo(writer);
        }
    }

}
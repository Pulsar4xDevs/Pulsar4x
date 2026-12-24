using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Names;

namespace Pulsar4X.People
{
    public class CommanderDB : BaseDataBlob
    {
        public new static List<Type> GetDependencies() => new List<Type>() { typeof(NameDB) };

        public string Name { get; internal set; }
        public int Rank { get; internal set; }
        public CommanderTypes Type { get; internal set; }
        public int Experience { get; internal set; } = 0;
        public int ExperienceCap { get; internal set; } = 0;
        /// <summary>Per-domain XP (Command / Nav / Survey / Industry / Trade). <see cref="Experience"/> is the sum.</summary>
        [JsonProperty]
        [JsonConverter(typeof(SkillPointsConverter))]
        public Dictionary<SkillDomain, int> Skills { get; internal set; } = new();

        /// <summary>The game-day (date only) the daily skill-grant counters apply to. Empty until the first capped grant.</summary>
        [JsonProperty]
        public DateTime DailySkillGrantDate { get; internal set; }

        /// <summary>XP already granted today, by domain, for the daily cap on market and industry head grants.</summary>
        [JsonProperty]
        [JsonConverter(typeof(SkillPointsConverter))]
        public Dictionary<SkillDomain, int> DailySkillGranted { get; internal set; } = new();
        public DateTime CommissionedOn { get; internal set; }
        public DateTime RankedOn { get; internal set; }
        public int AssignedTo { get; internal set; } = -1;

        /// <summary>
        /// The number the Client's portrait renderer turns into this person's face. Set once when the person is created
        /// (<see cref="CommanderFactory.Create"/>), kept for life and saved. 0 means not set yet: an old save gets one derived
        /// from the entity id on load (<see cref="Portraits"/>).
        /// </summary>
        [JsonProperty]
        public int PortraitSeed { get; internal set; }

        /// <summary>
        /// The species entity this person belongs to, or -1 when unknown (the founding staff, and anyone saved before this existed).
        /// It picks the portrait pack; a view falls back to the owning faction's primary species when it is -1.
        /// </summary>
        [JsonProperty]
        public int SpeciesId { get; internal set; } = -1;

        /// <summary>
        /// Caution, sensors and initiative. Set once when the person is created (<see cref="CommanderFactory.Create"/>), or on load
        /// for a save from before it existed. Read it with <see cref="OfficerDoctrine.Of"/>.
        /// </summary>
        [JsonProperty]
        public OfficerDoctrine? Doctrine { get; internal set; }

        /// <summary>The fights this person has been in, the ships they lost and the enemies they beat (<see cref="CombatIntel"/>).</summary>
        [JsonProperty]
        public MemoryBook CombatMemory { get; internal set; } = new();

        public CommanderDB() { }

        public CommanderDB(string name, int rank, CommanderTypes type)
        {
            Name = name;
            Rank = rank;
            Type = type;
        }

        public CommanderDB(CommanderDB commanderDB)
        {
            //Should we create new commander? I think no but we have rank in there and same commander with different ranks is not good.
            Name = commanderDB.Name;
            Rank = commanderDB.Rank;
            Type = commanderDB.Type;
            Experience = commanderDB.Experience;
            ExperienceCap = commanderDB.ExperienceCap;
            Skills = new Dictionary<SkillDomain, int>(commanderDB.Skills);
            DailySkillGrantDate = commanderDB.DailySkillGrantDate;
            DailySkillGranted = new Dictionary<SkillDomain, int>(commanderDB.DailySkillGranted);
            CommissionedOn = commanderDB.CommissionedOn;
            RankedOn = commanderDB.RankedOn;
            PortraitSeed = commanderDB.PortraitSeed;
            SpeciesId = commanderDB.SpeciesId;
            Doctrine = commanderDB.Doctrine?.Clone();
            CombatMemory = commanderDB.CombatMemory.Clone();
        }

        public override object Clone()
        {
            return new CommanderDB(this);
        }

        public override string ToString()
        {
            switch(Type)
            {
                // FIXME: need to get rid of staticreflib references
                // case CommanderTypes.Navy:
                //     return StaticRefLib.StaticData.Themes[StaticRefLib.GameSettings.CurrentTheme].NavyRanksAbbreviations[Rank] + " " + Name;
                default:
                    return Name;
            }
        }
    }
}

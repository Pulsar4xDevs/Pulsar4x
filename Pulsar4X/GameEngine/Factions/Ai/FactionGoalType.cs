namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// What a faction as a whole is trying to do (docs/plans/ai-faction-goals-proposal.md, decision Q14). Kept apart from
    /// <see cref="GameEngine.Engine.Orders.GoalType"/>, which is the order a ship, fleet or colony carries out.
    /// Appended values only: the enum is saved on <see cref="FactionAiDB"/>.
    /// </summary>
    public enum FactionGoalType
    {
        /// <summary>Keep the money and the people alive: the lab runway guard, food and water.</summary>
        Survive,
        /// <summary>Make and build: Concrete, infrastructure, farms, labs, geo stations and mines.</summary>
        Economy,
        /// <summary>Staff the labs and keep them researching while the money lasts.</summary>
        Research,
        /// <summary>Survey bodies with the faction's own survey ships.</summary>
        Explore,
        /// <summary>Found colonies on surveyed bodies, at the profile's pace.</summary>
        Expand,
        /// <summary>Defence only: meet hostile ships in own systems. Never starts a war (Q11).</summary>
        Defend,
        /// <summary>Pirates only: harass other factions' colonies and shipping.</summary>
        Raid,
        /// <summary>
        /// Build a belt miner with a passive sensor (a shipyard first if there is none) and send it prospecting the asteroid belt
        /// (<see cref="ProspectPlanner"/>).
        /// </summary>
        Prospect,
    }

    /// <summary>The goal profile a faction's brain plays (Q12). Appended values only.</summary>
    public enum FactionAiProfileKind
    {
        /// <summary>The Earth blocs: slow, inefficient bureaucracies (Q3, Q4).</summary>
        BureaucraticBloc,
        /// <summary>Luna-Ceres economy: a small colony that must stabilise first (Q5).</summary>
        ColonyEconomy,
        /// <summary>A narrow-focus company: its own good, survive and economy only.</summary>
        NarrowCompany,
        /// <summary>A wider nimble faction that grows, explores and expands.</summary>
        NimbleExpansion,
        /// <summary>A spawned pirate faction (Q11).</summary>
        Pirate,
        /// <summary>Hook only: the Thrumbrood keep their own creature AI.</summary>
        Creature,
    }

    /// <summary>Difficulty changes pace, commands a pass and scoring only (Q2).</summary>
    public enum FactionAiDifficulty
    {
        Easy,
        Normal,
        Hard,
    }

    /// <summary>A ship role the brain asks an <see cref="IAiShipDesignSource"/> for.</summary>
    public enum AiShipRole
    {
        Surveyor,
        Freighter,
        ColonyShip,
        Warship,
        /// <summary>A prospector: a passive sensor and an asteroid miner (<see cref="ProspectPlanner"/>).</summary>
        BeltMiner,
    }
}

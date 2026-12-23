using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>One brain decision: what it chose, why, and what the translator said (Q8: dev panel and SM log only).</summary>
    public class FactionAiDecision
    {
        public DateTime Date;
        public FactionGoalType Goal;
        /// <summary>The command type, or a short note when nothing was sent ("wait", "guard").</summary>
        public string Action = "";
        public int TargetId = -1;
        public string Reason = "";
        /// <summary>True when the translator accepted the command (or for a note).</summary>
        public bool Accepted;
        /// <summary>The refusal text (the gate's cause and fix for a gated command), or empty.</summary>
        public string Result = "";

        public FactionAiDecision Copy() => (FactionAiDecision)MemberwiseClone();

        public override string ToString()
            => $"{Date:yyyy-MM-dd} {Goal} {Action} #{TargetId}: {Reason}{(Accepted ? "" : " — refused: " + Result)}";
    }

    /// <summary>A building the Economy goal waits on while its materials are bought or made (Q13: no partial queueing).</summary>
    public class FactionAiBuildIntent
    {
        public int ColonyId;
        public string DesignId = "";
        public DateTime Since;
        /// <summary>Market minimums the brain raised for this building, with the value before, so they can be put back.</summary>
        public Dictionary<string, long?> RaisedMarketMin = new();
        /// <summary>Make targets (industry minimums) the brain raised, with the value before.</summary>
        public Dictionary<string, long?> RaisedMake = new();
        /// <summary>
        /// Market policy rows the brain set a bid on for this building, with the row before (null when there was none), so the bid
        /// is withdrawn with the market minimum.
        /// </summary>
        public Dictionary<string, Pulsar4X.Logistics.MarketPolicyRow?> RaisedBid = new();
        /// <summary>Queued or given up: what is still raised is put back, over more than one pass when the command budget runs out.</summary>
        public bool Releasing;

        public FactionAiBuildIntent Copy() => new()
        {
            ColonyId = ColonyId,
            DesignId = DesignId,
            Since = Since,
            RaisedMarketMin = new Dictionary<string, long?>(RaisedMarketMin),
            RaisedMake = new Dictionary<string, long?>(RaisedMake),
            RaisedBid = RaisedBid.ToDictionary(kv => kv.Key, kv => kv.Value?.Copy()),
            Releasing = Releasing,
        };
    }

    /// <summary>
    /// The faction brain's state, on the faction entity, saved (docs/plans/ai-faction-goals-proposal.md section 5.2).
    /// It holds the brain's own bookkeeping only; everything it does to the game goes through player commands.
    /// </summary>
    public class FactionAiDB : BaseDataBlob
    {
        public FactionAiProfileKind Kind;

        /// <summary>When the brain was attached; profile clocks (expand not before year N) count from here.</summary>
        public DateTime Started;

        public DateTime NextPass;
        public int Passes;

        /// <summary>
        /// Each goal's weight at the last pass, with its factors: base × urgency × readiness (as convenience) × neglect. What the
        /// brain remembers is already in the urgency.
        /// </summary>
        public Dictionary<FactionGoalType, GoalChoice> Weights = new();

        /// <summary>Passes in a row each goal wanted a turn and the commands ran out first. Cleared when it gets one.</summary>
        public Dictionary<FactionGoalType, int> PassedOver = new();

        /// <summary>Most entries one brain keeps.</summary>
        public const int MaxMemories = 24;

        /// <summary>Raids, lost ships, shortages and buildings given up. Null until something is remembered.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public MemoryBook? Memory;

        /// <summary>The faction's event log is read up to here (<see cref="FactionMemory.Look"/>).</summary>
        public DateTime LastLook;

        /// <summary>Intent or refusal key → the date before which it is not tried again.</summary>
        public Dictionary<string, DateTime> Cooldowns = new();

        /// <summary>Buildings waiting for their materials, at most one per colony.</summary>
        public List<FactionAiBuildIntent> Builds = new();

        public DateTime? LastExpand;

        public int Issued;
        public int Refused;
        /// <summary>Passes that threw; the pass is logged as a fault and the clock keeps running.</summary>
        public int Faults;
        /// <summary>Decisions recorded since the brain started (the log keeps only the last <see cref="FactionAiSettings.LogSize"/>).</summary>
        public long TotalDecisions;

        /// <summary>Wall time of the last pass and of all passes, in microseconds. Measured only; no decision reads them (Q9).</summary>
        public double LastPassMicroseconds;
        public double TotalPassMicroseconds;

        /// <summary>The last <see cref="FactionAiSettings.LogSize"/> decisions, oldest first.</summary>
        public List<FactionAiDecision> Log = new();

        public FactionAiDB() { }

        public FactionAiDB(FactionAiProfileKind kind, DateTime started)
        {
            Kind = kind;
            Started = started;
            LastLook = started;
        }

        public FactionAiDB(FactionAiDB db)
        {
            Kind = db.Kind;
            Started = db.Started;
            NextPass = db.NextPass;
            Passes = db.Passes;
            // A pass replaces the choices and never edits them, so the copies share them.
            Weights = new Dictionary<FactionGoalType, GoalChoice>(db.Weights);
            PassedOver = new Dictionary<FactionGoalType, int>(db.PassedOver);
            Memory = db.Memory?.Clone();
            LastLook = db.LastLook;
            Cooldowns = new Dictionary<string, DateTime>(db.Cooldowns);
            Builds = db.Builds.Select(b => b.Copy()).ToList();
            LastExpand = db.LastExpand;
            Issued = db.Issued;
            Refused = db.Refused;
            Faults = db.Faults;
            TotalDecisions = db.TotalDecisions;
            LastPassMicroseconds = db.LastPassMicroseconds;
            TotalPassMicroseconds = db.TotalPassMicroseconds;
            Log = db.Log.Select(d => d.Copy()).ToList();
        }

        /// <summary>The kind's shared numbers. Not saved: a load would add the saved lists to the shared ones.</summary>
        [JsonIgnore]
        public FactionAiProfile Profile => FactionAiSettings.Profile(Kind);

        internal void Remember(MemoryKind kind, DateTime now, int subjectId, int otherId = -1, string text = "")
            => (Memory ??= new MemoryBook()).Remember(kind, now, MaxMemories, subjectId, otherId, text);

        internal void Record(FactionAiDecision decision)
        {
            Log.Add(decision);
            TotalDecisions++;
            if (Log.Count > FactionAiSettings.LogSize)
                Log.RemoveRange(0, Log.Count - FactionAiSettings.LogSize);
        }

        internal bool CoolingDown(string key, DateTime now) => Cooldowns.TryGetValue(key, out var until) && until > now;

        internal void CoolDown(string key, DateTime now, double days) => Cooldowns[key] = now.AddDays(days);

        /// <summary>Drops cooldowns that have run out, so the dictionary does not grow for ever.</summary>
        internal void PruneCooldowns(DateTime now)
        {
            foreach (var key in Cooldowns.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
                Cooldowns.Remove(key);
        }

        public override object Clone() => new FactionAiDB(this);
    }
}

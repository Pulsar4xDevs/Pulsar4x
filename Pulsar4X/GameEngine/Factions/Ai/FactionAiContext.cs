using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Fleets;
using Pulsar4X.Ships;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// One brain pass: who, what it sees, its budget, and the only way it touches the game, <see cref="Issue"/> (Q1).
    /// </summary>
    public sealed class FactionAiContext
    {
        public Game Game { get; }
        public Entity Faction { get; }
        public FactionInfoDB Info { get; }
        public FactionAiDB Db { get; }
        public FactionAiProfile Profile { get; }
        public FactionAiDifficulty Difficulty { get; }
        public FactionSituation Situation { get; }
        public DateTime Now => Situation.Now;

        /// <summary>The pass's seeded stream (game seed, faction id, pass number): the only randomness a planner may use.</summary>
        public Random Random { get; }

        /// <summary>Commands left this pass for the goal now planning.</summary>
        public int CommandsLeft { get; internal set; }

        /// <summary>Survive found the money or the food short this pass: no new research or building.</summary>
        public bool SurviveActive { get; internal set; }

        /// <summary>The lab runway guard stopped labs this pass.</summary>
        public bool LabsStopped { get; internal set; }

        /// <summary>The goal now planning (decisions are logged under it).</summary>
        public FactionGoalType Goal { get; internal set; }

        public int CommandsThisPass { get; private set; }

        readonly CommandTranslator _translator;

        internal FactionAiContext(Game game, Entity faction, FactionInfoDB info, FactionAiDB db, FactionAiProfile profile,
            FactionAiDifficulty difficulty, FactionSituation situation, Random random)
        {
            Game = game;
            Faction = faction;
            Info = info;
            Db = db;
            Profile = profile;
            Difficulty = difficulty;
            Situation = situation;
            Random = random;
            _translator = new CommandTranslator(game);
        }

        /// <summary>
        /// Sends one player command as the faction, through <see cref="CommandTranslator"/> (the UI's path). A ship or fleet
        /// target is checked with <see cref="CommandGate"/> first; a refusal is logged with the gate's cause and fix and put on a
        /// cooldown under <paramref name="key"/> (or the command type and target), so it is not sent again blindly.
        /// Returns null when the budget is spent or the key is cooling down (nothing sent).
        /// </summary>
        public CommandResult? Issue(Entity target, GameCommand command, string reason, string? key = null)
        {
            key ??= command.GetType().Name + ":" + target.Id;
            if (CommandsLeft <= 0 || Db.CoolingDown(key, Now))
                return null;
            CommandsLeft--;
            CommandsThisPass++;

            CommandResult result;
            if ((target.HasDataBlob<ShipInfoDB>() || target.HasDataBlob<FleetDB>())
                && CommandGate.Check(target, command) is { Allowed: false } gate)
                result = CommandResult.Reject(gate.Text);
            else
                result = _translator.Translate(Faction, target, command);

            Db.Issued++;
            if (!result.Accepted)
            {
                Db.Refused++;
                Db.CoolDown(key, Now, FactionAiSettings.RefusalCooldownDays);
            }
            Db.Record(new FactionAiDecision
            {
                Date = Now,
                Goal = Goal,
                Action = command.GetType().Name,
                TargetId = target.Id,
                Reason = reason,
                Accepted = result.Accepted,
                Result = result.RejectionReason ?? "",
            });
            return result;
        }

        /// <summary>
        /// Turns on "Captain's initiative" for each of the faction's captained ships that has it off, with the player's command. It is
        /// a standing setting, sent once per ship, so it costs no budget and no log line.
        /// </summary>
        internal void LetCaptainsChoose()
        {
            foreach (var ship in Situation.Ships)
            {
                if (ship.TryGetDataBlob<GoalsDB>(out var goals) && goals.CaptainsInitiative)
                    continue;
                if (CommandGate.Check(ship, OrderKind.ShipGoal).Allowed)
                    _translator.Translate(Faction, ship, new SetCaptainsInitiativeCommand(ship.Id, true));
            }
        }

        /// <summary>Logs a decision that sends no command (a wait, a guard, a reason to do nothing).</summary>
        public void Note(string action, string reason, int targetId = -1)
            => Db.Record(new FactionAiDecision { Date = Now, Goal = Goal, Action = action, TargetId = targetId, Reason = reason, Accepted = true });

        /// <summary>The funds the profile lets the faction spend (its reserve share kept back).</summary>
        public decimal Spendable => Situation.Funds * (decimal)(1 - Profile.ReserveShare);
    }
}

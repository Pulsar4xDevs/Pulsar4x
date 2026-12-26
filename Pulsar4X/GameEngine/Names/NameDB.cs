using Newtonsoft.Json;
using System.Collections.Generic;
using System.Diagnostics;
using Pulsar4X.Engine;
using Pulsar4X.Datablobs;
using Pulsar4X.Messaging;
using Pulsar4X.Sensors;

namespace Pulsar4X.Names
{
    [DebuggerDisplay("{" + nameof(OwnersName) + "}")]
    public class NameDB : BaseDataBlob, ISensorCloneMethod
    {

        /// <summary>
        /// Each faction can have a different name for whatever entity has this blob.
        /// </summary>
        [JsonProperty("Names")]
        private Dictionary<int, string> _names = new ();

        [PublicAPI]
        [JsonIgnore]
        public string DefaultName => _names[-1];

        [JsonIgnore]
        public string OwnersName
        {
            get
            {
                if (_names.ContainsKey(OwningEntity.FactionOwnerID))
                    return _names[OwningEntity.FactionOwnerID];
                else return DefaultName;
            }
        }

        public NameDB() { _names.Add(-1, "Un-Named");}

        public NameDB(string defaultName)
        {
            _names.Add(-1, defaultName);
        }

        public NameDB(string defaultName, int factionID, string factionsName)
        {
            _names.Add(-1, defaultName);
            _names.Add(factionID, factionsName);
        }

        #region Cloning Interface.

        public NameDB(NameDB nameDB)
        {
            _names = new Dictionary<int, string>(nameDB._names);
        }

        public override object Clone()
        {
            return new NameDB(this);
        }

        #endregion

        [PublicAPI]
        public string GetName(int requestingFaction)
        {
            if (!_names.TryGetValue(requestingFaction, out var name))
            {
                // Remembered quietly: reading a name is not a rename. Published, each first read of each entity made
                // every subscriber rebuild (the server pushed the whole fleet tree per read: half the time of a quickstart).
                name = OwnersName;
                _names[requestingFaction] = name;
            }
            return name;
        }

        [PublicAPI]
        public string GetName(Entity requestingFaction)
        {
            return GetName(requestingFaction.Id);
        }


        [PublicAPI]
        public void SetName(int requestingFaction, string specifiedName)
        {
            _names[requestingFaction] = specifiedName;

            // A name not yet on an entity in a game has nobody to tell.
            OwningEntity?.Manager?.Game?.Messages.Publish(
                Message.Create(
                    MessageTypes.EntityRenamed,
                    OwningEntity?.Id,
                    factionId: requestingFaction));
        }

        public BaseDataBlob SensorClone(SensorInfoDB sensorInfo)
        {
            return new NameDB(this, sensorInfo);
        }

        public void SensorUpdate(SensorInfoDB sensorInfo)
        {
            //do nothing for this.
        }

        internal void SetDefaultName(string name)
        {
            _names[-1] = name;

            OwningEntity?.Manager?.Game?.Messages.Publish(
                Message.Create(
                    MessageTypes.EntityRenamed,
                    OwningEntity?.Id));
        }

        NameDB(NameDB db, SensorInfoDB sensorInfo)
        {
            _names.Add(-1, db.DefaultName);
            _names[sensorInfo.FactionId] = db.GetName(sensorInfo.FactionId);
        }
    }
}
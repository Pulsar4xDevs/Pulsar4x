using System;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// This datablob goes into the sensor contact.
    /// QUESTION: I can't see this actualy getting added to an entity anywhere, maybe it does not need to be a datablob.
    /// Answer:
    /// This datablob gets added to the SensorEntity in SensorEntityFactory.
    /// SensorScan creates this datablob and passes it to the SensorEntity factory either updating or creating a new entity.
    /// the SensorEntity is what the player sees, the player doesnt get access to the actual entity. 
    /// </summary>
    public class SensorInfoDB : BaseDataBlob
    {
        [JsonProperty]
        internal int FactionId;
        [JsonIgnore]
        public Entity DetectedEntity; //the actual entity that we've detected.
        [JsonProperty]
        internal SensorContact SensorContact;
        [JsonProperty]
        internal DateTime LastDetection; //the datetime of teh last detection
        [JsonProperty]
        internal SensorReturnValues LatestDetectionQuality; //maybe this should include a list of entites that detected it.
        [JsonProperty]
        internal SensorReturnValues HighestDetectionQuality; //this should maybe include the entity that detected it.

        /// <summary>The highest identification level any detection has reached (<see cref="ContactIdentification"/>). It does not fall back on a weaker scan.</summary>
        [JsonProperty]
        public ContactIdLevel IdLevel { get; internal set; }

        /// <summary>Most resolution elements and best SNR seen.</summary>
        [JsonProperty] public double BestElements { get; internal set; }
        [JsonProperty] public double BestSignalToNoise { get; internal set; }

        /// <summary>
        /// The range is known: an echo of our own torch, or two of our scanners seeing it within
        /// <see cref="TriangulationWindow"/> (a baseline), or a strong signal (<see cref="RangeFromBrightnessSnr"/>). A
        /// weak single passive detection is a bearing; the map still draws the contact where it is, and strength still
        /// decides targeting.
        /// </summary>
        [JsonProperty] public bool RangeKnown { get; internal set; }
        [JsonProperty] public DateTime RangeKnownAt { get; internal set; }

        /// <summary>The last scanner that saw it, and when: a second scanner inside the window triangulates.</summary>
        [JsonProperty] internal int LastScannerId = -1;
        [JsonProperty] internal DateTime LastScannerAt;

        /// <summary>One of its torches reached us at main-beam strength (it is painting us) at this time.</summary>
        [JsonProperty] public DateTime PaintingUsAt { get; internal set; }

        /// <summary>How a ship contact was moving at its last detection, for its ghost (<see cref="GhostContact"/>). Null for anything else.</summary>
        [JsonProperty] public ContactMotion? Motion { get; private set; }

        /// <summary>What a ship contact showed at its last detection that it cannot switch off. Null for anything else.</summary>
        [JsonProperty] internal ContactSignature? Signature { get; private set; }

        /// <summary>
        /// When a contact made by a scan is lost unless something detects it again (<see cref="SensorScan.ContactHold"/> after
        /// each detection). Default for one made any other way (a missile's, a tracked doom asteroid's), which a scan does not drop.
        /// </summary>
        [JsonProperty] internal DateTime HeldUntil;

        /// <summary>A second scanner within this long of the first gives a baseline for range.</summary>
        public static readonly TimeSpan TriangulationWindow = TimeSpan.FromHours(1);

        /// <summary>A range known this long ago without a fresh fix lapses back to a bearing.</summary>
        public static readonly TimeSpan RangeLapse = TimeSpan.FromHours(6);

        /// <summary>SNR at which brightness and tracking alone give a usable range.</summary>
        public const double RangeFromBrightnessSnr = 1000;

        /// <summary>Folds one detection by <paramref name="scannerId"/> into the ladder and the range state.</summary>
        internal void Observe(SensorReturnValues detection, int scannerId, DateTime at)
        {
            BestElements = Math.Max(BestElements, detection.ResolutionElements);
            BestSignalToNoise = Math.Max(BestSignalToNoise, detection.SignalToNoise);
            var level = ContactIdentification.LevelFor(detection.SignalQuality, detection.ResolutionElements, detection.SignalToNoise);
            if (level > IdLevel)
                IdLevel = level;

            bool triangulated = LastScannerId >= 0 && LastScannerId != scannerId && at - LastScannerAt <= TriangulationWindow;
            if (detection.EchoRanged || triangulated || detection.SignalToNoise >= RangeFromBrightnessSnr)
            {
                RangeKnown = true;
                RangeKnownAt = at;
            }
            else if (RangeKnown && at - RangeKnownAt > RangeLapse)
                RangeKnown = false;
            LastScannerId = scannerId;
            LastScannerAt = at;
        }

        /// <summary>
        /// Notes a ship's motion and signature as a detection at <paramref name="at"/> saw them. False when there is nothing new:
        /// not a ship, or another sensor saw it at the same time.
        /// </summary>
        internal bool Track(Entity ship, DateTime at)
        {
            if (Motion?.At == at || !ship.HasDataBlob<ShipInfoDB>())
                return false;
            Motion = ContactMotion.Capture(ship, at);
            Signature = ContactSignature.Capture(ship);
            return true;
        }

        /// <summary>Takes over what was known of the same contact before it was lost, when it is found again on its predicted course.</summary>
        internal void CarryFrom(SensorInfoDB before)
        {
            if (before.IdLevel > IdLevel)
                IdLevel = before.IdLevel;
            BestElements = Math.Max(BestElements, before.BestElements);
            BestSignalToNoise = Math.Max(BestSignalToNoise, before.BestSignalToNoise);
            HighestDetectionQuality.SignalQuality = Math.Max(HighestDetectionQuality.SignalQuality, before.HighestDetectionQuality.SignalQuality);
            HighestDetectionQuality.SignalStrength_W = Math.Max(HighestDetectionQuality.SignalStrength_W, before.HighestDetectionQuality.SignalStrength_W);
        }

        /// <summary>Relative error, 0-1, of the mass, thrust and speed estimates (<see cref="ContactIdentification.RelativeError"/>).</summary>
        public double EstimateError => ContactIdentification.RelativeError(HighestDetectionQuality.SignalQuality, BestSignalToNoise);

        /// <summary>Relative error of the range.</summary>
        public double RangeError => ContactIdentification.RangeRelativeError(RangeKnown, BestSignalToNoise);

        /// <summary>An estimate of <paramref name="trueValue"/> with its ± error, as the faction sees it: the value, rounded to its error.</summary>
        public (double value, double plusMinus) Estimate(double trueValue)
        {
            double err = Math.Abs(trueValue) * EstimateError;
            if (err <= 0)
                return (trueValue, 0);
            double step = Math.Pow(10, Math.Floor(Math.Log10(err)));
            return (Math.Round(trueValue / step) * step, err);
        }

        //jsonconstructor
        public SensorInfoDB() { }

        internal SensorInfoDB(Entity factionEntity, Entity detectedEntity, DateTime atDate)
        {
            FactionId = factionEntity.Id;
            DetectedEntity = detectedEntity;
            LastDetection = atDate;
        }

        public override object Clone()
        {
            return new SensorInfoDB(this);
        }

        internal SensorInfoDB(SensorInfoDB db)
        {
            FactionId = db.FactionId;
            DetectedEntity = db.DetectedEntity;
            SensorContact = db.SensorContact;
            LastDetection = db.LastDetection;
            LatestDetectionQuality = db.LatestDetectionQuality;
            HighestDetectionQuality = db.HighestDetectionQuality;
            IdLevel = db.IdLevel;
            BestElements = db.BestElements;
            BestSignalToNoise = db.BestSignalToNoise;
            RangeKnown = db.RangeKnown;
            RangeKnownAt = db.RangeKnownAt;
            LastScannerId = db.LastScannerId;
            LastScannerAt = db.LastScannerAt;
            PaintingUsAt = db.PaintingUsAt;
            Motion = db.Motion;
            Signature = db.Signature;
            HeldUntil = db.HeldUntil;
        }
    }
}

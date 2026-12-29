using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Arthur.LmuOverlay
{
    public sealed class BrakingRuntimeOptions
    {
        public bool Enabled;
        public int AudioMode = BrakingAudioMode.BpaFull;
        public int VolumePercent = 80;
        public int OffsetMeters;
        public int ActiveSlot = BrakingSlot.TrackBest;
        public bool OnlyHeavyAndMedium;
        public bool AllowSoundPlayback;
        public bool AutoSaveEnabled = true;
        public int CatalogRevision;
    }

    public sealed class BrakingSessionCandidates
    {
        public string TrackName = "";
        public double TrackLengthMeters;
        public BrakeCategory Category;
        public bool IsWet;
        public string CategoryLabel = "";
        public BrakingProfile PlayerBest;
        public BrakingProfile OtherBest;
        public bool HasTrackContext { get { return !string.IsNullOrWhiteSpace(TrackName) && TrackLengthMeters >= 500; } }
        public bool HasAny { get { return PlayerBest != null || OtherBest != null; } }
    }

    public sealed class BrakingState
    {
        public bool Evaluated;
        public bool Enabled;
        public bool AudioActive;
        public bool HasReference;
        public bool ReferenceIsTemporary;
        public bool ActiveOnTrack;
        public bool IsWet;
        public int ActiveSlot = BrakingSlot.MyBest;
        public string TrackLabel = "";
        public string CategoryLabel = "";
        public string CarLabel = "";
        public string ReferenceSource = "";
        public string StatusText = "Aguardando o LMU";
        public BrakingStage Stage = BrakingStage.Idle;
        public int CountdownStep;          // 0=Idle, 1=Green (~1.5s), 2=Yellow (~1.0s), 3=Orange (~0.5s), 4=Red Braking/Trail
        public double TargetBrakePressure; // 0..1 live reference brake pressure for BPA circle radius & continuous audio
        public double PeakBrakePressure;   // 0..1 peak brake pressure expected for the upcoming corner (shown during countdown)
        public double PlayerBrakePressure; // 0..1 live player brake pressure (optional comparison ring)
        public double ZoneProgress;        // 0..1 progress from brake point (0) through trail-braking release to apex (1)
        public double BrakePointMeters = double.NaN;
        public double LiveDistanceMeters = double.NaN;
        public double DistanceRemainingMeters = double.NaN;
        public double TimeToBrakeSeconds = double.NaN;
        public int ZoneIndex = -1;
        public int TotalZones;
        public int TrackedClassCars;

        public BrakingState Copy()
        {
            return (BrakingState)MemberwiseClone();
        }
    }

    public sealed class BrakingTracker
    {
        sealed class CarLapRecorder
        {
            public bool IsPlayer;
            public string DriverName = "";
            public double StartTime = double.NaN;
            public double LastTime = double.NaN;
            public double LastDistance = double.NaN;
            public double MinDistance = double.PositiveInfinity;
            public double MaxDistance = -1;
            public int StartLaps = -1;
            public bool Corrupted;
            public double StartLastLap;
            public bool Invalid;
            public bool Unscored;
            public bool HadWetSamples;
            public readonly List<TelemetrySpeedSample> Samples = new List<TelemetrySpeedSample>(1024);

            public void Reset(double time, double dist, int laps, string driverName, double lastLap)
            {
                DriverName = driverName ?? "";
                StartTime = time;
                LastTime = time;
                LastDistance = dist;
                MinDistance = dist;
                MaxDistance = dist;
                StartLaps = laps;
                StartLastLap = Format.Finite(lastLap) && lastLap > 0 ? lastLap : -1.0;
                Corrupted = false;
                Invalid = false;
                Unscored = false;
                HadWetSamples = false;
                Samples.Clear();
            }
        }

        readonly IBrakingSoundPlayer sound;
        readonly object candidateLock = new object();
        BrakingRuntimeOptions currentOptions = new BrakingRuntimeOptions();

        // Volatile RAM-only candidates from the current (or just-finished) event weekend.
        // Kept across Treino -> Qualy -> Aquecimento -> Corrida of the same event/track/server/class;
        // never written to disk automatically; cleared when a NEW event/match starts or the app closes.
        string candidateSessionSig = "";
        string candidateEventKey = "";
        int candidateLastSession = -1;
        string candidateTrackName = "";
        double candidateTrackLength;
        BrakeCategory candidateCategory;
        bool liveTrackWet;
        BrakingProfile sessionPlayerBest;
        BrakingProfile sessionOtherBest;

        string cachedSignature = "";
        BrakingProfile cachedProfile;
        bool cachedProfileTemporary;
        BrakeCategory cachedCategory;
        string cachedCarLabel = "";
        ResolvedBrakingPoint[] cachedPoints = new ResolvedBrakingPoint[0];
        int internalProfileRevision;

        int activeZoneIndex = -1;
        bool activeZoneArmedFromAhead;
        BrakingStage highestAnnounced = BrakingStage.Idle;
        int highestBpaStep;
        double brakeStartedClock = double.NaN;
        double lastZoneDiff = double.NaN;

        // Same-clock dead-reckoning anchor so 2-5 Hz Scoring updates integrate smoothly at 125 Hz
        double anchorRawLapDist = double.NaN;
        double integratedLapDist = double.NaN;
        double anchorClock = double.NaN;
        double lastIntegrateClock = double.NaN;
        double lastScoringElapsed = double.NaN;
        uint lastScoringEvent;

        readonly Dictionary<int, CarLapRecorder> recorders = new Dictionary<int, CarLapRecorder>();

        public BrakingTracker(IBrakingSoundPlayer player, LearningStore store = null)
        {
            sound = player;
        }

        public void UpdateOptions(BrakingRuntimeOptions next)
        {
            if (next != null)
                Interlocked.Exchange(ref currentOptions, next);
        }

        public void NotifyProfileChanged()
        {
            Interlocked.Increment(ref internalProfileRevision);
        }

        public BrakingSessionCandidates GetSessionCandidates()
        {
            lock (candidateLock)
            {
                return new BrakingSessionCandidates
                {
                    TrackName = candidateTrackName,
                    TrackLengthMeters = candidateTrackLength,
                    Category = candidateCategory,
                    IsWet = liveTrackWet,
                    CategoryLabel = BrakingDatabase.CategoryName(candidateCategory),
                    PlayerBest = sessionPlayerBest,
                    OtherBest = sessionOtherBest
                };
            }
        }

        public void DiscardSessionCandidates()
        {
            lock (candidateLock)
            {
                sessionPlayerBest = null;
                sessionOtherBest = null;
            }
            Interlocked.Increment(ref internalProfileRevision);
        }

        public void ResetLatch()
        {
            ResetZoneLatch();
            ResetTrackingAnchor();
        }

        void SilenceContinuousAudio()
        {
            var engine = sound as BrakingAudioEngine;
            if (engine != null) engine.SilenceContinuous();
        }

        void ResetZoneLatch()
        {
            activeZoneIndex = -1;
            activeZoneArmedFromAhead = false;
            highestAnnounced = BrakingStage.Idle;
            highestBpaStep = 0;
            brakeStartedClock = double.NaN;
            lastZoneDiff = double.NaN;
            SilenceContinuousAudio();
        }

        void ResetTrackingAnchor()
        {
            anchorRawLapDist = double.NaN;
            integratedLapDist = double.NaN;
            anchorClock = double.NaN;
            lastIntegrateClock = double.NaN;
            lastScoringElapsed = double.NaN;
            lastScoringEvent = 0;
        }

        static double SignedCircularDelta(double currentMeters, double targetMeters, double trackLen)
        {
            double diff = targetMeters - currentMeters;
            if (diff > trackLen * 0.5) diff -= trackLen;
            else if (diff < -trackLen * 0.5) diff += trackLen;
            return diff;
        }

        double ComputeLiveDistance(Frame f, Driver d, double trackLen, double clockNow)
        {
            double raw = BrakingDatabase.WrapDistance(d.LapDistance, trackLen);
            bool scoringUpdated = !Format.Finite(anchorRawLapDist)
                || Math.Abs(raw - anchorRawLapDist) > 0.01
                || (f.ScoringEvent != 0 && f.ScoringEvent != lastScoringEvent)
                || (Format.Finite(f.Elapsed) && f.Elapsed != lastScoringElapsed);

            if (scoringUpdated)
            {
                // Ignore tiny backward Scoring jitter [-12m, 0) while moving forward at speed so we never snap back across S/F!
                double deltaFromIntegrated = Format.Finite(integratedLapDist)
                    ? SignedCircularDelta(integratedLapDist, raw, trackLen)
                    : 0.0;
                bool minorBackwardJitter = Format.Finite(integratedLapDist)
                    && Format.Finite(f.Speed) && f.Speed > 25.0
                    && deltaFromIntegrated < -0.05 && deltaFromIntegrated > -12.0;

                anchorRawLapDist = raw;
                if (!minorBackwardJitter) integratedLapDist = raw;
                anchorClock = clockNow;
                lastIntegrateClock = clockNow;
                lastScoringElapsed = f.Elapsed;
                lastScoringEvent = f.ScoringEvent;
                return integratedLapDist;
            }

            if (Format.Finite(clockNow) && Format.Finite(anchorClock) && Format.Finite(lastIntegrateClock) && Format.Finite(f.Speed) && f.Speed > 1.0)
            {
                double totalDt = clockNow - anchorClock;
                double stepDt = clockNow - lastIntegrateClock;
                if (totalDt > 0.0 && totalDt <= 1.25 && stepDt > 0.0)
                {
                    // Always advance lastIntegrateClock (clamping hitch spikes to 0.25s) so a brief UI/OS stall never freezes dead-reckoning
                    double effStep = Math.Min(stepDt, 0.25);
                    integratedLapDist = BrakingDatabase.WrapDistance(integratedLapDist + effStep * (f.Speed / 3.6), trackLen);
                    lastIntegrateClock = clockNow;
                }
            }
            return Format.Finite(integratedLapDist) ? integratedLapDist : anchorRawLapDist;
        }

        static string SessionShortLabel(int session)
        {
            if (session >= 10 && session <= 13) return "Corrida";
            if (session >= 5 && session <= 8) return "Qualy";
            if (session == 9) return "Aquec.";
            return "Treino";
        }

        public void Apply(Frame f)
        {
            if (f == null) return;
            var opts = Interlocked.CompareExchange(ref currentOptions, null, null) ?? new BrakingRuntimeOptions();
            int activeSlot = BrakingSlot.Normalize(opts.ActiveSlot);

            if (!f.Connected || string.IsNullOrWhiteSpace(f.Track) || f.TrackLength < 500)
            {
                // Keep sessionPlayerBest / sessionOtherBest intact in RAM after the race finishes
                // so the user can open the app in the menu and explicitly click Save!
                // They are only cleared when a NEW session begins or when the app closes.
                liveTrackWet = false;
                ResetLatch();
                recorders.Clear();
                f.Braking = new BrakingState
                {
                    Evaluated = true,
                    ActiveSlot = activeSlot,
                    StatusText = "Aguardando sessão no LMU"
                };
                return;
            }

            var d = f.Drivers.FirstOrDefault(x => x.IsPlayer);
            string rawClass = d != null && !string.IsNullOrWhiteSpace(d.Class) ? d.Class : f.PlayerClass;
            string rawCar = d != null && !string.IsNullOrWhiteSpace(d.CarName)
                ? d.CarName
                : (!string.IsNullOrWhiteSpace(f.VehicleModel) ? f.VehicleModel : (d != null ? d.VehicleKey : ""));
            string rawKey = d != null ? d.VehicleKey : "";

            // Guard transient session-transition frames where the player car isn't populated yet so we never
            // misclassify Hypercar/LMP2/GTE as LMGT3 and accidentally wipe weekend braking candidates.
            if (d == null && string.IsNullOrWhiteSpace(rawClass) && string.IsNullOrWhiteSpace(rawCar) && string.IsNullOrWhiteSpace(rawKey))
            {
                ResetZoneLatch();
                f.Braking = new BrakingState
                {
                    Evaluated = true,
                    Enabled = opts.Enabled,
                    ActiveSlot = activeSlot,
                    TrackLabel = f.Track,
                    StatusText = "Aguardando seu carro"
                };
                return;
            }

            var detectedCat = BrakingDatabase.IdentifyCategory(rawClass, rawCar, rawKey);

            // Track condition (Seco vs Molhado) with hysteresis so light drizzle near threshold never flickers
            bool rawWet = Format.IsWetTrack(f);
            bool clearDry = (!Format.Finite(f.Raining) || f.Raining < 0.02)
                && (!Format.Finite(f.AvgPathWetness) || f.AvgPathWetness < 0.05);
            if (rawWet) liveTrackWet = true;
            else if (clearDry) liveTrackWet = false;
            bool isWetNow = liveTrackWet;

            // Keep candidates across Test Day -> Treino -> Qualy -> Aquecimento -> Corrida of the SAME event/track/server/class.
            int roundedEventLen = (int)(Math.Round(f.TrackLength / 10.0) * 10);
            string eventKey = BrakingDatabase.CanonicalCircuitId(f.Track) + "|" + roundedEventLen.ToString(CultureInfo.InvariantCulture)
                + "|" + (f.Server ?? "").Trim() + "|" + ((int)detectedCat).ToString(CultureInfo.InvariantCulture)
                + "|" + f.GameWindow.ToString(CultureInfo.InvariantCulture) + "|" + (f.Demo ? "1" : "0");
            string sessionSig = f.SessionKey + "|" + ((int)detectedCat).ToString(CultureInfo.InvariantCulture);
            if (sessionSig != candidateSessionSig)
            {
                bool sameWeekendAdvance = !string.IsNullOrEmpty(candidateEventKey)
                    && eventKey == candidateEventKey
                    && f.Session >= 0 && candidateLastSession >= 0
                    && f.Session > candidateLastSession;
                lock (candidateLock)
                {
                    candidateSessionSig = sessionSig;
                    candidateEventKey = eventKey;
                    if (f.Session >= 0) candidateLastSession = f.Session;
                    candidateTrackName = f.Track;
                    candidateTrackLength = f.TrackLength;
                    candidateCategory = detectedCat;
                    if (!sameWeekendAdvance)
                    {
                        liveTrackWet = Format.IsWetTrack(f);
                        sessionPlayerBest = null;
                        sessionOtherBest = null;
                    }
                }
                ResetLatch();
                recorders.Clear();
                Interlocked.Increment(ref internalProfileRevision);
            }
            else if (f.TrainingReset)
            {
                ResetLatch();
                if (d != null) recorders.Remove(d.Id);
            }

            EnsureProfileLoaded(f.Track, f.TrackLength, detectedCat, isWetNow, rawCar, opts);

            double trackLen = f.TrackLength;
            double clockNow = Format.Finite(f.TelemetryElapsed) && f.TelemetryElapsed >= 0 ? f.TelemetryElapsed : f.ReadAt;
            bool playerOnTrack = f.HasTelemetry && !f.Stale && !f.ScoringStale && f.InRealtime && f.Phase != 9 && !f.Demo
                && d != null && !d.InGarage && !d.InPits && !f.InPitLane
                && Format.Finite(d.LapDistance);

            if (!playerOnTrack)
                ResetTrackingAnchor();

            double liveDistance = playerOnTrack ? ComputeLiveDistance(f, d, trackLen, clockNow) : double.NaN;

            // Continuously record clean laps and auto-save new personal / track records per Circuit + Layout + Class + Condition
            int trackedCars = RecordSessionLaps(f, d, detectedCat, isWetNow, trackLen, clockNow, playerOnTrack, liveDistance, opts.AutoSaveEnabled);

            // Reload if a newly completed session lap became a temporary fallback candidate
            EnsureProfileLoaded(f.Track, f.TrackLength, detectedCat, isWetNow, rawCar, opts);

            string catName = BrakingDatabase.CategoryName(detectedCat);
            string condName = BrakingDatabase.ConditionName(isWetNow);
            string slotLabel = BrakingSlot.Name(activeSlot);
            bool brakingAudioActive = opts.Enabled && opts.AllowSoundPlayback && opts.AudioMode != BrakingAudioMode.Silent;
            if (cachedProfile == null || cachedPoints.Length == 0)
            {
                // Keep tracking anchor alive so lap 1 records 125 Hz dead-reckoned braking points accurately!
                ResetZoneLatch();
                string waitMsg = activeSlot == BrakingSlot.MyBest
                    ? "Sem 'Meu melhor' em " + f.Track + " (" + catName + " · " + condName + ") • complete 1 volta limpa para salvar automaticamente"
                    : "Sem 'Melhor da pista' em " + f.Track + " (" + catName + " · " + condName + ") • aguardando 1 volta limpa (" + trackedCars + " na pista)";
                f.Braking = new BrakingState
                {
                    Evaluated = true,
                    Enabled = opts.Enabled,
                    AudioActive = false,
                    HasReference = false,
                    IsWet = isWetNow,
                    ActiveSlot = activeSlot,
                    ActiveOnTrack = playerOnTrack,
                    TrackLabel = f.Track,
                    CategoryLabel = catName,
                    CarLabel = cachedCarLabel,
                    LiveDistanceMeters = liveDistance,
                    TrackedClassCars = trackedCars,
                    StatusText = waitMsg
                };
                return;
            }

            if (!playerOnTrack)
            {
                ResetZoneLatch();
                f.Braking = new BrakingState
                {
                    Evaluated = true,
                    Enabled = opts.Enabled,
                    AudioActive = false,
                    HasReference = true,
                    IsWet = isWetNow,
                    ReferenceIsTemporary = cachedProfileTemporary,
                    ActiveSlot = activeSlot,
                    ActiveOnTrack = false,
                    TrackLabel = f.Track,
                    CategoryLabel = catName,
                    CarLabel = cachedCarLabel,
                    ReferenceSource = cachedProfile.Source,
                    TotalZones = cachedPoints.Length,
                    TrackedClassCars = trackedCars,
                    StatusText = "Nos boxes • " + slotLabel + " (" + condName + "): " + cachedPoints.Length + " pontos (" + cachedProfile.Source + ")"
                };
                return;
            }

            // 1. Track active RED braking + trail-braking zone from brake onset all the way to release at apex.
            ResolvedBrakingPoint selected = null;
            double selectedDiff = double.PositiveInfinity;
            bool holdingActiveBrake = false;
            double activeTargetBrake = 0.0;
            double activeProgress = 0.0;

            if (activeZoneIndex >= 0 && activeZoneIndex < cachedPoints.Length && activeZoneArmedFromAhead)
            {
                var cur = cachedPoints[activeZoneIndex];
                double curDiff = SignedCircularDelta(liveDistance, cur.BrakeMeters, trackLen);
                double zoneLen = Math.Max(20.0, cur.ZoneLengthMeters > 0 ? cur.ZoneLengthMeters : 80.0);
                bool justCrossedFromAhead = !Format.Finite(brakeStartedClock) && Format.Finite(lastZoneDiff) && lastZoneDiff > -2.0 && curDiff <= 2.0 && curDiff >= -zoneLen;
                if (justCrossedFromAhead) brakeStartedClock = clockNow;
                if (Format.Finite(brakeStartedClock))
                {
                    double elapsedInZone = Format.Finite(clockNow) ? clockNow - brakeStartedClock : 0.0;
                    bool withinZoneSpan = curDiff <= 5.0 && curDiff >= -zoneLen && elapsedInZone >= -0.1 && elapsedInZone <= 9.0;
                    if (withinZoneSpan)
                    {
                        double intoZone = Math.Max(0.0, -curDiff);
                        double prog = Format.Clamp(intoZone / zoneLen, 0.0, 1.0);
                        double refBrake = cur.SourceZone != null ? cur.SourceZone.SampleTargetBrake(prog) : 0.85;
                        // Prevent 1-frame attack flicker (0.90 -> 0.15) when BrakeCurve starts ramping right at 0m
                        if (intoZone <= 4.0)
                        {
                            double peakHint = cur.SourceZone != null && cur.SourceZone.PeakBrake > 0.25 ? cur.SourceZone.PeakBrake : 0.90;
                            refBrake = Math.Max(refBrake, Math.Min(0.92, peakHint));
                        }
                        bool exitedOnThrottle = prog >= 0.45 && Format.Finite(f.Throttle) && f.Throttle >= 0.60 && (!Format.Finite(f.Brake) || f.Brake < 0.06);
                        if (refBrake >= 0.04 && !exitedOnThrottle)
                        {
                            selected = cur;
                            selectedDiff = curDiff;
                            holdingActiveBrake = true;
                            activeTargetBrake = refBrake;
                            activeProgress = prog;
                        }
                    }
                }
            }

            // 2. Otherwise target the closest upcoming braking point strictly ahead (diff >= -2.0m).
            if (selected == null)
            {
                for (int i = 0; i < cachedPoints.Length; i++)
                {
                    var pt = cachedPoints[i];
                    double diff = SignedCircularDelta(liveDistance, pt.BrakeMeters, trackLen);
                    if (diff < -2.0) diff += trackLen;
                    if (diff < selectedDiff)
                    {
                        selectedDiff = diff;
                        selected = pt;
                    }
                }
            }

            if (selected == null)
            {
                ResetZoneLatch();
                f.Braking = new BrakingState
                {
                    Evaluated = true,
                    Enabled = opts.Enabled,
                    HasReference = true,
                    ActiveSlot = activeSlot,
                    ActiveOnTrack = true,
                    TrackLabel = f.Track,
                    CategoryLabel = catName,
                    CarLabel = cachedCarLabel,
                    StatusText = "Sem pontos ativos"
                };
                return;
            }

            if (selected.Index != activeZoneIndex || (Format.Finite(lastZoneDiff) && selectedDiff > lastZoneDiff + 160.0))
            {
                bool justExitedZone = activeZoneIndex >= 0 && activeZoneIndex != selected.Index && Format.Finite(brakeStartedClock);
                activeZoneIndex = selected.Index;
                activeZoneArmedFromAhead = selectedDiff > 4.0 || (justExitedZone && selectedDiff >= -1.0);
                highestAnnounced = BrakingStage.Idle;
                highestBpaStep = 0;
                brakeStartedClock = double.NaN;
            }
            else if (selectedDiff > 4.0)
            {
                activeZoneArmedFromAhead = true;
            }
            lastZoneDiff = selectedDiff;

            double speedKmh = Format.Finite(f.Speed) ? Math.Max(0, f.Speed) : 0;
            double speedMps = Math.Max(18.0, speedKmh / 3.6);
            double ttb = selectedDiff <= 0 ? 0.0 : selectedDiff / speedMps;

            // Trophi.ai BPA flow:
            //   Step 1 Green (~1.55s) -> Step 2 Yellow (~1.05s) -> Step 3 Orange (~0.52s) -> Step 4 Red Attack + Trail-Braking Release!
            BrakingStage stage;
            int countdownStep = 0;
            double targetBrake = 0.0;
            double zoneProgress = 0.0;

            if (holdingActiveBrake && speedKmh >= 35.0)
            {
                stage = BrakingStage.BrakeNow;
                countdownStep = 4;
                targetBrake = activeTargetBrake;
                zoneProgress = activeProgress;
            }
            else if (speedKmh < 45.0)
            {
                if (holdingActiveBrake) ResetZoneLatch();
                stage = BrakingStage.Idle;
            }
            else if (activeZoneArmedFromAhead && (selectedDiff <= 2.0 || ttb <= 0.04))
            {
                stage = BrakingStage.BrakeNow;
                countdownStep = 4;
                if (!Format.Finite(brakeStartedClock)) brakeStartedClock = clockNow;
                double zoneLen = Math.Max(20.0, selected.ZoneLengthMeters > 0 ? selected.ZoneLengthMeters : 80.0);
                zoneProgress = Format.Clamp(Math.Max(0.0, -selectedDiff) / zoneLen, 0.0, 1.0);
                targetBrake = selected.SourceZone != null ? selected.SourceZone.SampleTargetBrake(zoneProgress) : 0.90;
                if (targetBrake < 0.25) targetBrake = 0.90;
            }
            else if (activeZoneArmedFromAhead && ttb <= 0.55)
            {
                stage = BrakingStage.Prepare;
                countdownStep = 3;
            }
            else if (activeZoneArmedFromAhead && ttb <= 1.08)
            {
                stage = BrakingStage.Prepare;
                countdownStep = 2;
            }
            else if (activeZoneArmedFromAhead && ttb <= 1.60)
            {
                stage = BrakingStage.Prepare;
                countdownStep = 1;
            }
            else
            {
                stage = BrakingStage.Idle;
            }

            // Never regress countdown visually (e.g. Orange -> Yellow -> Green) when driver starts braking early before the marker!
            if (stage == BrakingStage.Prepare && highestBpaStep >= 1 && highestBpaStep <= 3)
                countdownStep = Math.Max(countdownStep, highestBpaStep);
            else if (stage == BrakingStage.Idle && activeZoneArmedFromAhead && speedKmh >= 45.0 && highestBpaStep >= 1 && highestBpaStep <= 3 && selectedDiff <= 140.0)
            {
                stage = BrakingStage.Prepare;
                countdownStep = highestBpaStep;
            }

            if (stage == BrakingStage.BrakeNow && !Format.Finite(brakeStartedClock))
                brakeStartedClock = clockNow;

            var bpaEngine = sound as BrakingAudioEngine;
            if (bpaEngine != null)
            {
                if (countdownStep > highestBpaStep)
                {
                    highestBpaStep = countdownStep;
                    if (stage > highestAnnounced) highestAnnounced = stage;
                    if (brakingAudioActive)
                        bpaEngine.PlayBpaStep(countdownStep, opts.AudioMode, opts.VolumePercent);
                }
                bpaEngine.UpdateContinuousBrake(
                    targetBrake,
                    brakingAudioActive && stage == BrakingStage.BrakeNow && targetBrake >= 0.04,
                    opts.AudioMode,
                    opts.VolumePercent);
            }
            else if (stage >= BrakingStage.Prepare && stage > highestAnnounced)
            {
                highestAnnounced = stage;
                if (countdownStep > highestBpaStep) highestBpaStep = countdownStep;
                if (brakingAudioActive && sound != null)
                    sound.Play(stage, opts.AudioMode, opts.VolumePercent);
            }

            double peakBrake = selected.SourceZone != null && Format.Finite(selected.SourceZone.PeakBrake) && selected.SourceZone.PeakBrake > 0.15
                ? Format.Clamp(selected.SourceZone.PeakBrake, 0.20, 1.0)
                : (selected.Severity == BrakeSeverity.Heavy ? 0.94 : selected.Severity == BrakeSeverity.Medium ? 0.72 : 0.48);

            f.Braking = new BrakingState
            {
                Evaluated = true,
                Enabled = opts.Enabled,
                AudioActive = brakingAudioActive,
                HasReference = true,
                IsWet = isWetNow,
                ReferenceIsTemporary = cachedProfileTemporary,
                ActiveSlot = activeSlot,
                ActiveOnTrack = true,
                TrackLabel = f.Track,
                CategoryLabel = catName,
                CarLabel = cachedCarLabel,
                ReferenceSource = cachedProfile.Source,
                StatusText = f.Track + " • " + catName + " · " + condName + " • " + slotLabel + " (" + cachedPoints.Length + " pontos)",
                Stage = stage,
                CountdownStep = countdownStep,
                TargetBrakePressure = targetBrake,
                PeakBrakePressure = peakBrake,
                PlayerBrakePressure = Format.Finite(f.Brake) ? Format.Clamp(f.Brake, 0.0, 1.0) : 0.0,
                ZoneProgress = zoneProgress,
                BrakePointMeters = selected.BrakeMeters,
                LiveDistanceMeters = liveDistance,
                DistanceRemainingMeters = selectedDiff,
                TimeToBrakeSeconds = ttb,
                ZoneIndex = selected.Index,
                TotalZones = cachedPoints.Length,
                TrackedClassCars = trackedCars
            };
        }

        int RecordSessionLaps(Frame f, Driver player, BrakeCategory category, bool isWetNow, double trackLen, double playerClock, bool playerOnTrack, double playerLiveDist, bool autoSaveEnabled)
        {
            if (f.ScoringStale || f.Phase == 9 || f.Demo || f.Drivers == null || f.Drivers.Count == 0)
                return 0;

            int trackedCount = 0;

            for (int i = 0; i < f.Drivers.Count; i++)
            {
                var drv = f.Drivers[i];
                if (drv == null || drv.FinishStatus > 1) continue;
                if (BrakingDatabase.IdentifyCategory(drv.Class, drv.CarName, drv.VehicleKey) != category)
                    continue;

                bool isPlayer = drv.IsPlayer;
                bool activeCar = isPlayer
                    ? playerOnTrack && Format.Finite(playerLiveDist) && Format.Finite(f.Speed)
                    : !drv.InPits && !drv.InGarage && Format.Finite(drv.LapDistance) && Format.Finite(drv.Speed) && Format.Finite(f.Elapsed);

                if (!activeCar)
                {
                    recorders.Remove(drv.Id);
                    continue;
                }

                trackedCount++;
                double sampleTime = isPlayer ? playerClock : f.Elapsed;
                double sampleDist = isPlayer ? playerLiveDist : BrakingDatabase.WrapDistance(drv.LapDistance, trackLen);
                double sampleSpeed = isPlayer ? f.Speed : drv.Speed;

                CarLapRecorder rec;
                if (!recorders.TryGetValue(drv.Id, out rec))
                {
                    rec = new CarLapRecorder { IsPlayer = isPlayer };
                    rec.Reset(sampleTime, sampleDist, drv.Laps, drv.Name, drv.LastLap);
                    recorders[drv.Id] = rec;
                }

                double dt = sampleTime - rec.LastTime;
                if (dt < 0 || dt > 2.5)
                {
                    rec.Reset(sampleTime, sampleDist, drv.Laps, drv.Name, drv.LastLap);
                    continue;
                }
                if (isPlayer && dt < 0.032 && rec.Samples.Count > 0) continue;
                if (!isPlayer && dt < 0.04 && rec.Samples.Count > 0) continue;

                // Track invalid / cut-track laps (mLapInvalidated or mCountLapFlag == 1) and out-laps (mCountLapFlag == 0)
                if ((isPlayer && f.LapInvalid) || drv.CountLapFlag == 1)
                    rec.Invalid = true;
                if (drv.CountLapFlag == 0 && (sampleTime - rec.StartTime) >= 2.0)
                    rec.Unscored = true;
                if (isWetNow)
                    rec.HadWetSamples = true;

                // Detect lap crossing (Start/Finish wrap)
                bool wrapped = rec.LastDistance > trackLen * 0.85 && sampleDist < trackLen * 0.15;
                bool lapIncremented = rec.StartLaps >= 0 && drv.Laps == rec.StartLaps + 1 && sampleDist < trackLen * 0.25;

                if (wrapped || lapIncremented)
                {
                    double edgeMargin = Math.Min(180.0, trackLen * 0.05);
                    bool fullCoverage = !rec.Corrupted
                        && !rec.Invalid
                        && !rec.Unscored
                        && rec.MinDistance <= edgeMargin
                        && rec.MaxDistance >= trackLen - edgeMargin
                        && rec.Samples.Count >= 35;

                    if (fullCoverage)
                    {
                        double elapsedDuration = sampleTime - rec.StartTime;
                        // Trust Scoring LastLap when Scoring advanced the lap with a fresh value (or matches measured elapsed time).
                        // Never adopt a stale previous-lap LastLap when dead-reckoning wraps ahead of Scoring or LastLap didn't update!
                        bool hasOfficial = Format.Finite(drv.LastLap) && drv.LastLap > 15.0;
                        bool scoringIncremented = rec.StartLaps >= 0 && drv.Laps > rec.StartLaps;
                        bool officialUpdated = hasOfficial && (rec.StartLastLap <= 0 || Math.Abs(drv.LastLap - rec.StartLastLap) > 0.0005);
                        bool officialMatches = hasOfficial && Format.Finite(elapsedDuration) && Math.Abs(drv.LastLap - elapsedDuration) <= 1.8;
                        double duration = (scoringIncremented && (officialUpdated || officialMatches))
                            ? drv.LastLap
                            : elapsedDuration;
                        if (duration >= 20.0 && duration <= 1200.0)
                        {
                            var zones = isPlayer
                                ? BrakingDatabase.ExtractZonesFromPedalSamples(rec.Samples, trackLen)
                                : BrakingDatabase.ExtractZonesFromSpeedSamples(rec.Samples, trackLen);

                            if (zones.Length >= 2)
                            {
                                bool lapIsWet = rec.HadWetSamples || isWetNow;
                                string phaseTag = SessionShortLabel(f.Session) + (lapIsWet ? " · Chuva" : "");
                                string srcName = isPlayer
                                    ? "Sua volta · " + phaseTag + " (" + Format.Lap(duration) + ")"
                                    : (string.IsNullOrWhiteSpace(drv.Name) ? "Classe " + BrakingDatabase.CategoryName(category) : drv.Name)
                                      + " · " + phaseTag + " (" + Format.Lap(duration) + ")";

                                var candidate = new BrakingProfile
                                {
                                    TrackName = f.Track,
                                    TrackLengthMeters = trackLen,
                                    Category = (int)category,
                                    Slot = isPlayer ? BrakingSlot.MyBest : BrakingSlot.TrackBest,
                                    IsWet = lapIsWet,
                                    Source = srcName,
                                    ReferenceLapTime = duration,
                                    FromPlayerPedal = isPlayer,
                                    Zones = zones
                                };

                                bool updated = false;
                                lock (candidateLock)
                                {
                                    if (isPlayer)
                                    {
                                        if (sessionPlayerBest == null || sessionPlayerBest.IsWet != lapIsWet || duration < sessionPlayerBest.ReferenceLapTime - 0.01)
                                        {
                                            sessionPlayerBest = candidate;
                                            updated = true;
                                        }
                                    }
                                    else
                                    {
                                        if (sessionOtherBest == null || sessionOtherBest.IsWet != lapIsWet || duration < sessionOtherBest.ReferenceLapTime - 0.01)
                                        {
                                            sessionOtherBest = candidate;
                                            updated = true;
                                        }
                                    }
                                }

                                // Automatic atomic background save per Circuit + Layout + Class (never blocks 125 Hz thread,
                                // strictly validated & .bak-protected so existing records can never be corrupted or wiped!)
                                if (autoSaveEnabled)
                                {
                                    if (isPlayer)
                                    {
                                        if (BrakingDatabase.QueueAutoSave(candidate, BrakingSlot.MyBest)) updated = true;
                                        if (BrakingDatabase.QueueAutoSave(candidate, BrakingSlot.TrackBest)) updated = true;
                                    }
                                    else
                                    {
                                        if (BrakingDatabase.QueueAutoSave(candidate, BrakingSlot.TrackBest)) updated = true;
                                    }
                                }

                                if (updated)
                                    Interlocked.Increment(ref internalProfileRevision);
                            }
                        }
                    }

                    // If dead-reckoning wrapped before Scoring incremented drv.Laps, advance StartLaps so the
                    // delayed Scoring increment 100-400 ms later will NOT double-reset the new lap!
                    int nextStartLaps = wrapped && drv.Laps == rec.StartLaps ? drv.Laps + 1 : drv.Laps;
                    rec.Reset(sampleTime, sampleDist, nextStartLaps, drv.Name, drv.LastLap);
                }
                else
                {
                    if (sampleSpeed < 22.0 && rec.Samples.Count > 5)
                        rec.Corrupted = true;
                    if (sampleDist < rec.LastDistance - 40.0 && !(rec.LastDistance > trackLen * 0.85 && sampleDist < trackLen * 0.15))
                        rec.Corrupted = true;
                }

                // Always update progress timestamps/bounds even if sample array reached cap (covers 18+ min laps like Le Mans wet!)
                if (rec.Samples.Count < 32000)
                {
                    rec.Samples.Add(new TelemetrySpeedSample
                    {
                        Time = sampleTime,
                        Distance = sampleDist,
                        SpeedKmh = sampleSpeed,
                        Brake = isPlayer ? f.Brake : 0,
                        HasBrakePedal = isPlayer
                    });
                }
                if (sampleDist < rec.MinDistance) rec.MinDistance = sampleDist;
                if (sampleDist > rec.MaxDistance) rec.MaxDistance = sampleDist;
                rec.LastTime = sampleTime;
                rec.LastDistance = sampleDist;
            }

            return trackedCount;
        }

        void EnsureProfileLoaded(string track, double trackLength, BrakeCategory category, bool isWet, string carName, BrakingRuntimeOptions opts)
        {
            int roundedLen = Format.Finite(trackLength) ? (int)(Math.Round(trackLength / 10.0) * 10) : 0;
            int rev = Volatile.Read(ref internalProfileRevision);
            int slot = BrakingSlot.Normalize(opts.ActiveSlot);
            string signature = (track ?? "") + "|" + roundedLen.ToString(CultureInfo.InvariantCulture)
                + "|" + ((int)category).ToString(CultureInfo.InvariantCulture)
                + "|" + slot.ToString(CultureInfo.InvariantCulture)
                + "|" + (isWet ? "1" : "0")
                + "|" + opts.OffsetMeters.ToString(CultureInfo.InvariantCulture)
                + "|" + (opts.OnlyHeavyAndMedium ? "1" : "0")
                + "|" + opts.CatalogRevision.ToString(CultureInfo.InvariantCulture)
                + "|" + rev.ToString(CultureInfo.InvariantCulture);

            if (signature == cachedSignature) return;

            cachedSignature = signature;
            cachedCategory = category;
            cachedCarLabel = !string.IsNullOrWhiteSpace(carName) ? carName.Trim() : BrakingDatabase.CategoryName(category);

            // Strictly isolate Seco vs Molhado so a dry late-braking reference NEVER misguides you on a wet track!
            BrakingProfile saved = BrakingDatabase.GetProfile(track, trackLength, category, slot, isWet);
            BrakingProfile sessionCand;
            lock (candidateLock)
            {
                var pCand = sessionPlayerBest != null && sessionPlayerBest.IsWet == isWet ? sessionPlayerBest : null;
                var oCand = sessionOtherBest != null && sessionOtherBest.IsWet == isWet ? sessionOtherBest : null;
                if (slot == BrakingSlot.MyBest)
                {
                    sessionCand = pCand;
                }
                else
                {
                    if (oCand != null && pCand != null)
                        sessionCand = pCand.ReferenceLapTime <= oCand.ReferenceLapTime + 0.01 ? pCand : oCand;
                    else
                        sessionCand = oCand ?? pCand;
                }
            }

            bool sessionBeatsSaved = sessionCand != null && saved != null
                && sessionCand.ReferenceLapTime > 10 && saved.ReferenceLapTime > 10
                && sessionCand.ReferenceLapTime < saved.ReferenceLapTime - 0.05;

            BrakingProfile nextProfile;
            bool nextTemporary;
            if (saved != null && !sessionBeatsSaved)
            {
                nextProfile = saved;
                nextTemporary = false;
            }
            else if (sessionCand != null)
            {
                nextProfile = sessionCand;
                nextTemporary = true;
            }
            else
            {
                nextProfile = null;
                nextTemporary = false;
            }

            var nextPoints = nextProfile == null
                ? new ResolvedBrakingPoint[0]
                : BrakingDatabase.ResolvePoints(nextProfile, trackLength, opts.OffsetMeters, opts.OnlyHeavyAndMedium);

            bool changed = !ReferenceEquals(cachedProfile, nextProfile)
                || cachedPoints.Length != nextPoints.Length;
            if (!changed)
            {
                for (int i = 0; i < nextPoints.Length; i++)
                {
                    if (Math.Abs(cachedPoints[i].BrakeMeters - nextPoints[i].BrakeMeters) > 0.2)
                    {
                        changed = true;
                        break;
                    }
                }
            }

            cachedProfile = nextProfile;
            cachedProfileTemporary = nextTemporary;
            cachedPoints = nextPoints;
            if (changed) ResetZoneLatch();
        }
    }
}

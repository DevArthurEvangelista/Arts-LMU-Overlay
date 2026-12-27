using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Arthur.LmuOverlay
{
    public static class CoachMode
    {
        public const int Auto = 0;
        public const int Practice = 1;
        public const int Qualifying = 2;
        public const int Race = 3;

        public static readonly string[] Names =
        {
            "Automático (acompanha Treino / Qualy / Corrida do LMU)",
            "Treino (dica curta após cada erro de curva)",
            "Qualy (silêncio total na volta rápida, resumo na linha)",
            "Corrida (engenheiro discreto — só padrões repetidos e pneus)"
        };

        public static int Normalize(int mode)
        {
            return Math.Max(0, Math.Min(3, mode));
        }

        public static int ResolveEffective(int configuredMode, int lmuSession)
        {
            int norm = Normalize(configuredMode);
            if (norm != Auto) return norm;
            if (Format.IsRace(lmuSession)) return Race;
            if (lmuSession >= 5 && lmuSession <= 8) return Qualifying;
            return Practice;
        }

        public static string ShortLabel(int effectiveMode)
        {
            if (effectiveMode == Qualifying) return "QUALY";
            if (effectiveMode == Race) return "CORRIDA";
            return "TREINO";
        }
    }

    public sealed class CoachRuntimeOptions
    {
        public bool Enabled = true;
        public int Mode = CoachMode.Auto;
        public int VolumePercent = 82;
        public bool TopicLockupAndBias = true;
        public bool TopicTrailAbsAndPoint = true;
        public bool TopicExitAndCoast = true;
        public bool TopicTyres = true;
        public bool AllowAudioPlayback = true;
    }

    public sealed class CoachTip
    {
        public string TimeLabel = "";
        public string ModeLabel = "";
        public string Category = "";
        public string PatternKey = "";
        public string Message = "";
        public int Priority;
        public double Score;
        public double CreatedAt;
        public long CreatedAtUtcTicks;
    }

    public sealed class CoachState
    {
        public bool Active;
        public string EffectiveModeLabel = "DESATIVADO";
        public string LastTipCategory = "";
        public string LastTipText = "";
        public int TipsSpokenSession;
        public int FrontLocksStint;
        public int RearLocksStint;
        public int CornersAnalyzedSession;

        public CoachState Copy()
        {
            return (CoachState)MemberwiseClone();
        }
    }

    public sealed class CoachTracker
    {
        const double BrakingGuardSeconds = 3.2;
        const double BrakeReleasedThreshold = 0.07; // Tolerates up to ~5% G29 potentiometer resting brake drag
        const int MaxRecentTips = 6;

        sealed class CornerAccumulator
        {
            public bool Active;
            public double StartTime;
            public double LastTime;
            public double EntrySpeedKmh;
            public double MinSpeedKmh;
            public double BrakeStartDist = double.NaN;
            public double RefBrakeMeters = double.NaN;
            public double PeakBrake;
            public double BrakeDurationSec;
            public double HeavySteerBrakeSec;
            public double MaxBrakeWhileHardSteer;
            public double AbsDurationSec;
            public double FrontLockPeak;
            public double RearLockPeak;
            public double FrontLockSec;
            public double FrontLockKerbSec;
            public double RearLockSec;
            public double FrontLockOnsetBrake = double.NaN;
            public double RearLockOnsetBrake = double.NaN;
            public bool LockWhileHardSteer;
            public bool SeenHighBrake;
            public double HighBrakeDropStart = double.NaN;
            public double BrakeReleaseDuration = double.NaN;
            public double SteerAtBrakeReleaseDeg = double.NaN;
            public double SpeedAtBrakeRelease = double.NaN;
            public bool ReleasedBrake;
            public double CoastDurationSec;
            public double CurrentContiguousCoastSec;
            public double MaxContiguousCoastSec;
            public double LowLatCoastSec;
            public bool InExitPhase;
            public double ExitThrottleHoldSec;
            public double ExitWheelspinSec;
            public double ExitTcSec;
            public int ThrottleHesitations;
            public bool ThrottleWasHigh;
            public bool ThrottleDipped;
            public double StraightAfterCornerSec;
            public double PeakAbsSteerDeg;
            public double EntryDeltaSec = double.NaN;
            public int BrakingZoneNum = -1;
            public int StartLapNumber = -1;

            public void Reset()
            {
                Active = false;
                StartTime = LastTime = 0;
                EntrySpeedKmh = MinSpeedKmh = 0;
                BrakeStartDist = RefBrakeMeters = double.NaN;
                PeakBrake = BrakeDurationSec = HeavySteerBrakeSec = MaxBrakeWhileHardSteer = 0;
                AbsDurationSec = FrontLockPeak = RearLockPeak = FrontLockSec = FrontLockKerbSec = RearLockSec = 0;
                FrontLockOnsetBrake = RearLockOnsetBrake = double.NaN;
                LockWhileHardSteer = false;
                SeenHighBrake = false;
                HighBrakeDropStart = BrakeReleaseDuration = SteerAtBrakeReleaseDeg = SpeedAtBrakeRelease = double.NaN;
                ReleasedBrake = false;
                CoastDurationSec = CurrentContiguousCoastSec = MaxContiguousCoastSec = LowLatCoastSec = 0;
                InExitPhase = false;
                ExitThrottleHoldSec = ExitWheelspinSec = ExitTcSec = 0;
                ThrottleHesitations = 0;
                ThrottleWasHigh = ThrottleDipped = false;
                StraightAfterCornerSec = 0;
                PeakAbsSteerDeg = 0;
                EntryDeltaSec = double.NaN;
                BrakingZoneNum = -1;
                StartLapNumber = -1;
            }
        }

        sealed class LapCornerSummary
        {
            public int CornerNumber;
            public double TimeLostSec;
            public double Score;
            public string ShortCause = "";
            public CoachTip TopTip;
        }

        readonly ICoachSpeaker speaker;
        readonly object tipsLock = new object();
        readonly List<CoachTip> recentTips = new List<CoachTip>(MaxRecentTips + 2);
        CoachRuntimeOptions currentOptions = new CoachRuntimeOptions();

        readonly CornerAccumulator corner = new CornerAccumulator();
        readonly List<CoachTip> qualyLapFindings = new List<CoachTip>(24);
        readonly List<LapCornerSummary> currentLapSummaries = new List<LapCornerSummary>(32);
        readonly Dictionary<string, double> patternLastSpoken = new Dictionary<string, double>(StringComparer.Ordinal);
        readonly Dictionary<string, int> racePatternCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        string lastSessionKey = "";
        double lastSampleTime = double.NaN;
        int lastLapNumber = -1;
        bool lastInPits = true;
        bool wasOnFlyingQualyLap;
        bool wasOnTimedLap;
        int qualyLapCornersCount;
        int lapCornersCount;
        int raceLapsSincePostSummary;

        int frontLocksStint;
        int rearLocksStint;
        int cornersAnalyzedSession;
        int tipsSpokenSession;
        string lastTipCategory = "";
        string lastTipText = "";

        double lastSpokenAt = -100;
        double lastHotTyreAt = -100;
        double frontHotAccumSec;
        double rearHotAccumSec;
        bool coldTyreWarnedThisStint;
        bool coldTyreWarnedThisOutLap;
        CoachTip pendingPostLapTip;
        double pendingPostLapQueuedAt = -100;
        double pendingPostLapTtl = 14.0;
        int raceLapsSinceSummary;

        public CoachTracker(ICoachSpeaker audioSpeaker)
        {
            speaker = audioSpeaker;
        }

        public void UpdateOptions(CoachRuntimeOptions options)
        {
            if (options == null) return;
            var prev = Interlocked.Exchange(ref currentOptions, options);
            bool wasActive = prev != null && prev.Enabled && prev.AllowAudioPlayback;
            bool nowActive = options.Enabled && options.AllowAudioPlayback;
            if (wasActive && !nowActive && speaker != null)
                speaker.CancelCoachOnly();
        }

        public CoachTip[] GetRecentTips()
        {
            lock (tipsLock) return recentTips.ToArray();
        }

        public void ClearRecentTips()
        {
            lock (tipsLock) recentTips.Clear();
            lastTipCategory = "";
            lastTipText = "";
        }

        public void Apply(Frame f)
        {
            if (f == null) return;
            var opts = Interlocked.CompareExchange(ref currentOptions, null, null) ?? new CoachRuntimeOptions();
            var state = new CoachState();

            if (!opts.Enabled)
            {
                state.Active = false;
                state.EffectiveModeLabel = "DESATIVADO";
                PopulateState(state);
                f.Coach = state;
                return;
            }

            int effectiveMode = CoachMode.ResolveEffective(opts.Mode, f.Session);
            string modeLabel = CoachMode.ShortLabel(effectiveMode);
            state.Active = true;
            state.EffectiveModeLabel = modeLabel;

            // Session change or training reset clears transient accumulators ONCE on transition.
            string sessKey = f.Connected ? (f.SessionKey ?? "") : "";
            if (f.TrainingReset || !string.Equals(sessKey, lastSessionKey, StringComparison.Ordinal))
            {
                bool hadActiveSession = lastSessionKey.Length > 0;
                ResetSessionState(sessKey, hadActiveSession || f.TrainingReset);
            }

            if (!f.Connected || !f.HasTelemetry || f.Stale || !f.InRealtime)
            {
                corner.Reset();
                lastSampleTime = double.NaN;
                PopulateState(state);
                f.Coach = state;
                return;
            }

            double now = Format.Finite(f.TelemetryElapsed) && f.TelemetryElapsed >= 0
                ? f.TelemetryElapsed
                : (Format.Finite(f.Elapsed) ? f.Elapsed : 0);

            double dt = Format.Finite(lastSampleTime) ? now - lastSampleTime : 0.008;
            if (dt < 0 || dt > 1.0)
            {
                corner.Reset();
                dt = 0.008;
            }
            dt = Format.Clamp(dt, 0.001, 0.12);
            lastSampleTime = now;

            // 1. ABSOLUTE BRAKING & SPOTTER PRIORITY GUARD:
            // Only guard against Braking Assist when Braking Assist audio is actually active!
            bool brakingAudioActive = f.Braking != null && f.Braking.ActiveOnTrack && f.Braking.AudioActive;
            bool brakingStageActive = brakingAudioActive
                && (f.Braking.Stage == BrakingStage.Prepare || f.Braking.Stage == BrakingStage.BrakeNow);
            if (brakingStageActive && speaker != null)
                speaker.CancelCoachOnly();

            bool spotterBusy = f.Spotter != null && f.Spotter.Active
                && (f.Spotter.IsCarAlongside || (now - f.Spotter.LastUrgentCallAt) <= 3.0);

            bool nearBrakingZone = brakingStageActive || spotterBusy
                || (brakingAudioActive && Format.Finite(f.Braking.TimeToBrakeSeconds) && f.Braking.TimeToBrakeSeconds <= BrakingGuardSeconds);

            var player = f.Drivers != null ? f.Drivers.FirstOrDefault(d => d.IsPlayer) : null;
            bool inPits = f.InPitLane || (player != null && (player.InPits || player.InGarage));
            int lapNum = f.LapNumber > 0 ? f.LapNumber : (player != null ? player.Laps : 0);
            // LMU mCountLapFlag: 0 = outlap/unscored, 1 = invalidated push lap, 2 = valid timed flying lap (-1 = unknown in tests)
            bool isOutLap = player != null && player.CountLapFlag == 0;
            bool isTimedLap = player == null || player.CountLapFlag >= 1 || (player.CountLapFlag < 0 && !inPits && lapNum >= 1);
            // Prefer 125 Hz dead-reckoned Braking distance when available (removes 17-43m Scoring lag!)
            double lapDist = (f.Braking != null && f.Braking.ActiveOnTrack && Format.Finite(f.Braking.LiveDistanceMeters))
                ? f.Braking.LiveDistanceMeters
                : (player != null && Format.Finite(player.LapDistance) ? player.LapDistance : double.NaN);

            // Detect pit exit / pit entry transitions
            if (inPits && !lastInPits)
            {
                if (corner.Active)
                {
                    var tips = FinalizeCorner(f, effectiveMode, opts, now);
                    if (tips != null && tips.Count > 0 && effectiveMode == CoachMode.Qualifying && wasOnFlyingQualyLap)
                        qualyLapFindings.Add(tips[0]);
                }
                if (effectiveMode == CoachMode.Qualifying && qualyLapFindings.Count > 0)
                {
                    QueueBestQualyTip(now, "Na última volta: ");
                }
                corner.Reset();
                wasOnFlyingQualyLap = false;
                wasOnTimedLap = false;
                qualyLapCornersCount = 0;
                lapCornersCount = 0;
                currentLapSummaries.Clear();
                frontLocksStint = 0;
                rearLocksStint = 0;
                racePatternCounts.Clear();
                coldTyreWarnedThisStint = false;
                coldTyreWarnedThisOutLap = false;
                frontHotAccumSec = 0;
                rearHotAccumSec = 0;
            }
            else if (!inPits && lastInPits)
            {
                coldTyreWarnedThisStint = false;
                coldTyreWarnedThisOutLap = false;
                frontHotAccumSec = 0;
                rearHotAccumSec = 0;
            }
            lastInPits = inPits;

            // Detect Start/Finish line crossing (lap increment)
            if (lastLapNumber >= 0 && lapNum > lastLapNumber && !inPits)
            {
                if (corner.Active && (corner.ReleasedBrake || corner.InExitPhase))
                {
                    var lastCornerTips = FinalizeCorner(f, effectiveMode, opts, now);
                    if (lastCornerTips != null && lastCornerTips.Count > 0 && effectiveMode == CoachMode.Qualifying && wasOnFlyingQualyLap)
                        qualyLapFindings.Add(lastCornerTips[0]);
                }
                OnLapCrossed(effectiveMode, opts, now);
            }
            lastLapNumber = lapNum;

            // Deliver any deferred tip (Qualy post-lap summary OR briefly delayed Practice/Race tip on tight corners)
            if (pendingPostLapTip != null)
            {
                if (now - pendingPostLapQueuedAt > pendingPostLapTtl)
                {
                    pendingPostLapTip = null;
                }
                else
                {
                    bool debriefGapOk = pendingPostLapTip.PatternKey != "LAP_DEBRIEF" || (now - lastSpokenAt >= 4.5);
                    if (debriefGapOk && CanSpeakNow(f, opts, nearBrakingZone, inPits))
                    {
                        DeliverTip(pendingPostLapTip, opts, now, modeLabel, lapNum);
                        pendingPostLapTip = null;
                    }
                }
            }

            if (inPits)
            {
                PopulateState(state);
                f.Coach = state;
                return;
            }

            if (isTimedLap)
            {
                wasOnTimedLap = true;
                if (effectiveMode == CoachMode.Qualifying)
                    wasOnFlyingQualyLap = true;
            }

            // 2. TYRE TEMPERATURE MONITORING (Cold out-lap / Overheating stint)
            if (opts.TopicTyres)
            {
                CheckTyres(f, effectiveMode, opts, now, dt, nearBrakingZone, isOutLap, lapDist, lapNum, modeLabel);
            }

            // 3. CORNER SEGMENTATION & EVALUATION (125 Hz, steering-range normalized in degrees!)
            double halfRangeDeg = (Format.Finite(f.SteeringRange) && f.SteeringRange >= 120.0 ? f.SteeringRange : 450.0) * 0.5;
            double absSteerDeg = Format.Finite(f.Steering) ? Math.Abs(f.Steering) * halfRangeDeg : 0;
            bool cornerTrigger = f.Speed >= 55.0 && (f.Brake >= 0.18 || absSteerDeg >= 45.0);

            if (!corner.Active)
            {
                if (cornerTrigger)
                {
                    StartCorner(f, now, lapDist);
                }
            }
            else
            {
                UpdateCorner(f, now, dt, absSteerDeg, lapDist);

                bool onExitStraight = f.Throttle >= 0.55 && f.Brake < BrakeReleasedThreshold && absSteerDeg < 38.0;
                if (onExitStraight) corner.StraightAfterCornerSec += dt;
                else corner.StraightAfterCornerSec = 0;

                double cornerElapsed = now - corner.StartTime;
                bool cornerFinished = (cornerElapsed >= 0.65 && corner.StraightAfterCornerSec >= 0.22)
                    || (cornerElapsed >= 1.2 && f.Throttle >= 0.78 && f.Brake < BrakeReleasedThreshold && absSteerDeg < 30.0)
                    || (cornerElapsed >= 12.0);

                if (cornerFinished)
                {
                    var tips = FinalizeCorner(f, effectiveMode, opts, now);
                    if (tips != null && tips.Count > 0)
                    {
                        HandleCornerTips(tips, f, effectiveMode, opts, now, nearBrakingZone, isOutLap, lapNum, modeLabel);
                    }
                }
            }

            PopulateState(state);
            f.Coach = state;
        }

        void ResetSessionState(string newSessionKey, bool cancelAudio)
        {
            lastSessionKey = newSessionKey;
            corner.Reset();
            qualyLapFindings.Clear();
            currentLapSummaries.Clear();
            patternLastSpoken.Clear();
            racePatternCounts.Clear();
            lastSampleTime = double.NaN;
            lastLapNumber = -1;
            lastInPits = true;
            wasOnFlyingQualyLap = false;
            wasOnTimedLap = false;
            qualyLapCornersCount = 0;
            lapCornersCount = 0;
            raceLapsSincePostSummary = 0;
            frontLocksStint = 0;
            rearLocksStint = 0;
            cornersAnalyzedSession = 0;
            tipsSpokenSession = 0;
            lastSpokenAt = -100;
            lastHotTyreAt = -100;
            frontHotAccumSec = 0;
            rearHotAccumSec = 0;
            coldTyreWarnedThisStint = false;
            coldTyreWarnedThisOutLap = false;
            pendingPostLapTip = null;
            raceLapsSinceSummary = 0;
            if (cancelAudio && speaker != null) speaker.CancelCoachOnly();
        }

        static double ReadLiveDelta(Frame f)
        {
            if (f == null) return double.NaN;
            if (Format.Finite(f.DeltaBest)) return f.DeltaBest;
            if (f.Delta != null && f.Delta.Values != null && f.Delta.Values.Length > 0 && Format.Finite(f.Delta.Values[0]))
                return f.Delta.Values[0];
            return double.NaN;
        }

        void StartCorner(Frame f, double now, double lapDist)
        {
            corner.Reset();
            corner.Active = true;
            corner.StartTime = now;
            corner.LastTime = now;
            corner.EntrySpeedKmh = f.Speed;
            corner.MinSpeedKmh = f.Speed;
            corner.EntryDeltaSec = ReadLiveDelta(f);
            corner.StartLapNumber = lastLapNumber;
            if (f.Braking != null && f.Braking.HasReference && f.Braking.ZoneIndex >= 0)
                corner.BrakingZoneNum = f.Braking.ZoneIndex + 1;
            if (f.Brake >= 0.15 && Format.Finite(lapDist))
            {
                corner.BrakeStartDist = lapDist;
                if (f.Braking != null && f.Braking.HasReference && Format.Finite(f.Braking.BrakePointMeters))
                    corner.RefBrakeMeters = f.Braking.BrakePointMeters;
            }
        }

        void UpdateCorner(Frame f, double now, double dt, double absSteerDeg, double lapDist)
        {
            corner.LastTime = now;
            if (f.Speed > 1 && f.Speed < corner.MinSpeedKmh) corner.MinSpeedKmh = f.Speed;
            if (absSteerDeg > corner.PeakAbsSteerDeg) corner.PeakAbsSteerDeg = absSteerDeg;

            if (!Format.Finite(corner.BrakeStartDist) && f.Brake >= 0.20 && Format.Finite(lapDist))
            {
                corner.BrakeStartDist = lapDist;
                if (f.Braking != null && f.Braking.HasReference && Format.Finite(f.Braking.BrakePointMeters))
                    corner.RefBrakeMeters = f.Braking.BrakePointMeters;
            }

            // Braking metrics
            if (f.Brake >= 0.10)
            {
                corner.BrakeDurationSec += dt;
                if (f.Brake > corner.PeakBrake) corner.PeakBrake = f.Brake;
                if (f.Brake >= 0.50)
                {
                    corner.SeenHighBrake = true;
                    // Reset drop timer on brake modulation back >= 50% so double-braking doesn't hide an abrupt final release!
                    if (!corner.ReleasedBrake) corner.HighBrakeDropStart = double.NaN;
                }

                if (absSteerDeg >= 44.0)
                {
                    if (f.Brake > corner.MaxBrakeWhileHardSteer) corner.MaxBrakeWhileHardSteer = f.Brake;
                    if (f.Brake >= 0.62) corner.HeavySteerBrakeSec += dt;
                }

                if (f.AbsActive && f.Brake >= 0.30 && f.Speed >= 45.0)
                    corner.AbsDurationSec += dt;

                // Per-axle lockup (Hypercar, LMP2, GTE without ABS — catches both peak & trail-braking lockups down to 12% brake)
                if (!f.AbsActive && f.Brake >= 0.12 && f.Speed >= 40.0)
                {
                    if (f.FrontBrakeLock > corner.FrontLockPeak) corner.FrontLockPeak = f.FrontBrakeLock;
                    if (f.RearBrakeLock > corner.RearLockPeak) corner.RearLockPeak = f.RearBrakeLock;

                    if (f.FrontBrakeLock >= 0.14)
                    {
                        corner.FrontLockSec += dt;
                        if (f.FrontLockOnKerb) corner.FrontLockKerbSec += dt;
                        if (!Format.Finite(corner.FrontLockOnsetBrake))
                        {
                            corner.FrontLockOnsetBrake = f.Brake;
                            if (absSteerDeg >= 46.0) corner.LockWhileHardSteer = true;
                        }
                    }
                    if (f.RearBrakeLock >= 0.14)
                    {
                        corner.RearLockSec += dt;
                        if (!Format.Finite(corner.RearLockOnsetBrake))
                        {
                            corner.RearLockOnsetBrake = f.Brake;
                            if (absSteerDeg >= 46.0) corner.LockWhileHardSteer = true;
                        }
                    }
                }
            }

            // Track brake release speed & speed-at-release for trail-braking quality
            if (corner.SeenHighBrake && !corner.ReleasedBrake)
            {
                if (f.Brake < 0.50 && !Format.Finite(corner.HighBrakeDropStart))
                    corner.HighBrakeDropStart = now;

                if (f.Brake < BrakeReleasedThreshold)
                {
                    corner.ReleasedBrake = true;
                    corner.SteerAtBrakeReleaseDeg = absSteerDeg;
                    corner.SpeedAtBrakeRelease = f.Speed;
                    if (Format.Finite(corner.HighBrakeDropStart))
                        corner.BrakeReleaseDuration = Math.Max(0, now - corner.HighBrakeDropStart);
                }
            }

            // Mid-corner dead-pedal coasting: track contiguous off-pedal duration AND exclude frames at peak cornering lateral G
            // where the tyre is already saturated rotating the car and accelerating early would cause understeer/spin.
            bool offPedals = !corner.InExitPhase && f.Brake < BrakeReleasedThreshold && f.Throttle < 0.06 && f.Speed >= 40.0
                && (corner.ReleasedBrake || absSteerDeg >= 26.0);
            if (offPedals)
            {
                corner.CoastDurationSec += dt;
                corner.CurrentContiguousCoastSec += dt;
                if (corner.CurrentContiguousCoastSec > corner.MaxContiguousCoastSec)
                    corner.MaxContiguousCoastSec = corner.CurrentContiguousCoastSec;
                bool peakLatGrip = Format.Finite(f.AccelX) && Math.Abs(f.AccelX) >= 9.0;
                if (!peakLatGrip) corner.LowLatCoastSec += dt;
            }
            else
            {
                corner.CurrentContiguousCoastSec = 0;
            }

            // Corner exit traction phase: require sustained throttle (>= 0.35 for 0.15s or >= 0.55) so brief chicane dabs don't latch early
            if ((corner.ReleasedBrake || corner.PeakAbsSteerDeg >= 40.0) && f.Brake < BrakeReleasedThreshold)
            {
                if (f.Throttle >= 0.55) corner.InExitPhase = true;
                else if (f.Throttle >= 0.35)
                {
                    corner.ExitThrottleHoldSec += dt;
                    if (corner.ExitThrottleHoldSec >= 0.15) corner.InExitPhase = true;
                }
                else
                {
                    corner.ExitThrottleHoldSec = 0;
                }
            }

            if (corner.InExitPhase && f.Brake < BrakeReleasedThreshold)
            {
                if (f.RearWheelspin >= 0.26 && f.Throttle >= 0.35 && f.Speed >= 35.0)
                    corner.ExitWheelspinSec += dt;
                if (f.TcActive && f.Throttle >= 0.35 && f.Speed >= 35.0)
                    corner.ExitTcSec += dt;

                if (f.Throttle >= 0.68)
                {
                    if (corner.ThrottleDipped)
                    {
                        corner.ThrottleHesitations++;
                        corner.ThrottleDipped = false;
                    }
                    corner.ThrottleWasHigh = true;
                }
                else if (corner.ThrottleWasHigh && f.Throttle <= 0.32)
                {
                    corner.ThrottleDipped = true;
                }
            }
        }

        List<CoachTip> FinalizeCorner(Frame f, int effectiveMode, CoachRuntimeOptions opts, double now)
        {
            bool hadRealCorner = (corner.PeakBrake >= 0.22 && (corner.EntrySpeedKmh - corner.MinSpeedKmh) >= 22.0)
                || (corner.PeakAbsSteerDeg >= 46.0 && (corner.EntrySpeedKmh - corner.MinSpeedKmh) >= 18.0)
                || corner.FrontLockSec >= 0.06
                || corner.RearLockSec >= 0.06
                || corner.ExitWheelspinSec >= 0.32;

            if (!hadRealCorner)
            {
                corner.Reset();
                return null;
            }

            cornersAnalyzedSession++;
            lapCornersCount++;
            if (effectiveMode == CoachMode.Qualifying) qualyLapCornersCount++;

            var candidates = new List<CoachTip>(6);

            // --- 1. WHEEL LOCKUP & PER-AXLE BRAKE BIAS (Priority 90-95: ALWAYS beats coasting/trail!) ---
            if (opts.TopicLockupAndBias)
            {
                bool frontLocked = corner.FrontLockSec >= 0.06 && corner.FrontLockPeak >= 0.16;
                bool rearLocked = corner.RearLockSec >= 0.06 && corner.RearLockPeak >= 0.16;

                if (frontLocked || rearLocked)
                {
                    bool frontDominant = frontLocked && (!rearLocked || corner.FrontLockSec >= corner.RearLockSec * 0.9);
                    if (frontDominant)
                    {
                        int onsetPct = RoundTo5(Format.Finite(corner.FrontLockOnsetBrake) ? corner.FrontLockOnsetBrake * 100.0 : corner.PeakBrake * 100.0, 25, 100);
                        int targetPct = RoundTo5(onsetPct - 10, 15, Math.Min(85, Math.Max(15, onsetPct - 5)));
                        bool kerbLock = corner.FrontLockKerbSec >= corner.FrontLockSec * 0.45 && onsetPct <= 75;
                        double lockBonus = Math.Min(10.0, corner.FrontLockSec * 12.0);

                        if (kerbLock)
                        {
                            candidates.Add(new CoachTip
                            {
                                Category = "TRAVAMENTO",
                                PatternKey = "LOCK_KERB",
                                Message = "Travou uma roda em cima da zebra ou ondulação. Alivie o freio ao passar pela zebra.",
                                Priority = 91,
                                Score = 91 + lockBonus,
                                CreatedAt = now
                            });
                        }
                        else if (corner.LockWhileHardSteer && corner.HeavySteerBrakeSec >= 0.12)
                        {
                            candidates.Add(new CoachTip
                            {
                                Category = "TRAVAMENTO",
                                PatternKey = "LOCK_STEER",
                                Message = "Travou a dianteira com o volante virado em " + onsetPct + " por cento. Alivie o freio antes de esterçar.",
                                Priority = 92,
                                Score = 92 + lockBonus,
                                CreatedAt = now
                            });
                        }
                        else if (frontLocksStint >= 1)
                        {
                            candidates.Add(new CoachTip
                            {
                                Category = "BRAKE BIAS",
                                PatternKey = "LOCK_FRONT_BIAS",
                                Message = "Dianteira travou de novo em " + onsetPct + " por cento. Recue o balanço de freio um clique para trás.",
                                Priority = 95,
                                Score = 95 + lockBonus,
                                CreatedAt = now
                            });
                        }
                        else if (onsetPct < 55 && corner.PeakBrake >= 0.70)
                        {
                            candidates.Add(new CoachTip
                            {
                                Category = "TRAVAMENTO",
                                PatternKey = "LOCK_FRONT",
                                Message = "Travou a dianteira no alívio do freio em " + onsetPct + " por cento. Continue reduzindo a pressão conforme a velocidade cai.",
                                Priority = 90,
                                Score = 90 + lockBonus,
                                CreatedAt = now
                            });
                        }
                        else
                        {
                            candidates.Add(new CoachTip
                            {
                                Category = "TRAVAMENTO",
                                PatternKey = "LOCK_FRONT",
                                Message = "Travou a dianteira em " + onsetPct + " por cento de freio. Tente limitar perto de " + targetPct + " por cento.",
                                Priority = 90,
                                Score = 90 + lockBonus,
                                CreatedAt = now
                            });
                        }
                    }
                    else
                    {
                        int onsetPct = RoundTo5(Format.Finite(corner.RearLockOnsetBrake) ? corner.RearLockOnsetBrake * 100.0 : corner.PeakBrake * 100.0, 25, 100);
                        double lockBonus = Math.Min(10.0, corner.RearLockSec * 12.0);
                        if (rearLocksStint >= 1)
                        {
                            candidates.Add(new CoachTip
                            {
                                Category = "BRAKE BIAS",
                                PatternKey = "LOCK_REAR_BIAS",
                                Message = "Traseira travou de novo na frenagem. Jogue o balanço de freio um clique para frente.",
                                Priority = 95,
                                Score = 95 + lockBonus,
                                CreatedAt = now
                            });
                        }
                        else
                        {
                            candidates.Add(new CoachTip
                            {
                                Category = "TRAVAMENTO",
                                PatternKey = "LOCK_REAR",
                                Message = "Traseira travou em " + onsetPct + " por cento de freio. Suavize a pressão inicial ou jogue o balanço para frente.",
                                Priority = 90,
                                Score = 90 + lockBonus,
                                CreatedAt = now
                            });
                        }
                    }
                }
            }

            // --- 2. TRAIL BRAKING, EXCESSIVE GT3 ABS & BRAKING POINT REFERENCE (Priority 70-82, bounded Score!) ---
            if (opts.TopicTrailAbsAndPoint)
            {
                // 2a. Heavy brake while steering hard
                if (corner.HeavySteerBrakeSec >= 0.16 && corner.MaxBrakeWhileHardSteer >= 0.65)
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "TRAIL BRAKING",
                        PatternKey = "TRAIL_OVERLOAD",
                        Message = "Freio forte demais já esterçando. Alivie o pedal ao virar o volante para não fritar a dianteira.",
                        Priority = 82,
                        Score = 80 + Math.Min(6.0, corner.HeavySteerBrakeSec * 10.0),
                        CreatedAt = now
                    });
                }

                // 2b. Abrupt brake drop before/at turn-in (missing trail braking)
                if (corner.PeakBrake >= 0.55
                    && (corner.EntrySpeedKmh - corner.MinSpeedKmh) >= 35.0
                    && Format.Finite(corner.BrakeReleaseDuration) && corner.BrakeReleaseDuration <= 0.42
                    && (!Format.Finite(corner.SteerAtBrakeReleaseDeg) || corner.SteerAtBrakeReleaseDeg <= 72.0)
                    && corner.CoastDurationSec >= 0.30)
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "TRAIL BRAKING",
                        PatternKey = "TRAIL_DROP",
                        Message = "Soltou o freio rápido demais antes da curva. Tente aliviar o pedal aos poucos até o ápice.",
                        Priority = 78,
                        Score = 78 + Math.Min(5.0, corner.CoastDurationSec * 4.0),
                        CreatedAt = now
                    });
                }
                // 2b2. Ended trail braking way too early before the apex (only when release wasn't already a smooth 0.75s+ trail)
                else if (corner.PeakBrake >= 0.50
                    && (corner.EntrySpeedKmh - corner.MinSpeedKmh) >= 40.0
                    && (!Format.Finite(corner.BrakeReleaseDuration) || corner.BrakeReleaseDuration < 0.75)
                    && Format.Finite(corner.SpeedAtBrakeRelease) && (corner.SpeedAtBrakeRelease - corner.MinSpeedKmh) >= 14.0
                    && corner.LowLatCoastSec >= 0.85)
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "TRAIL BRAKING",
                        PatternKey = "TRAIL_SHORT",
                        Message = "Faltou estender o trail braking até o ápice. Leve um fiozinho de freio na entrada para a frente apontar.",
                        Priority = 77,
                        Score = 76 + Math.Min(5.0, corner.LowLatCoastSec * 3.0),
                        CreatedAt = now
                    });
                }

                // 2c. Excessive ABS intervention (LMGT3)
                double absRatio = corner.BrakeDurationSec > 0.35 ? corner.AbsDurationSec / corner.BrakeDurationSec : 0;
                if (corner.AbsDurationSec >= 0.80 && absRatio >= 0.58)
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "ABS",
                        PatternKey = "ABS_HIGH",
                        Message = "ABS atuando demais nessa freada. Tente dosar perto de oitenta e cinco por cento.",
                        Priority = 74,
                        Score = 72 + Math.Min(5.0, corner.AbsDurationSec * 3.0),
                        CreatedAt = now
                    });
                }

                // 2d. Braking point vs saved reference
                if (Format.Finite(corner.BrakeStartDist) && Format.Finite(corner.RefBrakeMeters) && f.TrackLength >= 500)
                {
                    double delta = SignedTrackDelta(corner.BrakeStartDist, corner.RefBrakeMeters, f.TrackLength);
                    if (Math.Abs(delta) <= 60.0)
                    {
                        if (delta <= -18.0 && corner.FrontLockSec < 0.08 && corner.RearLockSec < 0.08)
                        {
                            int meters = RoundTo5(Math.Abs(delta), 15, 55);
                            candidates.Add(new CoachTip
                            {
                                Category = "PONTO DE FREIO",
                                PatternKey = "BRAKE_EARLY",
                                Message = "Freou " + meters + " metros antes da referência. Dá para atrasar um pouco a freada.",
                                Priority = 70,
                                Score = 68 + Math.Min(6.0, Math.Abs(delta) * 0.12),
                                CreatedAt = now
                            });
                        }
                        else if (delta >= 15.0 && (corner.FrontLockSec >= 0.08 || corner.RearLockSec >= 0.08 || corner.CoastDurationSec >= 0.50))
                        {
                            int meters = RoundTo5(delta, 15, 55);
                            candidates.Add(new CoachTip
                            {
                                Category = "PONTO DE FREIO",
                                PatternKey = "BRAKE_LATE",
                                Message = "Freou " + meters + " metros depois da referência e comprometeu a curva. Tente antecipar o ponto.",
                                Priority = 76,
                                Score = 75 + Math.Min(6.0, delta * 0.12),
                                CreatedAt = now
                            });
                        }
                    }
                }
            }

            // --- 3. MID-CORNER DEAD-PEDAL COASTING & CORNER EXIT TRACTION ---
            if (opts.TopicExitAndCoast)
            {
                if (corner.ExitWheelspinSec >= 0.34)
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "TRAÇÃO",
                        PatternKey = "EXIT_SPIN",
                        Message = "Patinou a traseira na saída da curva. Seja mais progressivo no acelerador.",
                        Priority = 80,
                        Score = 79 + Math.Min(5.0, corner.ExitWheelspinSec * 5.0),
                        CreatedAt = now
                    });
                }
                else if (corner.ExitTcSec >= 0.65)
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "TRAÇÃO",
                        PatternKey = "EXIT_TC",
                        Message = "Controle de tração segurando a saída. Alinhe o volante antes de acelerar fundo.",
                        Priority = 72,
                        Score = 70 + Math.Min(5.0, corner.ExitTcSec * 3.0),
                        CreatedAt = now
                    });
                }
                else if (corner.ThrottleHesitations >= 2)
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "TRAÇÃO",
                        PatternKey = "EXIT_HESITATE",
                        Message = "Acelerador vacilando na saída. Espere o carro apontar para acelerar de uma vez.",
                        Priority = 68,
                        Score = 66,
                        CreatedAt = now
                    });
                }

                // Only flag genuine long low-lateral-G dead-pedal coasting (>= 1.50s contiguous off-pedal, not apex rotation at grip limit!)
                if (corner.MaxContiguousCoastSec >= 1.50 && corner.LowLatCoastSec >= 1.10
                    && (corner.PeakBrake >= 0.25 || corner.EntrySpeedKmh - corner.MinSpeedKmh >= 30.0))
                {
                    candidates.Add(new CoachTip
                    {
                        Category = "COASTING",
                        PatternKey = "MID_COAST",
                        Message = "Muito tempo sem pedal no meio da curva. Tente atrasar um pouco a freada ou retomar o acelerador antes.",
                        Priority = 69,
                        Score = 67 + Math.Min(5.0, corner.LowLatCoastSec * 2.0),
                        CreatedAt = now
                    });
                }
            }

            if (candidates.Count > 0) candidates.Sort(CompareTipsDescending);

            // Capture per-corner summary for the post-lap main-straight spoken debrief (Practice, Qualy & Race)
            if (wasOnTimedLap && currentLapSummaries.Count < 32)
            {
                var pDrv = f.Drivers != null ? f.Drivers.FirstOrDefault(x => x.IsPlayer) : null;
                int curLapNow = f.LapNumber > 0 ? f.LapNumber : (pDrv != null ? pDrv.Laps : 0);
                // Only compute exitDelta - entryDelta on the SAME lap (never across an S/F delta reset!)
                bool sameLap = corner.StartLapNumber < 0 || curLapNow == corner.StartLapNumber;
                double exitDelta = sameLap ? ReadLiveDelta(f) : double.NaN;
                double rawLoss = Format.Finite(corner.EntryDeltaSec) && Format.Finite(exitDelta) ? exitDelta - corner.EntryDeltaSec : double.NaN;
                double timeLost = Format.Finite(rawLoss) && rawLoss >= 0.0 && rawLoss <= 8.0 ? rawLoss : double.NaN;
                int cNum = corner.BrakingZoneNum > 0 ? corner.BrakingZoneNum : lapCornersCount;
                var topCand = candidates.Count > 0 ? candidates[0] : null;
                if ((Format.Finite(timeLost) && timeLost >= 0.15) || topCand != null)
                {
                    currentLapSummaries.Add(new LapCornerSummary
                    {
                        CornerNumber = Math.Max(1, cNum),
                        TimeLostSec = timeLost,
                        Score = topCand != null ? topCand.Score : 0.0,
                        ShortCause = CauseLabelForPattern(topCand != null ? topCand.PatternKey : ""),
                        TopTip = topCand
                    });
                }
            }

            corner.Reset();
            if (candidates.Count == 0) return null;
            return candidates;
        }

        static string CauseLabelForPattern(string patternKey)
        {
            switch (patternKey)
            {
                case "BRAKE_EARLY": return "freou cedo demais";
                case "BRAKE_LATE": return "passou do ponto de freada";
                case "LOCK_FRONT":
                case "LOCK_FRONT_BIAS":
                case "LOCK_KERB": return "travou a dianteira na entrada";
                case "LOCK_REAR":
                case "LOCK_REAR_BIAS": return "travou a traseira na entrada";
                case "LOCK_STEER": return "freou forte com o volante esterçado";
                case "TRAIL_DROP":
                case "TRAIL_SHORT": return "soltou o freio rápido demais";
                case "TRAIL_OVERLOAD": return "sobrecarregou a dianteira na curva";
                case "ABS_HIGH": return "entrou forte demais no ABS";
                case "MID_COAST": return "ficou sem pedal no meio da curva";
                case "EXIT_SPIN":
                case "EXIT_TC": return "patinou na saída";
                case "EXIT_HESITATE": return "vacilou no acelerador na saída";
                default: return "perdeu velocidade na passagem";
            }
        }

        static string FormatTenthsPt(double seconds)
        {
            int tenths = (int)Math.Round(Format.Clamp(seconds, 0.1, 2.5) * 10.0);
            if (tenths <= 1) return "1 décimo";
            if (tenths < 10) return tenths.ToString(CultureInfo.InvariantCulture) + " décimos";
            if (tenths == 10) return "1 segundo";
            if (tenths < 20)
            {
                int rem = tenths - 10;
                return "1 segundo e " + rem.ToString(CultureInfo.InvariantCulture) + (rem == 1 ? " décimo" : " décimos");
            }
            return "2 segundos";
        }

        void HandleCornerTips(List<CoachTip> tips, Frame f, int effectiveMode, CoachRuntimeOptions opts, double now, bool nearBrakingZone, bool isOutLap, int lapNum, string modeLabel)
        {
            if (tips == null || tips.Count == 0) return;

            if (effectiveMode == CoachMode.Qualifying)
            {
                // QUALY: 100% silent on flying laps — record #1 tip for post-lap summary only!
                if (!isOutLap)
                {
                    var top = tips[0];
                    RecordPhysicalLockCount(top);
                    qualyLapFindings.Add(top);
                }
                return;
            }

            if (effectiveMode == CoachMode.Race)
            {
                // CORRIDA: quiet engineer — only speak on repeated patterns (2+ times)!
                var top = tips[0];
                RecordPhysicalLockCount(top);
                string basePattern = NormalizeRacePattern(top.PatternKey);
                int count;
                racePatternCounts.TryGetValue(basePattern, out count);
                count++;
                racePatternCounts[basePattern] = count;

                if (count < 2) return;
                if (now - lastSpokenAt < 32.0) return;
                if (!PatternCooldownElapsed(basePattern, now, 55.0)) return;

                patternLastSpoken[basePattern] = now;
                racePatternCounts[basePattern] = 0;
                if (CanSpeakNow(f, opts, nearBrakingZone, false))
                    DeliverTip(top, opts, now, modeLabel, lapNum);
                else
                    QueueDeferredTip(top, now, 5.0);
                return;
            }

            // TREINO: pick the highest-priority eligible tip whose pattern cooldown has elapsed
            // (so a cooled-down secondary tip never blocks a fresh Lockup tip!).
            double globalCooldown = 6.5;
            if (now - lastSpokenAt < globalCooldown)
            {
                RecordPhysicalLockCount(tips[0]);
                return;
            }

            CoachTip chosen = null;
            for (int i = 0; i < tips.Count; i++)
            {
                var cand = tips[i];
                double patternCooldown = cand.PatternKey.EndsWith("_BIAS", StringComparison.Ordinal) ? 10.0 : 18.0;
                if (PatternCooldownElapsed(cand.PatternKey, now, patternCooldown))
                {
                    chosen = cand;
                    break;
                }
            }
            if (chosen == null) return;

            RecordPhysicalLockCount(chosen);
            if (CanSpeakNow(f, opts, nearBrakingZone, false))
            {
                patternLastSpoken[chosen.PatternKey] = now;
                DeliverTip(chosen, opts, now, modeLabel, lapNum);
            }
            else
            {
                patternLastSpoken[chosen.PatternKey] = now;
                QueueDeferredTip(chosen, now, 4.5);
            }
        }

        void RecordPhysicalLockCount(CoachTip tip)
        {
            if (tip == null) return;
            if (tip.PatternKey == "LOCK_FRONT" || tip.PatternKey == "LOCK_FRONT_BIAS" || tip.PatternKey == "LOCK_STEER")
                frontLocksStint++;
            else if (tip.PatternKey == "LOCK_REAR" || tip.PatternKey == "LOCK_REAR_BIAS")
                rearLocksStint++;
        }

        void QueueDeferredTip(CoachTip tip, double now, double ttlSec)
        {
            if (pendingPostLapTip != null && CompareTipsDescending(pendingPostLapTip, tip) <= 0)
                return;
            pendingPostLapTip = tip;
            pendingPostLapQueuedAt = now;
            pendingPostLapTtl = ttlSec;
        }

        void OnLapCrossed(int effectiveMode, CoachRuntimeOptions opts, double now)
        {
            if (effectiveMode == CoachMode.Qualifying)
            {
                if (wasOnFlyingQualyLap && (qualyLapFindings.Count > 0 || currentLapSummaries.Count > 0))
                {
                    QueueBestQualyTip(now, "Na volta anterior: ");
                }
                qualyLapFindings.Clear();
                currentLapSummaries.Clear();
                wasOnFlyingQualyLap = false;
                wasOnTimedLap = false;
                qualyLapCornersCount = 0;
                lapCornersCount = 0;
                coldTyreWarnedThisOutLap = false;
                return;
            }

            // Post-lap single-sentence main-straight debrief in Practice & Race (identifies the #1 corner where most time was lost!)
            if (wasOnTimedLap && currentLapSummaries.Count > 0)
            {
                bool eligible = effectiveMode == CoachMode.Practice;
                if (effectiveMode == CoachMode.Race)
                {
                    raceLapsSincePostSummary++;
                    if (raceLapsSincePostSummary >= 2)
                        eligible = true;
                }
                if (eligible)
                {
                    if (QueuePostLapLossSummary(effectiveMode, now) && effectiveMode == CoachMode.Race)
                        raceLapsSincePostSummary = 0;
                }
            }
            currentLapSummaries.Clear();
            wasOnTimedLap = false;
            lapCornersCount = 0;

            if (effectiveMode == CoachMode.Race)
            {
                raceLapsSinceSummary++;
                if (raceLapsSinceSummary >= 2)
                {
                    raceLapsSinceSummary = 0;
                    var keys = new List<string>(racePatternCounts.Keys);
                    foreach (string k in keys)
                    {
                        if (racePatternCounts[k] <= 1) racePatternCounts.Remove(k);
                    }
                }
            }
        }

        bool QueuePostLapLossSummary(int effectiveMode, double now)
        {
            LapCornerSummary worst = null;
            for (int i = 0; i < currentLapSummaries.Count; i++)
            {
                var s = currentLapSummaries[i];
                if (worst == null) { worst = s; continue; }
                bool sHasLoss = Format.Finite(s.TimeLostSec) && s.TimeLostSec >= 0.15;
                bool wHasLoss = Format.Finite(worst.TimeLostSec) && worst.TimeLostSec >= 0.15;
                if (sHasLoss && !wHasLoss) worst = s;
                else if (sHasLoss && wHasLoss && s.TimeLostSec > worst.TimeLostSec) worst = s;
                else if (!sHasLoss && !wHasLoss && s.Score > worst.Score) worst = s;
            }
            if (worst == null) return false;

            bool hasRealLoss = Format.Finite(worst.TimeLostSec) && worst.TimeLostSec >= (effectiveMode == CoachMode.Race ? 0.25 : 0.15);
            if (!hasRealLoss && effectiveMode == CoachMode.Race) return false;
            if (!hasRealLoss && (worst.TopTip == null || now - lastSpokenAt < 5.0)) return false;

            string msg = hasRealLoss
                ? "Curva " + worst.CornerNumber + ": perdeu " + FormatTenthsPt(worst.TimeLostSec) + ", " + worst.ShortCause + "."
                : "Na última volta, foco na curva " + worst.CornerNumber + ": " + worst.ShortCause + ".";

            var summaryTip = new CoachTip
            {
                Category = "RESUMO VOLTA",
                PatternKey = "LAP_DEBRIEF",
                Message = msg,
                Priority = 75,
                Score = hasRealLoss ? 75.0 + worst.TimeLostSec * 20.0 : 72.0,
                CreatedAt = now
            };
            pendingPostLapTip = summaryTip;
            pendingPostLapQueuedAt = now;
            pendingPostLapTtl = 11.0;
            return true;
        }

        void QueueBestQualyTip(double now, string prefix)
        {
            if (qualyLapFindings.Count > 0)
            {
                qualyLapFindings.Sort(CompareTipsDescending);
                var best = qualyLapFindings[0];
                qualyLapFindings.Clear();

                // Enrich Qualy post-lap tip with exact delta time lost if a matching corner lost >=0.15s
                string lossSuffix = "";
                LapCornerSummary worstDelta = null;
                for (int i = 0; i < currentLapSummaries.Count; i++)
                {
                    var s = currentLapSummaries[i];
                    if (Format.Finite(s.TimeLostSec) && s.TimeLostSec >= 0.15
                        && (worstDelta == null || s.TimeLostSec > worstDelta.TimeLostSec))
                        worstDelta = s;
                }
                if (worstDelta != null)
                    lossSuffix = " Curva " + worstDelta.CornerNumber + " perdeu " + FormatTenthsPt(worstDelta.TimeLostSec) + ".";

                pendingPostLapTip = new CoachTip
                {
                    Category = best.Category,
                    PatternKey = best.PatternKey,
                    Message = prefix + best.Message + lossSuffix,
                    Priority = best.Priority,
                    Score = best.Score,
                    CreatedAt = now
                };
                pendingPostLapQueuedAt = now;
                pendingPostLapTtl = 14.0;
                return;
            }

            // Pure speed/delta time loss in Qualy with no physical mistake detected
            QueuePostLapLossSummary(CoachMode.Practice, now);
        }

        void CheckTyres(Frame f, int effectiveMode, CoachRuntimeOptions opts, double now, double dt, bool nearBrakingZone, bool isOutLap, double lapDist, int lapNum, string modeLabel)
        {
            if (f.Tyres == null || f.Tyres.Length < 4) return;
            double fl = TyreTempC(f.Tyres[0]), fr = TyreTempC(f.Tyres[1]);
            double rl = TyreTempC(f.Tyres[2]), rr = TyreTempC(f.Tyres[3]);
            double optFront = ResolveOptimal(f.Tyres[0], f.Tyres[1]);
            double optRear = ResolveOptimal(f.Tyres[2], f.Tyres[3]);
            if (!Format.Finite(fl) || !Format.Finite(fr) || !Format.Finite(rl) || !Format.Finite(rr)) return;

            double avgFront = (fl + fr) * 0.5;
            double avgRear = (rl + rr) * 0.5;
            double avgAll = (avgFront + avgRear) * 0.5;
            double optAll = (optFront + optRear) * 0.5;

            bool isCold = avgAll > 12.0 && avgAll < optAll - 18.0;
            if (effectiveMode == CoachMode.Qualifying)
            {
                if (isOutLap && !coldTyreWarnedThisOutLap && isCold && f.TrackLength >= 500
                    && Format.Finite(lapDist) && lapDist >= f.TrackLength * 0.42 && lapDist <= f.TrackLength * 0.72)
                {
                    if (CanSpeakNow(f, opts, nearBrakingZone, false))
                    {
                        coldTyreWarnedThisOutLap = true;
                        DeliverTip(new CoachTip
                        {
                            Category = "PNEUS",
                            PatternKey = "TYRE_COLD",
                            Message = "Pneus ainda frios para abrir volta rápida. Aqueça bem nas próximas curvas.",
                            Priority = 65,
                            Score = 65,
                            CreatedAt = now
                        }, opts, now, modeLabel, lapNum);
                    }
                }
                return;
            }

            if (effectiveMode == CoachMode.Practice && !coldTyreWarnedThisStint && isCold && f.Speed >= 90.0)
            {
                if (CanSpeakNow(f, opts, nearBrakingZone, false) && now - lastSpokenAt >= 8.0)
                {
                    coldTyreWarnedThisStint = true;
                    DeliverTip(new CoachTip
                    {
                        Category = "PNEUS",
                        PatternKey = "TYRE_COLD",
                        Message = "Pneus ainda frios. Cuidado redobrado nas primeiras freadas.",
                        Priority = 65,
                        Score = 65,
                        CreatedAt = now
                    }, opts, now, modeLabel, lapNum);
                    return;
                }
            }

            bool frontHot = avgFront >= optFront + 16.0;
            bool rearHot = avgRear >= optRear + 16.0;
            if (frontHot) frontHotAccumSec += dt; else frontHotAccumSec = Math.Max(0, frontHotAccumSec - dt * 0.5);
            if (rearHot) rearHotAccumSec += dt; else rearHotAccumSec = Math.Max(0, rearHotAccumSec - dt * 0.5);

            double hotCooldown = effectiveMode == CoachMode.Race ? 65.0 : 45.0;
            if ((frontHotAccumSec >= 4.5 || rearHotAccumSec >= 4.5) && now - lastHotTyreAt >= hotCooldown && now - lastSpokenAt >= 12.0)
            {
                if (CanSpeakNow(f, opts, nearBrakingZone, false))
                {
                    lastHotTyreAt = now;
                    bool frontWorse = frontHotAccumSec >= rearHotAccumSec;
                    frontHotAccumSec = 0;
                    rearHotAccumSec = 0;
                    DeliverTip(new CoachTip
                    {
                        Category = "PNEUS",
                        PatternKey = frontWorse ? "TYRE_HOT_FRONT" : "TYRE_HOT_REAR",
                        Message = frontWorse
                            ? "Pneus dianteiros superaquecendo. Evite esterçar demais na entrada das curvas."
                            : "Pneus traseiros superaquecendo. Suavize o acelerador na saída das curvas.",
                        Priority = 85,
                        Score = 85,
                        CreatedAt = now
                    }, opts, now, modeLabel, lapNum);
                }
            }
        }

        static double TyreTempC(TyreReading t)
        {
            if (t == null) return double.NaN;
            if (Format.Finite(t.CarcassTemp) && t.CarcassTemp > -10 && t.CarcassTemp < 220) return t.CarcassTemp;
            return t.Temperature;
        }

        static double ResolveOptimal(TyreReading a, TyreReading b)
        {
            double oa = a != null && Format.Finite(a.Optimal) && a.Optimal >= 25 && a.Optimal <= 135 ? a.Optimal : double.NaN;
            double ob = b != null && Format.Finite(b.Optimal) && b.Optimal >= 25 && b.Optimal <= 135 ? b.Optimal : double.NaN;
            if (Format.Finite(oa) && Format.Finite(ob)) return (oa + ob) * 0.5;
            if (Format.Finite(oa)) return oa;
            if (Format.Finite(ob)) return ob;
            return 85.0;
        }

        bool CanSpeakNow(Frame f, CoachRuntimeOptions opts, bool nearBrakingZone, bool inPits)
        {
            if (!opts.AllowAudioPlayback) return false;
            if (nearBrakingZone) return false;
            if (!inPits && f.Brake >= 0.18) return false;
            if (speaker != null && speaker.IsSpeaking) return false;
            return true;
        }

        void DeliverTip(CoachTip tip, CoachRuntimeOptions opts, double now, string modeLabel, int lapNum)
        {
            if (!opts.AllowAudioPlayback) return;
            lastSpokenAt = now;
            tipsSpokenSession++;
            lastTipCategory = tip.Category;
            lastTipText = tip.Message;
            tip.ModeLabel = modeLabel;
            tip.CreatedAtUtcTicks = DateTime.UtcNow.Ticks;
            tip.TimeLabel = lapNum > 0 ? "V" + lapNum.ToString(CultureInfo.InvariantCulture) : DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

            lock (tipsLock)
            {
                recentTips.Insert(0, tip);
                while (recentTips.Count > MaxRecentTips)
                    recentTips.RemoveAt(recentTips.Count - 1);
            }

            if (speaker != null)
                speaker.Speak(tip.Message, opts.VolumePercent, tip.Priority);
        }

        bool PatternCooldownElapsed(string key, double now, double cooldownSec)
        {
            double prev;
            if (!patternLastSpoken.TryGetValue(key, out prev)) return true;
            return (now - prev) >= cooldownSec;
        }

        static string NormalizeRacePattern(string key)
        {
            if (key == "LOCK_FRONT" || key == "LOCK_FRONT_BIAS" || key == "LOCK_STEER") return "LOCK_FRONT";
            if (key == "LOCK_REAR" || key == "LOCK_REAR_BIAS") return "LOCK_REAR";
            return key;
        }

        static int CompareTipsDescending(CoachTip a, CoachTip b)
        {
            if (a == null && b == null) return 0;
            if (a == null) return 1;
            if (b == null) return -1;
            int p = b.Priority.CompareTo(a.Priority);
            if (p != 0) return p;
            return b.Score.CompareTo(a.Score);
        }

        static int RoundTo5(double value, int min, int max)
        {
            int rounded = (int)(Math.Round(value / 5.0) * 5.0);
            if (rounded < min) return min;
            if (rounded > max) return max;
            return rounded;
        }

        static double SignedTrackDelta(double actualMeters, double refMeters, double trackLen)
        {
            double d = actualMeters - refMeters;
            if (trackLen > 100)
            {
                while (d > trackLen * 0.5) d -= trackLen;
                while (d < -trackLen * 0.5) d += trackLen;
            }
            return d;
        }

        void PopulateState(CoachState state)
        {
            state.LastTipCategory = lastTipCategory;
            state.LastTipText = lastTipText;
            state.TipsSpokenSession = tipsSpokenSession;
            state.FrontLocksStint = frontLocksStint;
            state.RearLocksStint = rearLocksStint;
            state.CornersAnalyzedSession = cornersAnalyzedSession;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Arthur.LmuOverlay
{
    public enum SpotterSide
    {
        Clear = 0,
        Left = 1,
        Right = 2,
        ThreeWide = 3
    }

    public sealed class SpotterRuntimeOptions
    {
        public bool Enabled = true;
        public int VolumePercent = 85;
        public bool AllowAudioPlayback = true;
        public bool LateralSpotter = true;
        public bool AccidentsAndFlags = true;
        public bool BlueFlagMulticlass = true;
        public bool TrackLimitsAndDamage = true;
    }

    public sealed class SpotterState
    {
        public bool Active;
        public SpotterSide Side = SpotterSide.Clear;
        public bool IsCarAlongside { get { return Side != SpotterSide.Clear; } }
        public bool YellowActive;
        public bool BlueFlagActive;
        public string LastCallCategory = "";
        public string LastCallText = "";
        public int CallsSpokenSession;
        public double LastUrgentCallAt = -100;

        public SpotterState Copy()
        {
            return (SpotterState)MemberwiseClone();
        }
    }

    public sealed class SpotterTracker
    {
        const int MaxRecentCalls = 8;

        // Battle-tested WEC/LMU car dimensions (Hypercar / LMP2 / LMGT3 ~4.5-5.0m x 2.0m)
        const double CarOverlapLengthMeters = 4.9;
        const double CarClearLengthMeters = 5.9;
        const double MinLateralMeters = 1.25;
        const double MaxLateralMeters = 4.65;
        const double MaxClearLateralMeters = 5.35;
        const double MaxVerticalDeltaMeters = 3.2;
        const double MaxClosingSpeedKmh = 115.0;

        readonly ICoachSpeaker speaker;
        readonly object logLock = new object();
        readonly List<CoachTip> recentCalls = new List<CoachTip>(MaxRecentCalls + 2);
        SpotterRuntimeOptions currentOptions = new SpotterRuntimeOptions();

        string lastSessionKey = "";
        double lastSampleTime = double.NaN;
        double greenFlagSince = double.NaN;
        bool wasGreenRacePhase;

        // Lateral spotter state machine with hysteresis
        SpotterSide announcedSide = SpotterSide.Clear;
        SpotterSide rawCandidateSide = SpotterSide.Clear;
        double rawCandidateDuration;
        double sideEnteredAt = -100;
        double lastStillThereAt = -100;
        double lastClearAt = -100;
        bool hadLeftPrevTick;
        bool hadRightPrevTick;

        // Yellow / accident tracking
        readonly bool[] sectorWasYellow = new bool[3];
        readonly double[] sectorLastAnnounced = { -100, -100, -100 };
        bool fcyWasActive;
        double yellowActiveSince = double.NaN;
        double lastAccidentAheadAt = -100;
        double lastAccidentBehindAt = -100;
        double lastGreenCallAt = -100;
        readonly Dictionary<int, double> carMaxSpeedSeen = new Dictionary<int, double>();

        // Blue flag / multiclass
        double blueApproachAccumSec;
        double lastBlueFlagAt = -100;

        // Track limits & damage
        int lastTrackLimitsSteps = -1;
        bool lastLapInvalid;
        double lapInvalidSince = double.NaN;
        bool lapInvalidAnnounced;
        bool lastAnyFlat;
        bool lastDetachedParts;
        double lastTrackLimitsAt = -100;

        // Summary counters
        int callsSpokenSession;
        string lastCallCategory = "";
        string lastCallText = "";
        double lastUrgentCallAt = -100;

        public SpotterTracker(ICoachSpeaker audioSpeaker)
        {
            speaker = audioSpeaker;
        }

        public void UpdateOptions(SpotterRuntimeOptions options)
        {
            if (options == null) return;
            Interlocked.Exchange(ref currentOptions, options);
        }

        public CoachTip[] GetRecentCalls()
        {
            lock (logLock) return recentCalls.ToArray();
        }

        public void ClearRecentCalls()
        {
            lock (logLock) recentCalls.Clear();
            lastCallCategory = "";
            lastCallText = "";
        }

        public void Apply(Frame f)
        {
            if (f == null) return;
            var opts = Interlocked.CompareExchange(ref currentOptions, null, null) ?? new SpotterRuntimeOptions();
            var state = new SpotterState();

            if (!opts.Enabled)
            {
                state.Active = false;
                PopulateState(state);
                f.Spotter = state;
                return;
            }

            string sessKey = f.Connected ? (f.SessionKey ?? "") : "";
            if (f.TrainingReset || !string.Equals(sessKey, lastSessionKey, StringComparison.Ordinal))
            {
                ResetSessionState(sessKey);
            }

            state.Active = true;
            if (!f.Connected || !f.HasTelemetry || f.Stale || !f.InRealtime)
            {
                ResetTransientOnTrack();
                PopulateState(state);
                f.Spotter = state;
                return;
            }

            double now = Format.Finite(f.TelemetryElapsed) && f.TelemetryElapsed >= 0
                ? f.TelemetryElapsed
                : (Format.Finite(f.Elapsed) ? f.Elapsed : 0);

            double dt = Format.Finite(lastSampleTime) ? now - lastSampleTime : 0.008;
            if (dt < 0 || dt > 1.5)
            {
                ResetTransientOnTrack();
                dt = 0.008;
            }
            dt = Format.Clamp(dt, 0.001, 0.12);
            lastSampleTime = now;
            // Track active racing phases (5 = Green, 6 = Full Course Yellow / Safety Car, 0 = synthetic test frame)
            // so grid/formation/checkered phases suppress false accidents, while FCY still announces FCY & damage/track limits!
            bool isGreenPhase = f.Phase == 0 || f.Phase == 5;
            bool isActiveTrackPhase = isGreenPhase || f.Phase == 6;
            if (isActiveTrackPhase && !wasGreenRacePhase)
            {
                wasGreenRacePhase = true;
                greenFlagSince = now;
            }
            else if (!isActiveTrackPhase)
            {
                wasGreenRacePhase = false;
                greenFlagSince = double.NaN;
            }

            var player = f.Drivers != null ? f.Drivers.FirstOrDefault(d => d.IsPlayer) : null;
            bool inPits = f.InPitLane || (player != null && (player.InPits || player.InGarage));
            int lapNum = f.LapNumber > 0 ? f.LapNumber : (player != null ? player.Laps : 0);

            if (inPits)
            {
                ResetTransientOnTrack();
                lastTrackLimitsSteps = f.TrackLimitsSteps;
                lastLapInvalid = f.LapInvalid;
                lastAnyFlat = AnyTyreFlat(f);
                lastDetachedParts = f.DetachedParts;
                PopulateState(state);
                f.Spotter = state;
                return;
            }

            // In Le Mans Ultimate, Qualifying (Session 5..8) is private — you drive alone on track
            // while other cars in SharedMemory are ghosts / non-colliding. Never announce cars alongside,
            // blue flags, or car-to-car accidents during Qualifying (keep Track Limits & Damage active!).
            bool isPrivateQualy = f.Session >= 5 && f.Session <= 8;

            // Record peak moving speed per car so "Acidente atrás" only triggers on cars that were actually racing
            if (!isPrivateQualy && f.Drivers != null)
            {
                for (int i = 0; i < f.Drivers.Count; i++)
                {
                    var d = f.Drivers[i];
                    if (d.IsPlayer || d.InPits || d.InGarage || !Format.Finite(d.Speed)) continue;
                    double prevMax;
                    if (!carMaxSpeedSeen.TryGetValue(d.Id, out prevMax) || d.Speed > prevMax)
                        carMaxSpeedSeen[d.Id] = d.Speed;
                }
            }

            // 1. LATERAL 3D SPOTTER (Highest priority — 0 ms pre-warmed RAM clips; silenced in private Qualy!)
            if (!isPrivateQualy && opts.LateralSpotter && player != null)
            {
                EvaluateLateralSpotter(f, player, opts, now, dt, lapNum);
            }
            else
            {
                announcedSide = SpotterSide.Clear;
                rawCandidateSide = SpotterSide.Clear;
                rawCandidateDuration = 0;
                hadLeftPrevTick = hadRightPrevTick = false;
            }
            state.Side = announcedSide;

            // 2. TRACK LIMITS & CRITICAL DAMAGE (active under green & FCY; suppressed on formation/grid/post-checkered phases)
            if (opts.TrackLimitsAndDamage && isActiveTrackPhase)
            {
                EvaluateTrackLimitsAndDamage(f, opts, now, lapNum);
            }
            else
            {
                lastTrackLimitsSteps = f.TrackLimitsSteps;
                lastLapInvalid = f.LapInvalid;
                lapInvalidSince = double.NaN;
                lapInvalidAnnounced = false;
                lastAnyFlat = AnyTyreFlat(f);
                lastDetachedParts = f.DetachedParts;
            }

            // 3. ACCIDENTS AHEAD / BEHIND, FCY & SECTOR YELLOW FLAGS (silenced in private Qualy)
            if (!isPrivateQualy && opts.AccidentsAndFlags && player != null && isActiveTrackPhase)
            {
                state.YellowActive = EvaluateAccidentsAndFlags(f, player, opts, now, lapNum);
            }

            // 4. MULTICLASS BLUE FLAG ("Mantenha sua linha"; silenced in private Qualy and under FCY)
            if (!isPrivateQualy && opts.BlueFlagMulticlass && player != null && isGreenPhase)
            {
                state.BlueFlagActive = EvaluateBlueFlag(f, player, opts, now, dt, lapNum);
            }
            else
            {
                blueApproachAccumSec = 0;
            }

            PopulateState(state);
            f.Spotter = state;
        }

        void ResetSessionState(string sessKey)
        {
            lastSessionKey = sessKey;
            lastSampleTime = double.NaN;
            greenFlagSince = double.NaN;
            wasGreenRacePhase = false;
            ResetTransientOnTrack();
            for (int i = 0; i < 3; i++) { sectorWasYellow[i] = false; sectorLastAnnounced[i] = -100; }
            fcyWasActive = false;
            yellowActiveSince = double.NaN;
            lastAccidentAheadAt = -100;
            lastAccidentBehindAt = -100;
            lastGreenCallAt = -100;
            carMaxSpeedSeen.Clear();
            blueApproachAccumSec = 0;
            lastBlueFlagAt = -100;
            lastTrackLimitsSteps = -1;
            lastLapInvalid = false;
            lapInvalidSince = double.NaN;
            lapInvalidAnnounced = false;
            lastAnyFlat = false;
            lastDetachedParts = false;
            lastTrackLimitsAt = -100;
            callsSpokenSession = 0;
            lastUrgentCallAt = -100;
        }

        void ResetTransientOnTrack()
        {
            announcedSide = SpotterSide.Clear;
            rawCandidateSide = SpotterSide.Clear;
            rawCandidateDuration = 0;
            hadLeftPrevTick = false;
            hadRightPrevTick = false;
            blueApproachAccumSec = 0;
        }

        void EvaluateLateralSpotter(Frame f, Driver player, SpotterRuntimeOptions opts, double now, double dt, int lapNum)
        {
            if (f.Speed < 35.0 || f.Drivers == null)
            {
                announcedSide = SpotterSide.Clear;
                rawCandidateSide = SpotterSide.Clear;
                rawCandidateDuration = 0;
                hadLeftPrevTick = hadRightPrevTick = false;
                return;
            }

            double pX = Format.Finite(f.PlayerWorldX) ? f.PlayerWorldX : player.WorldX;
            double pY = Format.Finite(f.PlayerWorldY) ? f.PlayerWorldY : player.WorldY;
            double pZ = Format.Finite(f.PlayerWorldZ) ? f.PlayerWorldZ : player.WorldZ;
            double oriX = Format.Finite(f.PlayerOriBackX) ? f.PlayerOriBackX : player.OriBackX;
            double oriZ = Format.Finite(f.PlayerOriBackZ) ? f.PlayerOriBackZ : player.OriBackZ;
            bool has3D = Format.Finite(pX) && Format.Finite(pZ) && Format.Finite(oriX) && Format.Finite(oriZ)
                && (oriX * oriX + oriZ * oriZ) > 0.25;

            double cosRot = 1.0, sinRot = 0.0;
            if (has3D)
            {
                double rot = Math.Atan2(oriX, oriZ);
                cosRot = Math.Cos(rot);
                sinRot = Math.Sin(rot);
            }

            int leftCount = 0;
            int rightCount = 0;

            for (int i = 0; i < f.Drivers.Count; i++)
            {
                var d = f.Drivers[i];
                if (d.IsPlayer || d.InPits || d.InGarage || d.FinishStatus != 0) continue;
                if (Format.Finite(d.Speed) && Math.Abs(d.Speed - f.Speed) > MaxClosingSpeedKmh) continue;

                double alignedX, alignedZ; // alignedX < 0 => RIGHT, alignedX > 0 => LEFT; alignedZ < 0 => AHEAD, alignedZ > 0 => BEHIND
                if (has3D && Format.Finite(d.WorldX) && Format.Finite(d.WorldZ))
                {
                    if (Format.Finite(pY) && Format.Finite(d.WorldY) && Math.Abs(d.WorldY - pY) > MaxVerticalDeltaMeters)
                        continue;

                    double dx = d.WorldX - pX;
                    double dz = d.WorldZ - pZ;
                    // Verified rFactor 2 / LMU CrewChiefV4 orientation alignment:
                    alignedX = cosRot * dx + sinRot * dz;
                    alignedZ = cosRot * dz - sinRot * dx;
                }
                else if (Format.Finite(player.LapDistance) && Format.Finite(d.LapDistance)
                    && Format.Finite(player.PathLateral) && Format.Finite(d.PathLateral)
                    && f.TrackLength >= 500)
                {
                    double ahead = SignedForwardDelta(player.LapDistance, d.LapDistance, f.TrackLength);
                    alignedZ = -ahead;
                    // rF2 PathLateral: negative = left, positive = right -> invert to match alignedX (<0 right, >0 left)
                    alignedX = -(d.PathLateral - player.PathLateral);
                }
                else
                {
                    continue;
                }

                double absLat = Math.Abs(alignedX);
                bool onRight = alignedX < 0;
                bool wasOnThisSide = onRight ? hadRightPrevTick : hadLeftPrevTick;
                double maxLong = wasOnThisSide ? CarClearLengthMeters : CarOverlapLengthMeters;
                double maxLat = wasOnThisSide ? MaxClearLateralMeters : MaxLateralMeters;
                double minLat = wasOnThisSide ? 0.85 : MinLateralMeters;

                if (absLat >= minLat && absLat <= maxLat && Math.Abs(alignedZ) <= maxLong)
                {
                    if (onRight) rightCount++;
                    else leftCount++;
                }
            }

            hadLeftPrevTick = leftCount > 0;
            hadRightPrevTick = rightCount > 0;

            SpotterSide detected = leftCount > 0 && rightCount > 0 ? SpotterSide.ThreeWide
                : rightCount > 0 ? SpotterSide.Right
                : leftCount > 0 ? SpotterSide.Left
                : SpotterSide.Clear;

            if (detected == rawCandidateSide)
                rawCandidateDuration += dt;
            else
            {
                rawCandidateSide = detected;
                rawCandidateDuration = dt;
            }

            double requiredHold = detected == SpotterSide.Clear ? 0.22 : 0.07;
            if (detected != announcedSide && rawCandidateDuration >= requiredHold)
            {
                SpotterSide prev = announcedSide;
                double prevHeldSec = now - sideEnteredAt;
                announcedSide = detected;

                if (detected == SpotterSide.ThreeWide)
                {
                    sideEnteredAt = now;
                    lastStillThereAt = -100;
                    EmitSpotter(opts, now, lapNum, "SPOTTER", "Três alinhados, você no meio.", 118);
                }
                else if (detected == SpotterSide.Right)
                {
                    sideEnteredAt = now;
                    lastStillThereAt = -100;
                    string msg = prev == SpotterSide.ThreeWide ? "Ainda na direita." : "Carro na direita.";
                    EmitSpotter(opts, now, lapNum, "SPOTTER", msg, 115);
                }
                else if (detected == SpotterSide.Left)
                {
                    sideEnteredAt = now;
                    lastStillThereAt = -100;
                    string msg = prev == SpotterSide.ThreeWide ? "Ainda na esquerda." : "Carro na esquerda.";
                    EmitSpotter(opts, now, lapNum, "SPOTTER", msg, 115);
                }
                else // Cleared! Always tell the driver it's safe once we previously announced a car alongside.
                {
                    if (prev != SpotterSide.Clear && now - lastClearAt >= 0.6)
                    {
                        lastClearAt = now;
                        string clearMsg = prev == SpotterSide.Right ? "Livre na direita."
                            : prev == SpotterSide.Left ? "Livre na esquerda."
                            : "Livre.";
                        EmitSpotter(opts, now, lapNum, "SPOTTER", clearMsg, 114);
                    }
                }
            }
            else if (announcedSide == SpotterSide.Right || announcedSide == SpotterSide.Left)
            {
                // Remind "Ainda na direita / esquerda" if still battling side-by-side > 2.6 s
                if (now - sideEnteredAt >= 2.6 && now - lastStillThereAt >= 3.4)
                {
                    lastStillThereAt = now;
                    string holdMsg = announcedSide == SpotterSide.Right ? "Ainda na direita." : "Ainda na esquerda.";
                    EmitSpotter(opts, now, lapNum, "SPOTTER", holdMsg, 112);
                }
            }
        }

        void EvaluateTrackLimitsAndDamage(Frame f, SpotterRuntimeOptions opts, double now, int lapNum)
        {
            // Seed baseline on first live frame without false alarm
            if (lastTrackLimitsSteps < 0)
            {
                lastTrackLimitsSteps = f.TrackLimitsSteps;
                lastLapInvalid = f.LapInvalid;
                lapInvalidSince = f.LapInvalid ? now : double.NaN;
                lapInvalidAnnounced = f.LapInvalid;
                lastAnyFlat = AnyTyreFlat(f);
                lastDetachedParts = f.DetachedParts;
                return;
            }

            bool stepsIncreased = f.TrackLimitsSteps > lastTrackLimitsSteps;
            if (f.LapInvalid)
            {
                if (!lastLapInvalid) { lapInvalidSince = now; lapInvalidAnnounced = false; }
            }
            else
            {
                lapInvalidSince = double.NaN;
                lapInvalidAnnounced = false;
            }
            // Wait 2.4s before announcing bare mLapInvalidated so immediate lift-off No Further Action never false-fires
            bool confirmedInvalid = f.LapInvalid && !lapInvalidAnnounced && Format.Finite(lapInvalidSince) && (now - lapInvalidSince) >= 2.4;
            lastTrackLimitsSteps = f.TrackLimitsSteps;
            lastLapInvalid = f.LapInvalid;

            if ((stepsIncreased || confirmedInvalid) && f.Speed >= 35.0 && now - lastTrackLimitsAt >= 6.0)
            {
                lastTrackLimitsAt = now;
                if (confirmedInvalid) lapInvalidAnnounced = true;
                bool isRace = Format.IsRace(f.Session);
                int perPenalty = f.TrackLimitsStepsPerPenalty;
                int perPoint = f.TrackLimitsStepsPerPoint > 0 ? f.TrackLimitsStepsPerPoint : 1;
                bool penaltyReached = isRace && perPenalty > 0 && f.TrackLimitsSteps >= perPenalty;
                bool oneAwayFromPenalty = isRace && perPenalty > 0 && f.TrackLimitsSteps > 0
                    && (perPenalty - f.TrackLimitsSteps) > 0
                    && (perPenalty - f.TrackLimitsSteps) <= perPoint;

                string msg;
                int prio;
                if (penaltyReached)
                {
                    msg = "Atenção! Punição por track limits aplicada.";
                    prio = 108;
                }
                else if (oneAwayFromPenalty)
                {
                    msg = "Track limits! Cuidado, mais um corte e você toma punição.";
                    prio = 107;
                }
                else if (confirmedInvalid)
                {
                    msg = "Você acabou de tomar track limits, volta invalidada. Cuidado.";
                    prio = 104;
                }
                else
                {
                    msg = "Você acabou de tomar track limits, cuidado.";
                    prio = 104;
                }
                EmitSpotter(opts, now, lapNum, "TRACK LIMITS", msg, prio);
            }

            bool anyFlat = AnyTyreFlat(f);
            if (anyFlat && !lastAnyFlat && f.Speed >= 30.0)
            {
                EmitSpotter(opts, now, lapNum, "DANO", "Atenção, furo de pneu!", 110);
            }
            lastAnyFlat = anyFlat;

            if (f.DetachedParts && !lastDetachedParts && f.Speed >= 30.0)
            {
                EmitSpotter(opts, now, lapNum, "DANO", "Atenção, peça solta no carro!", 105);
            }
            lastDetachedParts = f.DetachedParts;
        }

        bool EvaluateAccidentsAndFlags(Frame f, Driver player, SpotterRuntimeOptions opts, double now, int lapNum)
        {
            // 1. Full Course Yellow & per-sector yellow flags (rF2/LMU: mGamePhase == 6 or mYellowFlagState 1..5; mSectorFlag == 1 means active yellow)
            bool fcyNow = f.Phase == 6 || (f.YellowFlagState >= 1 && f.YellowFlagState <= 5);
            bool[] secNow = { f.SectorFlag1 == 1, f.SectorFlag2 == 1, f.SectorFlag3 == 1 };
            bool anyYellow = fcyNow || secNow[0] || secNow[1] || secNow[2];

            if (fcyNow && !fcyWasActive)
            {
                fcyWasActive = true;
                if (!Format.Finite(yellowActiveSince)) yellowActiveSince = now;
                EmitSpotter(opts, now, lapNum, "BANDEIRA", "Full course yellow! Reduza a velocidade.", 108);
            }
            else if (!fcyNow)
            {
                fcyWasActive = false;
            }

            for (int s = 0; s < 3; s++)
            {
                if (secNow[s] && !sectorWasYellow[s])
                {
                    sectorWasYellow[s] = true;
                    if (!fcyNow && announcedSide == SpotterSide.Clear && now - sectorLastAnnounced[s] >= 14.0)
                    {
                        sectorLastAnnounced[s] = now;
                        if (!Format.Finite(yellowActiveSince)) yellowActiveSince = now;
                        EmitSpotter(opts, now, lapNum, "BANDEIRA", "Bandeira amarela no setor " + (s + 1) + ".", 105);
                    }
                }
                else if (!secNow[s])
                {
                    sectorWasYellow[s] = false;
                }
            }

            if (!anyYellow && Format.Finite(yellowActiveSince))
            {
                double yellowDuration = now - yellowActiveSince;
                yellowActiveSince = double.NaN;
                if (yellowDuration >= 3.0 && announcedSide == SpotterSide.Clear && now - lastGreenCallAt >= 12.0)
                {
                    lastGreenCallAt = now;
                    EmitSpotter(opts, now, lapNum, "BANDEIRA", "Bandeira verde, pista livre.", 102);
                }
            }

            // 2. Slow / stopped cars directly ahead or behind on track
            bool raceStartGrace = Format.IsRace(f.Session) && Format.Finite(greenFlagSince) && (now - greenFlagSince) < 10.0;
            if (!raceStartGrace && f.Speed >= 50.0 && f.TrackLength >= 500 && Format.Finite(player.LapDistance) && f.Drivers != null)
            {
                int slowAheadCount = 0;
                double closestAheadSpeed = 999;
                bool incidentBehind = false;

                for (int i = 0; i < f.Drivers.Count; i++)
                {
                    var d = f.Drivers[i];
                    if (d.IsPlayer || d.InPits || d.InGarage || d.FinishStatus != 0) continue;
                    if (!Format.Finite(d.LapDistance) || !Format.Finite(d.Speed)) continue;
                    if (d.Speed >= 38.0) continue;

                    double delta = SignedForwardDelta(player.LapDistance, d.LapDistance, f.TrackLength);
                    if (delta >= 35.0 && delta <= 360.0)
                    {
                        slowAheadCount++;
                        if (d.Speed < closestAheadSpeed) closestAheadSpeed = d.Speed;
                    }
                    else if (delta <= -15.0 && delta >= -160.0)
                    {
                        double seenMax;
                        bool wasRacing = carMaxSpeedSeen.TryGetValue(d.Id, out seenMax) && seenMax >= 60.0;
                        if (wasRacing && d.Speed < 25.0)
                            incidentBehind = true;
                    }
                }

                if (slowAheadCount > 0 && now - lastAccidentAheadAt >= 12.0)
                {
                    lastAccidentAheadAt = now;
                    string msg = (slowAheadCount >= 2 || closestAheadSpeed < 15.0)
                        ? "Acidente na frente, atenção!"
                        : "Cuidado, carro lento na frente.";
                    EmitSpotter(opts, now, lapNum, "ACIDENTE", msg, 109);
                }
                else if (incidentBehind && announcedSide == SpotterSide.Clear && now - lastAccidentBehindAt >= 18.0)
                {
                    lastAccidentBehindAt = now;
                    EmitSpotter(opts, now, lapNum, "ACIDENTE", "Acidente atrás.", 101);
                }
            }

            return anyYellow;
        }

        bool EvaluateBlueFlag(Frame f, Driver player, SpotterRuntimeOptions opts, double now, double dt, int lapNum)
        {
            if (f.Speed < 50.0)
            {
                blueApproachAccumSec = 0;
                return false;
            }

            bool gameBlue = player.Flag == 6;
            bool fasterClassClosing = false;

            if (!gameBlue && f.TrackLength >= 500 && Format.Finite(player.LapDistance) && f.Drivers != null)
            {
                int myRank = ClassSpeedRank(player.Class, player.CarName);
                for (int i = 0; i < f.Drivers.Count; i++)
                {
                    var d = f.Drivers[i];
                    if (d.IsPlayer || d.InPits || d.InGarage || d.FinishStatus != 0) continue;
                    if (!Format.Finite(d.LapDistance) || !Format.Finite(d.Speed)) continue;

                    int otherRank = ClassSpeedRank(d.Class, d.CarName);
                    if (otherRank >= myRank) continue; // not a faster class

                    double delta = SignedForwardDelta(player.LapDistance, d.LapDistance, f.TrackLength);
                    if (delta >= -135.0 && delta <= -10.0)
                    {
                        double closingKmh = d.Speed - f.Speed;
                        double gapMeters = -delta;
                        double ttc = closingKmh > 10.0 ? gapMeters / (closingKmh / 3.6) : 99.0;
                        if (d.Speed >= 70.0 && ((gapMeters <= 55.0 && closingKmh > 3.0) || (closingKmh >= 15.0 && ttc <= 4.5)))
                        {
                            fasterClassClosing = true;
                            break;
                        }
                    }
                }
            }

            bool blueNow = gameBlue || fasterClassClosing;
            if (blueNow) blueApproachAccumSec += dt;
            else blueApproachAccumSec = 0;

            if (blueNow && blueApproachAccumSec >= 0.25 && announcedSide == SpotterSide.Clear && now - lastBlueFlagAt >= 16.0)
            {
                lastBlueFlagAt = now;
                EmitSpotter(opts, now, lapNum, "BANDEIRA AZUL", "Bandeira azul, carro mais rápido chegando. Mantenha sua linha.", 106);
            }

            return blueNow;
        }

        void EmitSpotter(SpotterRuntimeOptions opts, double now, int lapNum, string category, string message, int priority)
        {
            callsSpokenSession++;
            lastCallCategory = category;
            lastCallText = message;
            lastUrgentCallAt = now;

            var entry = new CoachTip
            {
                TimeLabel = lapNum > 0 ? "V" + lapNum.ToString(CultureInfo.InvariantCulture) : DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                ModeLabel = "SPOTTER",
                Category = category,
                Message = message,
                Priority = priority,
                CreatedAt = now,
                CreatedAtUtcTicks = DateTime.UtcNow.Ticks
            };
            lock (logLock)
            {
                recentCalls.Insert(0, entry);
                while (recentCalls.Count > MaxRecentCalls)
                    recentCalls.RemoveAt(recentCalls.Count - 1);
            }

            if (opts.AllowAudioPlayback && speaker != null)
                speaker.SpeakSpotter(message, opts.VolumePercent, priority);
        }

        static bool AnyTyreFlat(Frame f)
        {
            if (f.Tyres == null) return false;
            for (int i = 0; i < f.Tyres.Length; i++)
                if (f.Tyres[i] != null && f.Tyres[i].Flat) return true;
            return false;
        }

        static int ClassSpeedRank(string vehicleClass, string carName)
        {
            BrakeCategory cat = BrakingDatabase.IdentifyCategory(vehicleClass, carName, "");
            if (cat == BrakeCategory.Hypercar) return 0;
            if (cat == BrakeCategory.Lmp2) return 1;
            if (cat == BrakeCategory.Lmp3) return 2;
            if (cat == BrakeCategory.Gte) return 3;
            return 4; // LMGT3
        }

        // Positive = target is ahead of player on track; Negative = target is behind player.
        static double SignedForwardDelta(double playerDist, double otherDist, double trackLen)
        {
            double d = otherDist - playerDist;
            if (trackLen > 100)
            {
                while (d > trackLen * 0.5) d -= trackLen;
                while (d < -trackLen * 0.5) d += trackLen;
            }
            return d;
        }

        void PopulateState(SpotterState state)
        {
            state.Side = announcedSide;
            state.LastCallCategory = lastCallCategory;
            state.LastCallText = lastCallText;
            state.CallsSpokenSession = callsSpokenSession;
            state.LastUrgentCallAt = lastUrgentCallAt;
        }
    }
}

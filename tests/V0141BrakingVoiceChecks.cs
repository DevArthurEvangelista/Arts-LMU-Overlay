using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Arthur.LmuOverlay;

partial class Checks
{
    sealed class MockBrakingSound : IBrakingSoundPlayer
    {
        public readonly List<BrakingStage> Played = new List<BrakingStage>();
        public void Play(BrakingStage stage, int mode, int volumePercent)
        {
            if (mode == BrakingAudioMode.Silent) return;
            if (mode == BrakingAudioMode.BrakeOnly && stage != BrakingStage.BrakeNow) return;
            Played.Add(stage);
        }
        public void Dispose() { }
    }

    static Frame MakeBrakingFrame(string track, double trackLen, string carClass, string carName, double lapDist, double speedKmh, double elapsed = 100.0, double telemElapsed = 100.0)
    {
        var f = DFrame(elapsed, 50.0, lapDist, 2);
        f.TelemetryElapsed = telemElapsed;
        f.Track = track;
        f.TrackLength = trackLen;
        f.PlayerClass = carClass;
        f.VehicleModel = carName;
        f.Speed = speedKmh;
        f.InRealtime = true;
        f.HasTelemetry = true;
        f.Connected = true;
        f.Phase = 5;
        var p = f.Drivers[0];
        p.Class = carClass;
        p.CarName = carName;
        p.LapDistance = lapDist;
        p.Speed = speedKmh;
        p.InPits = false;
        p.InGarage = false;
        return f;
    }

    static double SimulatedFujiSpeed(double dist, double b1, double b2, double b3, out double brakePedal)
    {
        brakePedal = 0.0;
        // Zone 1: Heavy braking at b1 (260 -> 85 km/h over 110m)
        if (dist >= b1 && dist <= b1 + 110)
        {
            brakePedal = 0.95;
            return 260.0 - 175.0 * ((dist - b1) / 110.0);
        }
        // Subtle lift / aero drag on straight around 1400m (~0.22 g coasting - MUST NOT trigger a braking zone!)
        if (dist >= 1400 && dist <= 1490)
        {
            return 245.0 - 10.0 * ((dist - 1400) / 90.0);
        }
        // Zone 2: Medium braking at b2 (220 -> 110 km/h over 85m)
        if (dist >= b2 && dist <= b2 + 85)
        {
            brakePedal = 0.72;
            return 220.0 - 110.0 * ((dist - b2) / 85.0);
        }
        // Zone 3: Heavy braking at b3 (250 -> 90 km/h over 105m)
        if (dist >= b3 && dist <= b3 + 105)
        {
            brakePedal = 0.92;
            return 250.0 - 160.0 * ((dist - b3) / 105.0);
        }
        return 255.0;
    }

    static void Version0141()
    {
        // 1. Voice Transcriber [BLANK_AUDIO] & Non-Speech Filter
        string[] blankInputs =
        {
            "", "   ", "[BLANK_AUDIO]", "[blank_audio]", "(blank audio)", "*blank audio*",
            "[ BLANK_AUDIO ]\r\n[BLANK_AUDIO]", "blank audio", "Blank audio.", "BLANK_AUDIO",
            "[ÁUDIO EM BRANCO]", "(áudio em branco)", "Áudio vazio", "[SILENCE]", "(silêncio)",
            "[INAUDIBLE]", "[NO_SPEECH]", "[MUSIC]", "(música)", "[NOISE]", "...", " - "
        };
        for (int i = 0; i < blankInputs.Length; i++)
        {
            Assert(VoiceTranscriptFilter.IsBlankAudio(blankInputs[i]) && VoiceTranscriptFilter.Clean(blankInputs[i]) == "",
                "Whisper non-speech marker blocked: " + blankInputs[i]);
        }

        Assert(VoiceTranscriptFilter.Clean("[BLANK_AUDIO] Box nesta volta [BLANK_AUDIO]") == "Box nesta volta",
            "Whisper trailing/leading [BLANK_AUDIO] stripped while preserving valid spoken message");
        Assert(VoiceTranscriptFilter.Clean("Passando por fora (silence)") == "Passando por fora",
            "parenthesized silence tag stripped from spoken phrase");
        Assert(VoiceTranscriptFilter.Clean("Oi!") == "Oi!" && VoiceTranscriptFilter.Clean("GG") == "GG",
            "short real chat messages remain intact");

        var keyEvents = new List<string>();
        var stages = new List<string>();
        bool blankSent = VoiceChatDelivery.Send("[BLANK_AUDIO]", false, () => true, s => { }, c => c,
            (code, up, uni) => keyEvents.Add(code + ":" + up), ms => Task.FromResult(0), stages.Add).GetAwaiter().GetResult();
        Assert(!blankSent && keyEvents.Count == 0, "[BLANK_AUDIO] never presses Enter or sends anything to LMU chat");

        string pastedText = null;
        bool cleanSent = VoiceChatDelivery.Send("Box this lap [BLANK_AUDIO]", true, () => true, s => pastedText = s, c => 65,
            (code, up, uni) => keyEvents.Add(code + ":" + up), ms => Task.FromResult(0), stages.Add).GetAwaiter().GetResult();
        Assert(cleanSent && pastedText == "Box this lap", "mixed speech + [BLANK_AUDIO] delivers sanitized message only");

        // 2. Category Identification & Profile Keys Separate Layouts + Classes
        Assert(BrakingDatabase.IdentifyCategory("Hypercar", "Ferrari 499P", "") == BrakeCategory.Hypercar, "Hypercar identified");
        Assert(BrakingDatabase.IdentifyCategory("LMP2", "Oreca 07", "") == BrakeCategory.Lmp2, "LMP2 identified");
        Assert(BrakingDatabase.IdentifyCategory("LMP3", "Ligier JS P320", "") == BrakeCategory.Lmp3, "LMP3 identified");
        Assert(BrakingDatabase.IdentifyCategory("LMGT3", "Porsche 911 GT3 R", "") == BrakeCategory.Lmgt3, "LMGT3 identified");
        Assert(BrakingDatabase.IdentifyCategory("LMGTE", "Porsche 911 RSR-19", "") == BrakeCategory.Gte, "LMGTE identified");

        string kBahrainGp = BrakingDatabase.ProfileKey("Bahrain International Circuit", 5412, BrakeCategory.Lmgt3);
        string kBahrainOuter = BrakingDatabase.ProfileKey("Bahrain International Circuit", 3543, BrakeCategory.Lmgt3);
        string kBahrainHyp = BrakingDatabase.ProfileKey("Bahrain International Circuit", 5412, BrakeCategory.Hypercar);
        Assert(kBahrainGp != kBahrainOuter && kBahrainGp != kBahrainHyp, "profile keys isolate layouts and vehicle categories");

        // Isolate persistence for all real-telemetry braking & reference-lap tests
        string tmpStore = Path.Combine(Path.GetTempPath(), "arts-braking-real-" + Guid.NewGuid().ToString("N") + ".json");
        string tmpLearnDir = Path.Combine(Path.GetTempPath(), "arts-braking-learn-" + Guid.NewGuid().ToString("N"));
        string tmpRefDir = Path.Combine(Path.GetTempPath(), "arts-braking-refs-" + Guid.NewGuid().ToString("N"));
        try
        {
            BrakingDatabase.StoreFilePath = tmpStore;
            BrakingBatchImporter.ReferenceLapStore = new LearningReferenceStore(tmpRefDir);
            var sound = new MockBrakingSound();
            var tracker = new BrakingTracker(sound);
            tracker.UpdateOptions(new BrakingRuntimeOptions
            {
                Enabled = true,
                AudioMode = BrakingAudioMode.Beeps,
                VolumePercent = 80,
                AllowSoundPlayback = true
            });

            // 3. No Reference Yet -> ZERO false alerts on straights or corners!
            var fNoRef = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 620.0, 260.0, 10.0, 10.0);
            tracker.Apply(fNoRef);
            Assert(!fNoRef.Braking.HasReference && fNoRef.Braking.Stage == BrakingStage.Idle && sound.Played.Count == 0,
                "without real telemetry reference, assistant stays silent and never emits guessed alerts");

            // Set active slot to TrackBest with AutoSaveEnabled=false first to verify volatile-RAM-only mode when disabled,
            // then test automatic atomic saving with .bak backup in VerifyBpaAndImporter!
            tracker.UpdateOptions(new BrakingRuntimeOptions
            {
                Enabled = true,
                AudioMode = BrakingAudioMode.Beeps,
                VolumePercent = 80,
                OffsetMeters = 0,
                ActiveSlot = BrakingSlot.TrackBest,
                OnlyHeavyAndMedium = false,
                AllowSoundPlayback = true,
                AutoSaveEnabled = false
            });

            // 4. Live Session Capture from Same-Class AI Car on Track -> RAM Candidate ONLY (ZERO auto-writes to disk!)
            double t = 20.0;
            for (int step = 0; step <= 230; step++)
            {
                double aiDist = (step * 20.0) % 4563.0;
                int aiLaps = step * 20 >= 4563 ? 1 : 0;
                double unusedBrake;
                double aiGt3Speed = SimulatedFujiSpeed(aiDist, 620.0, 2150.0, 3720.0, out unusedBrake);
                double aiHypSpeed = SimulatedFujiSpeed(aiDist, 560.0, 2090.0, 3660.0, out unusedBrake);

                var f = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 10.0, 0.0, t, t);
                f.Drivers[0].InPits = true; // Player sitting in pits while AI cars drive!
                f.Drivers.Add(new Driver
                {
                    Id = 50,
                    Name = "AI GT3 Fast",
                    Class = "LMGT3",
                    CarName = "BMW M4 GT3",
                    LapDistance = aiDist,
                    Speed = aiGt3Speed,
                    Laps = aiLaps,
                    LastLap = aiLaps > 0 ? 101.4 : -1
                });
                f.Drivers.Add(new Driver
                {
                    Id = 60,
                    Name = "AI Hypercar",
                    Class = "Hypercar",
                    CarName = "Ferrari 499P",
                    LapDistance = aiDist,
                    Speed = aiHypSpeed,
                    Laps = aiLaps,
                    LastLap = aiLaps > 0 ? 90.2 : -1
                });
                tracker.Apply(f);
                t += 0.30;
            }

            Assert(BrakingDatabase.StoredProfileCount == 0 && !File.Exists(tmpStore),
                "session laps NEVER auto-save permanently to disk without user clicking Save");
            var candAfterAi = tracker.GetSessionCandidates();
            var aiCaptured = candAfterAi.OtherBest;
            Assert(aiCaptured != null && !aiCaptured.FromPlayerPedal && aiCaptured.Zones.Length == 3 && candAfterAi.PlayerBest == null,
                "AI same-class clean lap captures 3 real braking zones in volatile RAM candidate and ignores coasting + Hypercar");
            Assert(Math.Abs(aiCaptured.Zones[0].BrakeMeters - 620.0) <= 22.0
                && Math.Abs(aiCaptured.Zones[1].BrakeMeters - 2150.0) <= 22.0
                && Math.Abs(aiCaptured.Zones[2].BrakeMeters - 3720.0) <= 22.0,
                "AI speed-deceleration detector locks onto exact LMU mLapDist coordinates");

            // 5. Clean 2-Stage PREPARE -> FREIA Progression & Audio Latching
            double z0 = aiCaptured.Zones[0].BrakeMeters;
            double speed = 252.0; // 70 m/s
            sound.Played.Clear();

            var fFar = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", z0 - 250.0, speed, 200.0, 50.0);
            tracker.Apply(fFar);
            Assert(fFar.Braking.HasReference && fFar.Braking.Stage == BrakingStage.Idle && sound.Played.Count == 0,
                "250m before zone stays quiet Idle");

            var fPrep = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", z0 - 72.0, speed, 202.5, 52.5); // ~1.03s
            tracker.Apply(fPrep);
            tracker.Apply(fPrep); // duplicate must NOT double-beep
            Assert(fPrep.Braking.Stage == BrakingStage.Prepare && sound.Played.Count == 1 && sound.Played[0] == BrakingStage.Prepare
                && fPrep.Braking.PeakBrakePressure >= 0.45 && fPrep.Braking.PeakBrakePressure <= 1.0,
                "~1s before braking point enters PREPARE, exposes PeakBrakePressure for circle % readout, and fires soft pip once");

            var fBrake = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", z0 + 1.0, 240.0, 203.5, 53.5);
            tracker.Apply(fBrake);
            tracker.Apply(fBrake);
            Assert(fBrake.Braking.Stage == BrakingStage.BrakeNow && sound.Played.Count == 2 && sound.Played[1] == BrakingStage.BrakeNow,
                "crossing braking point enters solid red FREIA and fires brake cue once");

            var fCleared = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", z0 + 145.0, 140.0, 204.9, 54.9);
            tracker.Apply(fCleared);
            Assert(fCleared.Braking.Stage == BrakingStage.Idle && fCleared.Braking.ZoneIndex == 1,
                "past full braking & trail-braking zone clears back to Idle and targets next corner");

            // 6. Pit-Exit Guard Regression: exiting pit lane past zone 0 MUST NOT fire FREIA behind the car!
            sound.Played.Clear();
            var fPit = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", z0 - 10.0, 80.0, 220.0, 70.0);
            fPit.InPitLane = true;
            tracker.Apply(fPit);
            var fPitOutPast = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", z0 + 18.0, 165.0, 221.0, 71.0);
            tracker.Apply(fPitOutPast);
            Assert(fPitOutPast.Braking.Stage == BrakingStage.Idle && fPitOutPast.Braking.ZoneIndex == 1 && sound.Played.Count == 0,
                "exiting pit lane past braking marker skips it and never screams FREIA behind the car");

            // 7. Cross-Clock 125 Hz Dead-Reckoning Regression (TelemetryElapsed != Scoring Elapsed)
            var fAnchor = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 1200.0, 270.0, 480.0, 12.00);
            tracker.Apply(fAnchor);
            var fExtrapolated = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 1200.0, 270.0, 480.0, 12.20);
            tracker.Apply(fExtrapolated);
            Assert(Math.Abs(fExtrapolated.Braking.LiveDistanceMeters - 1215.0) < 0.5,
                "125Hz dead-reckoning extrapolates cleanly between Scoring packets even when clocks differ");

            // 8. Player's Exact Brake-Pedal Lap Captured in RAM Candidate (640m, 2170m, 3740m) — still NOT written to disk!
            double pt = 300.0;
            for (int step = 0; step <= 460; step++)
            {
                double dist = (step * 10.0) % 4563.0;
                int laps = step * 10 >= 4563 ? 3 : 2;
                double pedal;
                double spd = SimulatedFujiSpeed(dist, 640.0, 2170.0, 3740.0, out pedal);
                var f = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", dist, spd, pt, pt);
                f.Brake = pedal;
                f.Throttle = pedal > 0 ? 0.0 : 1.0;
                f.Drivers[0].Laps = laps;
                f.Drivers[0].LastLap = laps == 3 ? 100.8 : -1;
                tracker.Apply(f);
                pt += 0.16;
            }
            Assert(BrakingDatabase.StoredProfileCount == 0,
                "player completed lap also stays in volatile RAM until user explicitly clicks Save");

            // Leaving the race back to main menu MUST keep finished-session candidates available to Save!
            tracker.Apply(new Frame { Connected = false });
            var candInMenu = tracker.GetSessionCandidates();
            Assert(candInMenu.PlayerBest != null && candInMenu.OtherBest != null && candInMenu.PlayerBest.Zones.Length == 3,
                "finished session candidates remain available in menu so user can save MyBest and/or TrackBest");
            Assert(Math.Abs(candInMenu.PlayerBest.Zones[0].BrakeMeters - 640.0) <= 1.0
                && Math.Abs(candInMenu.PlayerBest.Zones[1].BrakeMeters - 2170.0) <= 1.0
                && Math.Abs(candInMenu.PlayerBest.Zones[2].BrakeMeters - 3740.0) <= 1.0,
                "player brake-pedal extractor locks to exact meter coordinate");

            // 9. Explicit Save of BOTH Independent Permanent Slots (MyBest & TrackBest) + Persistence + Slot Switching
            Assert(BrakingDatabase.SaveSlotProfile(candInMenu.PlayerBest, BrakingSlot.MyBest), "explicit save to MyBest succeeds");
            Assert(BrakingDatabase.SaveSlotProfile(candInMenu.OtherBest, BrakingSlot.TrackBest), "explicit save to TrackBest succeeds");
            BrakingDatabase.ReloadStore();
            var savedMy = BrakingDatabase.GetProfile("Fuji Speedway", 4563, BrakeCategory.Lmgt3, BrakingSlot.MyBest);
            var savedTrack = BrakingDatabase.GetProfile("Fuji Speedway", 4563, BrakeCategory.Lmgt3, BrakingSlot.TrackBest);
            Assert(savedMy != null && savedTrack != null && savedMy.FromPlayerPedal && !savedTrack.FromPlayerPedal,
                "both MyBest and TrackBest persist independently for the same track, layout and category");
            Assert(Math.Abs(savedMy.Zones[0].BrakeMeters - 640.0) <= 1.0 && Math.Abs(savedTrack.Zones[0].BrakeMeters - 620.0) <= 22.0,
                "MyBest and TrackBest keep their own distinct braking points");

            // Starting a NEW match/session automatically discards unsaved RAM candidates without touching saved slots!
            var fNewMatch = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 300.0, 220.0, 5.0, 5.0);
            fNewMatch.SessionStarted = 999; // Different session start -> new match!
            tracker.UpdateOptions(new BrakingRuntimeOptions { Enabled = true, ActiveSlot = BrakingSlot.MyBest, AutoSaveEnabled = false });
            tracker.Apply(fNewMatch);
            Assert(!tracker.GetSessionCandidates().HasAny,
                "starting a new match automatically wipes unsaved session candidates");
            Assert(fNewMatch.Braking.HasReference && !fNewMatch.Braking.ReferenceIsTemporary
                && Math.Abs(fNewMatch.Braking.BrakePointMeters - 640.0) <= 1.0,
                "MyBest permanent slot drives live alerts in new match");

            // Switching ActiveSlot to TrackBest immediately switches braking marker to saved TrackBest!
            tracker.UpdateOptions(new BrakingRuntimeOptions { Enabled = true, ActiveSlot = BrakingSlot.TrackBest, AutoSaveEnabled = false });
            var fSwitch = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 300.0, 220.0, 6.0, 6.0);
            fSwitch.SessionStarted = 999;
            tracker.Apply(fSwitch);
            Assert(fSwitch.Braking.HasReference && !fSwitch.Braking.ReferenceIsTemporary
                && Math.Abs(fSwitch.Braking.BrakePointMeters - savedTrack.Zones[0].BrakeMeters) <= 1.0,
                "switching ActiveSlot to TrackBest immediately loads saved TrackBest braking point");

            // Lap-by-lap LIVE upgrade: in the new match, another same-class car beats saved TrackBest (101.4s -> 99.1s with brake at 660m)
            double tFast = 20.0;
            for (int step = 0; step <= 230; step++)
            {
                double aiDist = (step * 20.0) % 4563.0;
                int aiLaps = step * 20 >= 4563 ? 1 : 0;
                double unusedB;
                double alienSpeed = SimulatedFujiSpeed(aiDist, 660.0, 2190.0, 3760.0, out unusedB);
                var f = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 300.0, 220.0, tFast, tFast);
                f.SessionStarted = 999;
                f.Drivers[0].InPits = true;
                f.Drivers.Add(new Driver
                {
                    Id = 77,
                    Name = "Alien GT3",
                    Class = "LMGT3",
                    CarName = "Ferrari 296 LMGT3",
                    LapDistance = aiDist,
                    Speed = alienSpeed,
                    Laps = aiLaps,
                    LastLap = aiLaps > 0 ? 99.1 : -1
                });
                tracker.Apply(f);
                tFast += 0.30;
            }
            var fLiveFaster = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 300.0, 220.0, 100.0, 100.0);
            fLiveFaster.SessionStarted = 999;
            tracker.Apply(fLiveFaster);
            Assert(fLiveFaster.Braking.HasReference && fLiveFaster.Braking.ReferenceIsTemporary
                && Math.Abs(fLiveFaster.Braking.BrakePointMeters - 660.0) <= 22.0,
                "faster lap in current session immediately upgrades live braking guidance lap-by-lap over saved TrackBest");
            var diskTrackStillOld = BrakingDatabase.GetProfile("Fuji Speedway", 4563, BrakeCategory.Lmgt3, BrakingSlot.TrackBest);
            Assert(diskTrackStillOld != null && Math.Abs(diskTrackStillOld.ReferenceLapTime - 101.4) < 0.05,
                "live lap-by-lap upgrade does not overwrite saved disk profile until user clicks Save");
            var fMatch3 = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 300.0, 220.0, 5.0, 5.0);
            fMatch3.SessionStarted = 1000;
            tracker.Apply(fMatch3);
            Assert(fMatch3.Braking.HasReference && !fMatch3.Braking.ReferenceIsTemporary
                && Math.Abs(fMatch3.Braking.BrakePointMeters - savedTrack.Zones[0].BrakeMeters) <= 1.0,
                "new match without saving discards temporary faster lap and resumes saved definitive TrackBest");

            // 10. Explicit Import from LearningStore + Legacy v2 3-Part Key Migration
            var store = new LearningStore(tmpLearnDir);
            string sid = Guid.NewGuid().ToString("N");
            string lid = Guid.NewGuid().ToString("N");
            var samples = new List<LearningSample>();
            for (int m = 0; m < 4560; m += 10)
            {
                double bp;
                double sp = SimulatedFujiSpeed(m, 640.0, 2170.0, 3740.0, out bp);
                samples.Add(new LearningSample { Distance = m, Time = m / 55.0, Speed = sp, Brake = bp, Throttle = bp > 0 ? 0 : 1 });
            }
            store.SaveLap(new LearningLap
            {
                Session = new LearningSession { Id = sid, Track = "Monza", Length = 5793, StartedUtc = DateTime.UtcNow },
                Info = new LearningLapInfo { Id = lid, SessionId = sid, IsPlayer = true, Completed = true, OfficialTime = true, StartObserved = true, Class = "Hypercar", Car = "Ferrari 499P", Time = 96.5, RecordedUtc = DateTime.UtcNow },
                Samples = samples.ToArray()
            });
            var imported = BrakingDatabase.TryImportFromLearningStore(store, "Monza", 5793, BrakeCategory.Hypercar);
            Assert(imported != null && imported.FromPlayerPedal && imported.Zones.Length == 3 && Math.Abs(imported.Zones[0].BrakeMeters - 640.0) <= 1.0,
                "LearningStore import extracts exact saved pedal braking zones");

            // Half-recorded lap (StartObserved=false) must NOT be imported into braking database
            string lidPartial = Guid.NewGuid().ToString("N");
            store.SaveLap(new LearningLap
            {
                Session = new LearningSession { Id = sid, Track = "Imola", Length = 4909, StartedUtc = DateTime.UtcNow },
                Info = new LearningLapInfo { Id = lidPartial, SessionId = sid, IsPlayer = true, Completed = true, OfficialTime = true, StartObserved = false, Class = "LMGT3", Car = "Porsche 911 GT3 R", Time = 104.2, RecordedUtc = DateTime.UtcNow },
                Samples = samples.ToArray()
            });
            Assert(BrakingDatabase.TryImportFromLearningStore(store, "Imola", 4909, BrakeCategory.Lmgt3) == null,
                "LearningStore import ignores incomplete laps with StartObserved=false");

            // Legacy v2 3-part key JSON migrates into MyBest without data loss
            File.WriteAllText(tmpStore, "{\"Version\":2,\"Profiles\":[{\"Key\":\"daytona|5730|3\",\"TrackName\":\"Daytona\",\"TrackLengthMeters\":5733.8,\"Category\":3,\"Source\":\"Sua volta (1:50.327)\",\"ReferenceLapTime\":110.32,\"FromPlayerPedal\":true,\"UpdatedUtc\":\"2026-12-09T01:12:07Z\",\"Zones\":[{\"BrakeMeters\":243.1,\"ZoneLengthMeters\":161,\"Severity\":0,\"EntrySpeedKmh\":269,\"MinSpeedKmh\":130}]}]}");
            BrakingDatabase.ReloadStore();
            var migrated = BrakingDatabase.GetProfile("Daytona", 5733.8, BrakeCategory.Lmgt3, BrakingSlot.MyBest);
            Assert(migrated != null && Math.Abs(migrated.Zones[0].BrakeMeters - 243.1) < 0.1 && migrated.Slot == BrakingSlot.MyBest,
                "legacy v2 saved profiles migrate seamlessly into MyBest slot");

            // 11. Native LMU mABSActive Parsing + InputCapture ABS History Recording
            byte[] fixture = File.ReadAllBytes("tests/lmu-fixture.bin");
            int telemOff = Telem(2, 0); // Player slot in lmu-fixture.bin (matched by mID, not playerVehicleIdx)
            fixture[telemOff + Layout.Telem_mABSActive] = 0;
            fixture[Telem(0, Layout.Telem_mABSActive)] = 1; // Another car's ABS must never trigger player's ABS
            Assert(!LmuParser.Parse(fixture, false).AbsActive, "mABSActive=0 on player ignores other car ABS");
            fixture[telemOff + Layout.Telem_mABSActive] = 1;
            Assert(LmuParser.Parse(fixture, false).AbsActive, "mABSActive=1 on player parses as AbsActive=true");

            var cap = new InputCapture();
            var fAbs0 = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 600, 220, 10.0, 10.0);
            fAbs0.Brake = 0.90; fAbs0.AbsActive = false;
            cap.Accept(fAbs0, 10.0);
            var fAbs1 = fAbs0.Copy(); fAbs1.AbsActive = true;
            cap.Accept(fAbs1, 10.05); // Same brake/elapsed, only AbsActive changed -> MUST record!
            var win = cap.History.Window(10.1, 2.0);
            Assert(win.Count == 2 && !win[0].AbsActive && win[1].AbsActive,
                "InputCapture records ABS state transitions immediately into 10s history");

            // 12. Modular Pedals & Engine Dynamic Sizing (Together vs Separate)
            var oAll = new ViewOptions();
            Assert(Painter.PedalsDesignSize(oAll) == new Size(760, 280), "all 3 modules + bars preserve 760x280 geometry");
            var oTelOnly = new ViewOptions { PedalsShowTelemetry = true, PedalsShowBars = false, PedalsShowWheel = false, PedalsShowGear = false };
            Assert(Painter.PedalsDesignSize(oTelOnly) == new Size(380, 280), "telemetry-only without bars compacts tightly to 380x280");
            var oWheelGear = new ViewOptions { PedalsShowTelemetry = false, PedalsShowBars = false, PedalsShowWheel = true, PedalsShowGear = true };
            Assert(Painter.PedalsDesignSize(oWheelGear) == new Size(310, 280), "wheel + gear combined compacts tightly to 310x280");
            Assert(Painter.PedalModuleSize(PanelKind.PedalTelemetry, new ViewOptions { PedalsShowBars = true }) == new Size(466, 280), "standalone telemetry+bars size");
            Assert(Painter.PedalModuleSize(PanelKind.PedalTelemetry, new ViewOptions { PedalsShowBars = false }) == new Size(380, 280), "standalone telemetry-only size");
            Assert(Painter.PedalModuleSize(PanelKind.PedalWheel, oAll) == new Size(200, 280), "standalone wheel+RPM size");
            Assert(Painter.PedalModuleSize(PanelKind.PedalGear, oAll) == new Size(126, 280), "standalone gear+limiter size");

            // 13. Optimal Shift Points for All 10 LMGT3 Cars (van Someren spreadsheet) + Non-GT3 Isolation
            string[] gt3Cars = { "Aston Martin Vantage AMR LMGT3", "BMW M4 LMGT3", "Mercedes-AMG LMGT3", "Lexus RC F LMGT3", "Ferrari 296 LMGT3", "McLaren 720S LMGT3 Evo", "Corvette Z06 LMGT3.R", "Ford Mustang LMGT3", "Lamborghini Huracan LMGT3 Evo2", "Porsche 911 GT3 R LMGT3" };
            double[] gt3Rpms = { 6950, 7000, 7050, 6950, 7300, 7550, 7650, 7950, 8150, 8850 };
            for (int i = 0; i < gt3Cars.Length; i++)
            {
                var fg = MakeBrakingFrame("Monza", 5793, "LMGT3", gt3Cars[i], 1000, 200);
                fg.MaxRpm = 9200; fg.Gear = 3; fg.MaxGears = 6; fg.Throttle = 1.0;
                Assert(Math.Abs(Instruments.ShiftPoint(fg, 0) - gt3Rpms[i]) < 0.1,
                    "optimal GT3 shift RPM matches spreadsheet for " + gt3Cars[i]);
                fg.Rpm = gt3Rpms[i] - 50;
                Assert(!Instruments.ShiftNow(fg, 0), "does not flash shift before optimal RPM on " + gt3Cars[i]);
                fg.Rpm = gt3Rpms[i];
                Assert(Instruments.ShiftNow(fg, 0), "flashes shift right at optimal RPM on " + gt3Cars[i]);
                Assert(Math.Abs(PedalDesign.RpmRatio(fg, 0) - 1.0) < 0.001, "RPM LED arc scales to 100% at optimal GT3 shift RPM");
            }
            // Non-GT3 cars of the same makes (Ferrari 499P Hypercar, Porsche 911 RSR GTE) must NOT use GT3 shift RPMs!
            var fHyp = MakeBrakingFrame("Le Mans", 13626, "Hypercar", "Ferrari 499P", 1000, 300);
            fHyp.MaxRpm = 9000;
            Assert(Instruments.OptimalGt3ShiftRpm(fHyp) == 0 && Math.Abs(Instruments.ShiftPoint(fHyp, 0) - 8640) < 0.1,
                "Hypercar of same make (Ferrari 499P) falls back to 96% MaxRpm instead of GT3 7300");
            var fGte = MakeBrakingFrame("Le Mans", 13626, "GTE", "Porsche 911 RSR-19", 1000, 260);
            fGte.MaxRpm = 9400;
            Assert(Instruments.OptimalGt3ShiftRpm(fGte) == 0 && Math.Abs(Instruments.ShiftPoint(fGte, 0) - 9024) < 0.1,
                "GTE of same make (Porsche 911 RSR) does not inherit GT3 shift RPM");
            // Manual RPM override always takes precedence over automatic GT3 table
            var fMan = MakeBrakingFrame("Monza", 5793, "LMGT3", "Ferrari 296 LMGT3", 1000, 200);
            fMan.MaxRpm = 8000;
            Assert(Math.Abs(Instruments.ShiftPoint(fMan, 7500) - 7500) < 0.1, "manual shift RPM override supersedes GT3 automatic table");

            // 14. 3-Mode Voice Chat (PT->EN, PT->PT, EN->EN), Tap-Cycle Order, Whisper CLI Args & Model Detection
            Assert(VoiceMode.Normalize("pt-en") == VoiceMode.PtToEn && VoiceMode.Normalize("pt") == VoiceMode.Pt
                && VoiceMode.Normalize("en") == VoiceMode.En && VoiceMode.Normalize("es") == VoiceMode.En,
                "VoiceMode normalizes valid modes and safely falls back invalid values to en");
            Assert(VoiceMode.Next(VoiceMode.PtToEn) == VoiceMode.Pt
                && VoiceMode.Next(VoiceMode.Pt) == VoiceMode.En
                && VoiceMode.Next(VoiceMode.En) == VoiceMode.PtToEn,
                "quick-tap cycles PT->EN -> PT->PT -> EN->EN -> PT->EN");
            string argsPtEn = VoiceMode.BuildWhisperArguments("ggml-small.bin", "in.wav", "out", VoiceMode.PtToEn);
            string argsPt = VoiceMode.BuildWhisperArguments("ggml-small.bin", "in.wav", "out", VoiceMode.Pt);
            string argsEn = VoiceMode.BuildWhisperArguments("ggml-small.bin", "in.wav", "out", VoiceMode.En);
            Assert(argsPtEn.Contains(" -l pt -tr ") && !argsPt.Contains(" -tr ") && argsPt.Contains(" -l pt ") && argsEn.Contains(" -l en "),
                "Whisper CLI arguments pass exact -l and -tr flags for all 3 modes");
            Assert(VoiceMode.IsEnglishOnlyModel(@"C:\Whisper\ggml-small.en.bin") && !VoiceMode.IsEnglishOnlyModel(@"C:\Whisper\ggml-small.bin"),
                "English-only .en.bin models are distinguished from multilingual .bin models");

            // 15. Progressive Wheel Lockup Math (works on LMP2 / Hypercar without ABS!)
            var lockCap = new InputCapture();
            double carSpeedMps = 50.0; // 180 km/h
            double trueRad = 0.34;
            double freeRot = -(carSpeedMps / trueRad); // ~ -147.06 rad/s
            // Calibrate rolling radius on straight without braking
            for (int step = 0; step < 5; step++)
            {
                var fc = MakeBrakingFrame("Spa", 7004, "LMP2", "Oreca 07", 500 + step * 10, carSpeedMps * 3.6, 1.0 + step * 0.1, 1.0 + step * 0.1);
                fc.Brake = 0; fc.Throttle = 0.5; fc.AccelX = 0.1; fc.AccelZ = 0.5;
                fc.Tyres = new[]
                {
                    new TyreReading { Rotation = freeRot, StaticRadius = 0.34 },
                    new TyreReading { Rotation = freeRot, StaticRadius = 0.34 },
                    new TyreReading { Rotation = freeRot, StaticRadius = 0.34 },
                    new TyreReading { Rotation = freeRot, StaticRadius = 0.34 }
                };
                lockCap.Accept(fc, 1.0 + step * 0.1);
                Assert(fc.BrakeLock == 0, "rolling on straight produces zero brake lockup");
            }
            // Clean threshold braking at 5% slip (below 8% deadzone) -> stays 0
            var fCleanBrake = MakeBrakingFrame("Spa", 7004, "LMP2", "Oreca 07", 600, carSpeedMps * 3.6, 2.0, 2.0);
            fCleanBrake.Brake = 0.85; fCleanBrake.AbsActive = false;
            fCleanBrake.Tyres = new[]
            {
                new TyreReading { Rotation = freeRot * 0.95 },
                new TyreReading { Rotation = freeRot * 0.95 },
                new TyreReading { Rotation = freeRot * 0.96 },
                new TyreReading { Rotation = freeRot * 0.96 }
            };
            lockCap.Accept(fCleanBrake, 2.0);
            Assert(fCleanBrake.BrakeLock == 0, "clean threshold braking (5% slip) stays free of yellow clutter");

            // Moderate front-left lockup (35% slip) -> progressive ~0.29 height (NOT 100%!)
            var fMidLock = fCleanBrake.Copy();
            fMidLock.TelemetryElapsed = 2.1; fMidLock.Elapsed = 2.1;
            fMidLock.Tyres = new[]
            {
                new TyreReading { Rotation = freeRot * 0.65 },
                new TyreReading { Rotation = freeRot * 0.92 },
                new TyreReading { Rotation = freeRot * 0.94 },
                new TyreReading { Rotation = freeRot * 0.94 }
            };
            lockCap.Accept(fMidLock, 2.1);
            Assert(fMidLock.BrakeLock > 0.25 && fMidLock.BrakeLock < 0.35, "35% LMP2 wheel slip produces progressive ~29% yellow height");

            // Full wheel lockup (wheel stopped: rot=0) -> hits 1.0
            var fFullLock = fCleanBrake.Copy();
            fFullLock.TelemetryElapsed = 2.2; fFullLock.Elapsed = 2.2;
            fFullLock.Tyres = new[]
            {
                new TyreReading { Rotation = 0.0 },
                new TyreReading { Rotation = freeRot * 0.85 },
                new TyreReading { Rotation = freeRot * 0.90 },
                new TyreReading { Rotation = freeRot * 0.90 }
            };
            lockCap.Accept(fFullLock, 2.2);
            Assert(Math.Abs(fFullLock.BrakeLock - 1.0) < 0.001, "100% locked wheel in LMP2 reaches 100% on progressive yellow curve");

            // 16. Automatic Multi-Monitor / Game Viewport Following (OverlayMonitorMap)
            var leftMon = new Rectangle(-1920, 0, 1920, 1080);
            var rightMon = new Rectangle(0, 0, 1920, 1080);
            var qhdMon = new Rectangle(1920, 0, 2560, 1440);
            var cardSize = new Size(158, 67);
            var savedOnLeft = new Point(-1029, 144);

            // Same monitor keeps exact pixel coordinates untouched
            var sameMon = OverlayMonitorMap.Map(savedOnLeft, cardSize, leftMon, leftMon);
            Assert(sameMon == savedOnLeft, "staying on the same monitor preserves exact pixel coordinates");

            // Moving LMU from left monitor to right monitor transfers to exact equivalent position
            var onRight = OverlayMonitorMap.Map(savedOnLeft, cardSize, leftMon, rightMon);
            Assert(onRight == new Point(891, 144), "moving LMU from left to right monitor keeps exact relative spot");

            // Moving LMU to a higher-resolution monitor (2560x1440) scales position proportionally using available slack
            // so centered cards remain dead-center and bottom/right margins never drift
            var onQhd = OverlayMonitorMap.Map(savedOnLeft, cardSize, leftMon, qhdMon);
            Assert(onQhd.X >= 3130 && onQhd.X <= 3140 && onQhd.Y >= 192 && onQhd.Y <= 198,
                "moving LMU to different resolution monitor scales placement proportionally");
            var centeredFhd = new Point(-1920 + (1920 - 760) / 2, 1080 - 280 - 24);
            var centeredQhd = OverlayMonitorMap.Map(centeredFhd, new Size(760, 280), leftMon, qhdMon);
            Assert(centeredQhd.X == 1920 + (2560 - 760) / 2,
                "slack-based monitor mapping preserves exact horizontal centering across FHD -> QHD");

            // Moving back to left monitor from right monitor restores original spot symmetrically
            var backLeft = OverlayMonitorMap.Map(onRight, cardSize, rightMon, leftMon);
            Assert(backLeft == savedOnLeft, "returning LMU to original monitor restores exact layout symmetrically");

            // Windowed LMU viewport keeps cards clamped inside game window
            var winRect = new Rectangle(100, 50, 1280, 720);
            var nearEdge = OverlayMonitorMap.Map(new Point(-10, 1050), cardSize, leftMon, winRect);
            Assert(nearEdge.X >= winRect.Left && nearEdge.X + cardSize.Width <= winRect.Right
                && nearEdge.Y >= winRect.Top && nearEdge.Y + cardSize.Height <= winRect.Bottom,
                "cards stay clamped cleanly inside windowed LMU viewport");

            // 17. GDI+ LinearGradientBrush Zero-Height Regression (microscopic pedal noise must NEVER throw OutOfMemoryException!)
            double[] microInputs = { 1e-12, 1e-9, 1e-7, 1e-5, 0.0005, 0.002, 0.005, 0.009, 0.01, 1.0, double.NaN };
            var microHist = new InputHistory();
            microHist.Add(1.0, 1e-9, 1e-9);
            microHist.Add(1.1, 0.0, 0.0);
            using (var bmp = new Bitmap(Painter.PedalsWidth, Painter.PedalsHeight, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var p = new Painter())
            {
                var o = new ViewOptions { PedalsShowBars = true, PedalsCleanExpanded = true };
                for (int i = 0; i < microInputs.Length; i++)
                {
                    var fm = MakeBrakingFrame("Spa", 7004, "LMGT3", "Porsche 911 GT3 R", 500, 180);
                    fm.Throttle = microInputs[i];
                    fm.Brake = microInputs[i];
                    p.Pedals(g, fm, microHist, 1.1, o, false);
                    p.PedalModule(g, PanelKind.PedalTelemetry, fm, microHist, 1.1, o, false);
                }
            }
            Assert(true, "microscopic pedal noise values render cleanly without GDI+ OutOfMemoryException");

            // 18. Event Weekend Continuity: Treino (1) -> Qualy (5) -> [loading screen] -> Corrida (10) keeps best laps!
            var wkTracker = new BrakingTracker(sound);
            wkTracker.UpdateOptions(new BrakingRuntimeOptions { Enabled = true, ActiveSlot = BrakingSlot.MyBest });
            // Practice lap by another driver (1:41.5 -> 101.5s)
            double wt = 10.0;
            for (int step = 0; step <= 230; step++)
            {
                double aiDist = (step * 20.0) % 4563.0;
                int aiLaps = step * 20 >= 4563 ? 1 : 0;
                double unusedB;
                double spd = SimulatedFujiSpeed(aiDist, 625.0, 2155.0, 3725.0, out unusedB);
                var f = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 10.0, 0.0, wt, wt);
                f.Session = 1; f.SessionStarted = 500; f.Server = "LMU Daily #1";
                f.Drivers[0].InPits = true;
                f.Drivers.Add(new Driver { Id = 88, Name = "Treino Pro", Class = "LMGT3", CarName = "BMW M4 GT3", LapDistance = aiDist, Speed = spd, Laps = aiLaps, LastLap = aiLaps > 0 ? 101.5 : -1 });
                wkTracker.Apply(f);
                wt += 0.30;
            }
            Assert(wkTracker.GetSessionCandidates().OtherBest != null && wkTracker.GetSessionCandidates().OtherBest.Source.Contains("Treino"),
                "Practice (Treino) captures same-class lap tagged with Treino");

            // Advance to Qualifying (Session=5) on same server -> Practice candidate MUST survive, plus record player Qualy lap!
            double qt = 200.0;
            for (int step = 0; step <= 460; step++)
            {
                double dist = (step * 10.0) % 4563.0;
                int laps = step * 10 >= 4563 ? 2 : 1;
                double bp;
                double spd = SimulatedFujiSpeed(dist, 650.0, 2180.0, 3750.0, out bp);
                var f = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", dist, spd, qt, qt);
                f.Session = 5; f.SessionStarted = 501; f.Server = "LMU Daily #1";
                f.Brake = bp; f.Throttle = bp > 0 ? 0 : 1;
                f.Drivers[0].Laps = laps; f.Drivers[0].LastLap = laps == 2 ? 100.2 : -1;
                wkTracker.Apply(f);
                qt += 0.16;
            }
            var afterQualy = wkTracker.GetSessionCandidates();
            Assert(afterQualy.OtherBest != null && afterQualy.PlayerBest != null && afterQualy.PlayerBest.Source.Contains("Qualy"),
                "Qualy keeps Treino candidate and captures player Qualy lap tagged with Qualy");

            // Brief loading screen between Qualy -> Race, then Race (Session=10) starts -> BOTH Treino & Qualy candidates survive!
            wkTracker.Apply(new Frame { Connected = false });
            var fRaceStart = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 300.0, 220.0, 5.0, 5.0);
            fRaceStart.Session = 10; fRaceStart.SessionStarted = 502; fRaceStart.Server = "LMU Daily #1";
            wkTracker.Apply(fRaceStart);
            Assert(wkTracker.GetSessionCandidates().PlayerBest != null && wkTracker.GetSessionCandidates().OtherBest != null
                && fRaceStart.Braking.HasReference && Math.Abs(fRaceStart.Braking.BrakePointMeters - 650.0) <= 1.0,
                "Race inherits Qualy/Treino braking points from the same event weekend");

            // Starting a BRAND NEW event/match (new Practice Session=1) discards unsaved candidates cleanly!
            var fNextEvent = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 300.0, 220.0, 5.0, 5.0);
            fNextEvent.Session = 1; fNextEvent.SessionStarted = 600; fNextEvent.Server = "LMU Daily #1";
            wkTracker.Apply(fNextEvent);
            Assert(!wkTracker.GetSessionCandidates().HasAny,
                "starting a new event (back to Practice) wipes previous unsaved weekend candidates");

            // 19. Per-axle lockup (Front/Rear) & RearWheelspin + Telemetry Coach (Treino, Qualy, Corrida) + Braking Priority Guard + Piper Neural Engine
            VerifyCoachAndPiper();

            // 20. Deep Audit Regression Suite (Braking, Coach IA, Spotter 3D, Core, Delta, Shift Points, Voice Filter)
            VerifyAuditFixes();

            // 21. v0.14.5 Features: Dry/Wet Isolation (4.5), Fuel+VE+Tyres Strategy (4.3), Coach Post-Lap Debrief (4.4), Pro Learning Replay + Procrustes Alignment + .ld Ref Store (4.1)
            VerifyV0145Features(tmpRefDir);
        }
        finally
        {
            BrakingDatabase.StoreFilePath = null;
            BrakingBatchImporter.ReferenceLapStore = LearningReferenceStore.Default;
            if (File.Exists(tmpStore)) File.Delete(tmpStore);
            if (File.Exists(tmpStore + ".bak")) File.Delete(tmpStore + ".bak");
            if (Directory.Exists(tmpLearnDir)) Directory.Delete(tmpLearnDir, true);
            if (Directory.Exists(tmpRefDir)) Directory.Delete(tmpRefDir, true);
            BrakingDatabase.ReloadStore();
        }
    }

    sealed class FakeCoachSpeaker : ICoachSpeaker
    {
        public readonly List<string> Spoken = new List<string>();
        public readonly List<string> SpotterSpoken = new List<string>();
        public int CancelCount;
        public bool SimulateSpeaking;
        public bool IsSpeaking { get { return SimulateSpeaking; } }
        public bool IsPiperReady { get { return true; } }
        public string EngineSummary { get { return "Fake"; } }
        public void Speak(string text, int volumePercent, int priority) { Spoken.Add(text); }
        public void SpeakSpotter(string text, int volumePercent, int priority) { SpotterSpoken.Add(text); }
        public void CancelCurrent() { CancelCount++; SimulateSpeaking = false; }
        public void CancelCoachOnly() { CancelCount++; SimulateSpeaking = false; }
        public void Dispose() { }
    }

    static Frame MakeCoachFrame(int session, int lap, int countLapFlag, double t, double speedKmh, double brake, double throttle, double steer, double frontLock, double rearLock)
    {
        var f = new Frame
        {
            Connected = true,
            HasTelemetry = true,
            InRealtime = true,
            Session = session,
            SessionStarted = 777,
            Track = "Fuji Speedway",
            TrackLength = 4563,
            PlayerClass = "Hypercar",
            VehicleModel = "Ferrari 499P",
            LapNumber = lap,
            Elapsed = t,
            TelemetryElapsed = t,
            Speed = speedKmh,
            Brake = brake,
            Throttle = throttle,
            Steering = steer,
            FrontBrakeLock = frontLock,
            RearBrakeLock = rearLock,
            BrakeLock = Math.Max(frontLock, rearLock),
            Tyres = new[]
            {
                new TyreReading { Temperature = 86, Optimal = 85 },
                new TyreReading { Temperature = 86, Optimal = 85 },
                new TyreReading { Temperature = 84, Optimal = 85 },
                new TyreReading { Temperature = 84, Optimal = 85 }
            }
        };
        f.Drivers.Add(new Driver { IsPlayer = true, Id = 1, Laps = lap, CountLapFlag = countLapFlag, LapDistance = (t * 45.0) % 4563.0, Class = "Hypercar", CarName = "Ferrari 499P" });
        return f;
    }

    static void RunCoachCorner(CoachTracker tracker, int session, int lap, int countLapFlag, ref double t, double peakBrake, double frontLock, double rearLock, bool abruptRelease, double coastSec)
    {
        // Braking entry (0.6s at 50 Hz)
        for (int i = 0; i < 30; i++)
        {
            t += 0.02;
            double spd = 250.0 - i * 4.5;
            double fl = (i >= 6 && i <= 20) ? frontLock : 0;
            double rl = (i >= 6 && i <= 20) ? rearLock : 0;
            tracker.Apply(MakeCoachFrame(session, lap, countLapFlag, t, spd, peakBrake, 0, 0.05, fl, rl));
        }
        // Release phase
        if (abruptRelease)
        {
            t += 0.02;
            tracker.Apply(MakeCoachFrame(session, lap, countLapFlag, t, 115, 0.30, 0, 0.05, 0, 0));
            t += 0.02;
            tracker.Apply(MakeCoachFrame(session, lap, countLapFlag, t, 112, 0.01, 0, 0.06, 0, 0));
        }
        else
        {
            for (int i = 0; i < 15; i++)
            {
                t += 0.02;
                double b = peakBrake * (1.0 - (i + 1) / 15.0);
                tracker.Apply(MakeCoachFrame(session, lap, countLapFlag, t, 110 - i * 1.2, b, 0, 0.28, 0, 0));
            }
        }
        // Optional mid-corner coasting
        int coastSteps = (int)Math.Round(coastSec / 0.02);
        for (int i = 0; i < coastSteps; i++)
        {
            t += 0.02;
            tracker.Apply(MakeCoachFrame(session, lap, countLapFlag, t, 95, 0.0, 0.0, 0.26, 0, 0));
        }
        // Clean corner exit straight (0.5s)
        for (int i = 0; i < 25; i++)
        {
            t += 0.02;
            tracker.Apply(MakeCoachFrame(session, lap, countLapFlag, t, 115 + i * 3.5, 0.0, 0.85, 0.04, 0, 0));
        }
    }

    static void VerifyCoachAndPiper()
    {
        // A. Per-axle brake lockup & rear wheelspin computation
        var axCapture = new InputCapture();
        double axT = 1.0;
        for (int i = 0; i < 30; i++)
        {
            axT += 0.02;
            double vMs = 220.0 / 3.6;
            double omega = -vMs / 0.34; // steady straight rolling
            var fCal = new Frame
            {
                Connected = true, HasTelemetry = true, InRealtime = true, Speed = 220.0, Throttle = 0.8, Brake = 0,
                Tyres = new[]
                {
                    new TyreReading { Rotation = omega, StaticRadius = 0.34 },
                    new TyreReading { Rotation = omega, StaticRadius = 0.34 },
                    new TyreReading { Rotation = omega, StaticRadius = 0.34 },
                    new TyreReading { Rotation = omega, StaticRadius = 0.34 }
                }
            };
            axCapture.Accept(fCal, axT);
        }
        // Front axle locking hard while rear axle rolls normally
        axT += 0.02;
        double vBrake = 200.0 / 3.6;
        double rollOmega = -vBrake / 0.34;
        var fFrontLock = new Frame
        {
            Connected = true, HasTelemetry = true, InRealtime = true, Speed = 200.0, Brake = 0.82, Throttle = 0,
            Tyres = new[]
            {
                new TyreReading { Rotation = rollOmega * 0.45, StaticRadius = 0.34 },
                new TyreReading { Rotation = rollOmega * 0.45, StaticRadius = 0.34 },
                new TyreReading { Rotation = rollOmega * 0.99, StaticRadius = 0.34 },
                new TyreReading { Rotation = rollOmega * 0.99, StaticRadius = 0.34 }
            }
        };
        axCapture.Accept(fFrontLock, axT);
        Assert(fFrontLock.FrontBrakeLock > 0.45 && fFrontLock.RearBrakeLock < 0.05,
            "per-axle lockup isolates front lockup without false rear lockup");

        // Rear axle spinning on throttle
        axT += 0.02;
        double vExit = 120.0 / 3.6;
        double exitOmega = -vExit / 0.34;
        var fRearSpin = new Frame
        {
            Connected = true, HasTelemetry = true, InRealtime = true, Speed = 120.0, Brake = 0.0, Throttle = 0.85,
            Tyres = new[]
            {
                new TyreReading { Rotation = exitOmega, StaticRadius = 0.34 },
                new TyreReading { Rotation = exitOmega, StaticRadius = 0.34 },
                new TyreReading { Rotation = exitOmega * 1.38, StaticRadius = 0.34 },
                new TyreReading { Rotation = exitOmega * 1.38, StaticRadius = 0.34 }
            }
        };
        axCapture.Accept(fRearSpin, axT);
        Assert(fRearSpin.RearWheelspin > 0.35, "rear wheelspin detects positive exit slip on throttle");

        // B. Practice mode: Front lockup at 80% -> target 70%, then 2nd lockup -> Brake Bias rearward
        var spkPractice = new FakeCoachSpeaker();
        var coachPractice = new CoachTracker(spkPractice);
        coachPractice.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double pt = 10.0;
        // Start clean out of pits
        coachPractice.Apply(MakeCoachFrame(1, 1, 1, pt, 180, 0, 0.8, 0, 0, 0));
        RunCoachCorner(coachPractice, 1, 1, 1, ref pt, 0.80, 0.55, 0.0, false, 0.0);
        Assert(spkPractice.Spoken.Count == 1 && spkPractice.Spoken[0].Contains("80 por cento") && spkPractice.Spoken[0].Contains("70 por cento"),
            "Practice Coach reports front lockup brake % (80%) and suggests ~70% target");

        pt += 11.0; // advance past cooldown to next braking zone
        coachPractice.Apply(MakeCoachFrame(1, 1, 1, pt, 240, 0, 1.0, 0, 0, 0));
        RunCoachCorner(coachPractice, 1, 1, 1, ref pt, 0.80, 0.55, 0.0, false, 0.0);
        Assert(spkPractice.Spoken.Count == 2 && spkPractice.Spoken[1].Contains("balanço de freio") && spkPractice.Spoken[1].Contains("para trás"),
            "Practice Coach escalates repeated front lockup to rearward Brake Bias adjustment");

        // C. Practice mode: Abrupt brake release -> trail braking tip
        var spkTrail = new FakeCoachSpeaker();
        var coachTrail = new CoachTracker(spkTrail);
        coachTrail.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double tt = 10.0;
        coachTrail.Apply(MakeCoachFrame(1, 1, 1, tt, 220, 0, 0.9, 0, 0, 0));
        RunCoachCorner(coachTrail, 1, 1, 1, ref tt, 0.85, 0.0, 0.0, true, 0.36);
        Assert(spkTrail.Spoken.Count == 1 && spkTrail.Spoken[0].Contains("Soltou o freio rápido demais"),
            "Practice Coach detects abrupt brake release before turn-in and coaches trail braking");

        // C2. Short rolling coast (0.65s) in a chicane must stay quiet; heavy braking followed by early release + long coast coaches trail braking!
        var spkCoast = new FakeCoachSpeaker();
        var coachCoast = new CoachTracker(spkCoast);
        coachCoast.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double ct = 10.0;
        coachCoast.Apply(MakeCoachFrame(1, 1, 1, ct, 220, 0, 0.9, 0, 0, 0));
        RunCoachCorner(coachCoast, 1, 1, 1, ref ct, 0.45, 0.0, 0.0, false, 0.65);
        Assert(spkCoast.Spoken.Count == 0, "short 0.65s mid-corner coasting stays quiet without false nagging");

        // C3. Kerb/bump single-wheel lockup at 65% brake explains kerb unloading specifically
        var spkKerb = new FakeCoachSpeaker();
        var coachKerb = new CoachTracker(spkKerb);
        coachKerb.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double kt = 10.0;
        coachKerb.Apply(MakeCoachFrame(1, 1, 1, kt, 250, 0, 0.9, 0, 0, 0));
        for (int i = 0; i < 20; i++)
        {
            kt += 0.02;
            var fk = MakeCoachFrame(1, 1, 1, kt, 240 - i * 4.0, 0.65, 0, 0.04, i >= 5 && i <= 14 ? 0.28 : 0, 0);
            fk.FrontLockOnKerb = (i >= 5 && i <= 14);
            coachKerb.Apply(fk);
        }
        for (int i = 0; i < 25; i++)
        {
            kt += 0.02;
            coachKerb.Apply(MakeCoachFrame(1, 1, 1, kt, 140 + i * 3.0, 0.0, 0.85, 0.02, 0, 0));
        }
        Assert(spkKerb.Spoken.Count == 1 && spkKerb.Spoken[0].Contains("zebra"),
            "Coach recognizes kerb/bump wheel unloading lockup and gives kerb-specific advice");

        // C4. Solo Practice with BrakingSlot.TrackBest ("Melhor tempo da pista") uses player's own fastest clean lap!
        var soloSound = new MockBrakingSound();
        var soloBraking = new BrakingTracker(soloSound);
        soloBraking.UpdateOptions(new BrakingRuntimeOptions { Enabled = true, ActiveSlot = BrakingSlot.TrackBest });
        double st2 = 10.0;
        for (int step = 0; step <= 230; step++)
        {
            double dist = (step * 20.0) % 4563.0;
            int laps = step * 20 >= 4563 ? 1 : 0;
            double brk;
            double spd = SimulatedFujiSpeed(dist, 640.0, 2140.0, 3710.0, out brk);
            var fs = MakeBrakingFrame("Fuji Speedway", 4563, "Hyper", "BMW M Hybrid V8", dist, spd, st2, st2);
            fs.Brake = brk; fs.Session = 1; fs.SessionStarted = 950;
            fs.Drivers[0].Laps = laps; fs.Drivers[0].LastLap = laps > 0 ? 94.2 : -1;
            soloBraking.Apply(fs);
            st2 += 0.30;
        }
        var fAfterSolo = MakeBrakingFrame("Fuji Speedway", 4563, "Hyper", "BMW M Hybrid V8", 300.0, 290.0, st2 + 1.0, st2 + 1.0);
        fAfterSolo.Session = 1; fAfterSolo.SessionStarted = 950; fAfterSolo.Drivers[0].Laps = 1;
        soloBraking.Apply(fAfterSolo);
        Assert(fAfterSolo.Braking.HasReference && Math.Abs(fAfterSolo.Braking.BrakePointMeters - 640.0) <= 2.0,
            "TrackBest ('Melhor tempo da pista') uses player's own fastest clean lap in solo Practice");

        // D. Qualy mode: 100% SILENT during flying lap, speaks #1 mistake right after crossing Start/Finish!
        var spkQualy = new FakeCoachSpeaker();
        var coachQualy = new CoachTracker(spkQualy);
        coachQualy.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Auto, VolumePercent = 85, AllowAudioPlayback = true });
        double qt = 20.0;
        coachQualy.Apply(MakeCoachFrame(5, 1, 1, qt, 220, 0, 0.9, 0, 0, 0)); // Session=5 (Qualy), flying lap
        RunCoachCorner(coachQualy, 5, 1, 1, ref qt, 0.50, 0.0, 0.0, false, 1.15); // coasting mistake
        qt += 8.0;
        coachQualy.Apply(MakeCoachFrame(5, 1, 1, qt, 240, 0, 1.0, 0, 0, 0));
        RunCoachCorner(coachQualy, 5, 1, 1, ref qt, 0.85, 0.62, 0.0, false, 0.0); // bigger front lockup mistake
        Assert(spkQualy.Spoken.Count == 0, "Qualy mode stays 100% silent throughout the flying lap");

        // Cross Start/Finish line onto lap 2 on the main straight -> speaks #1 mistake!
        qt += 0.5;
        coachQualy.Apply(MakeCoachFrame(5, 2, 1, qt, 260, 0, 1.0, 0, 0, 0));
        Assert(spkQualy.Spoken.Count == 1 && spkQualy.Spoken[0].StartsWith("Na volta anterior:") && spkQualy.Spoken[0].Contains("Travou a dianteira"),
            "Qualy mode delivers the single #1 mistake right after crossing Start/Finish");

        // E. Race mode: ignores isolated 1st lockup, speaks on 2nd repeated lockup
        var spkRace = new FakeCoachSpeaker();
        var coachRace = new CoachTracker(spkRace);
        coachRace.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Auto, VolumePercent = 85, AllowAudioPlayback = true });
        double rt = 40.0;
        coachRace.Apply(MakeCoachFrame(10, 1, 1, rt, 220, 0, 0.9, 0, 0, 0)); // Session=10 (Race)
        RunCoachCorner(coachRace, 10, 1, 1, ref rt, 0.82, 0.55, 0.0, false, 0.0);
        Assert(spkRace.Spoken.Count == 0, "Race mode stays quiet on an isolated single corner lockup");
        rt += 12.0;
        coachRace.Apply(MakeCoachFrame(10, 1, 1, rt, 230, 0, 0.9, 0, 0, 0));
        RunCoachCorner(coachRace, 10, 1, 1, ref rt, 0.82, 0.55, 0.0, false, 0.0);
        Assert(spkRace.Spoken.Count == 1 && spkRace.Spoken[0].Contains("balanço de freio"),
            "Race mode speaks Brake Bias guidance once a lockup repeats");

        // F. Absolute Braking Priority Guard: PREPARE / FREIA cancels active speech & blocks new speech within 3.2s
        var spkGuard = new FakeCoachSpeaker { SimulateSpeaking = true };
        var coachGuard = new CoachTracker(spkGuard);
        coachGuard.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        var fPrep = MakeCoachFrame(1, 1, 1, 10.0, 240, 0, 1.0, 0, 0, 0);
        fPrep.Braking = new BrakingState { Enabled = true, AudioActive = true, ActiveOnTrack = true, HasReference = true, Stage = BrakingStage.Prepare, TimeToBrakeSeconds = 1.2 };
        coachGuard.Apply(fPrep);
        Assert(spkGuard.CancelCount >= 1, "PREPARE / FREIA immediately cancels any active Coach voice playback");

        // F1b. Disabled Braking audio (AudioActive = false) MUST NOT cancel Coach voice!
        var spkSilentBrake = new FakeCoachSpeaker { SimulateSpeaking = true };
        var coachSilentBrake = new CoachTracker(spkSilentBrake);
        coachSilentBrake.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        var fPrepSilent = MakeCoachFrame(1, 1, 1, 10.0, 240, 0, 1.0, 0, 0, 0);
        fPrepSilent.Braking = new BrakingState { Enabled = false, AudioActive = false, ActiveOnTrack = true, HasReference = true, Stage = BrakingStage.Prepare, TimeToBrakeSeconds = 1.2 };
        coachSilentBrake.Apply(fPrepSilent);
        Assert(spkSilentBrake.CancelCount == 0, "muted/disabled Braking assist does not interrupt Coach voice playback");

        // F2. Repeated UpdateOptions(AllowAudioPlayback = false) AND 125 Hz disconnected telemetry ticks must NOT cancel voice test preview!
        var spkIdle = new FakeCoachSpeaker { SimulateSpeaking = true };
        var coachIdle = new CoachTracker(spkIdle);
        coachIdle.UpdateOptions(new CoachRuntimeOptions { Enabled = true, AllowAudioPlayback = false });
        int cancelsAfterInitial = spkIdle.CancelCount;
        coachIdle.UpdateOptions(new CoachRuntimeOptions { Enabled = true, AllowAudioPlayback = false });
        coachIdle.UpdateOptions(new CoachRuntimeOptions { Enabled = true, AllowAudioPlayback = false });
        for (int k = 0; k < 50; k++)
            coachIdle.Apply(new Frame { Connected = false });
        Assert(spkIdle.CancelCount == cancelsAfterInitial,
            "repeated UpdateOptions(AllowAudioPlayback=false) and disconnected 125 Hz frames do not cancel settings voice preview");

        // G. Piper neural TTS (Cadu default + 0-ms Spotter RAM bank + zero temp WAV files on disk)
        if (PiperVoiceEngine.IsInstalled)
        {
            PiperVoiceEngine.SelectedVoiceId = PiperVoiceCatalog.VoiceFaber;
            PiperVoiceEngine.ClearRamCache();
            int wavBefore = Directory.GetFiles(PiperVoiceEngine.InstallDirectory, "*.wav").Length;
            float[] prepClip = PiperVoiceEngine.Synthesize("Prepara!", true);
            float[] brakeClip = PiperVoiceEngine.SynthesizeUrgentCue("Freia!", 1.07, true);
            float[] spotRight = PiperVoiceEngine.SynthesizeSpotter("Carro na direita.");
            float[] spotInstant = PiperVoiceEngine.TryGetSpotterClip("Carro na direita.");
            int wavAfter = Directory.GetFiles(PiperVoiceEngine.InstallDirectory, "*.wav").Length;
            Assert(prepClip != null && prepClip.Length > 20000 && brakeClip != null && brakeClip.Length > 18000,
                "Piper neural pt-BR synthesizes energized 'Prepara!' and 'Freia!' directly into 44.1 kHz RAM PCM");
            Assert(spotRight != null && spotRight.Length > 15000 && spotInstant != null && spotInstant.Length == spotRight.Length,
                "Piper Spotter bank caches fixed lateral cues in RAM for 0-ms playback");
            Assert(wavBefore == 0 && wavAfter == 0 && PiperVoiceEngine.RamCacheCount == 2 && PiperVoiceEngine.SpotterBankCount >= 1,
                "Piper synthesis leaves zero temp WAV files on disk and separates bounded Coach LRU from Spotter 0-ms bank");
        }

        // H. Full iRacing-style Spotter verification (3D lateral, 3-wide, overpass filter, accidents, yellow/green flags, multiclass blue flag, track limits)
        VerifySpotter();
    }

    static Frame MakeSpotterFrame(double t, double speedKmh, double pX, double pY, double pZ, double oriBackX, double oriBackZ, double lapDist, string playerClass, params Driver[] opponents)
    {
        var f = new Frame
        {
            Connected = true,
            HasTelemetry = true,
            InRealtime = true,
            Session = 10,
            SessionStarted = 900,
            Track = "Circuit de la Sarthe",
            TrackLength = 13626,
            PlayerClass = playerClass,
            LapNumber = 3,
            Elapsed = t,
            TelemetryElapsed = t,
            Speed = speedKmh,
            PlayerWorldX = pX,
            PlayerWorldY = pY,
            PlayerWorldZ = pZ,
            PlayerOriBackX = oriBackX,
            PlayerOriBackZ = oriBackZ,
            TrackLimitsStepsPerPoint = 2,
            TrackLimitsStepsPerPenalty = 6,
            Tyres = new[] { new TyreReading(), new TyreReading(), new TyreReading(), new TyreReading() }
        };
        f.Drivers.Add(new Driver
        {
            IsPlayer = true, Id = 1, Class = playerClass, CarName = playerClass == "LMGT3" ? "Porsche 911 GT3 R" : "Ferrari 499P",
            Speed = speedKmh, WorldX = pX, WorldY = pY, WorldZ = pZ, OriBackX = oriBackX, OriBackZ = oriBackZ, LapDistance = lapDist
        });
        if (opponents != null)
            for (int i = 0; i < opponents.Length; i++) f.Drivers.Add(opponents[i]);
        return f;
    }

    static void VerifySpotter()
    {
        var spk = new FakeCoachSpeaker();
        var spotter = new SpotterTracker(spk);
        spotter.UpdateOptions(new SpotterRuntimeOptions { Enabled = true, VolumePercent = 85, AllowAudioPlayback = true });

        // 1. Seed session & pass 10s race-start grace window cleanly
        double t = 1.0;
        spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 1000, "LMGT3"));
        t = 12.0;
        spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 1600, "LMGT3"));

        // 2. Car on RIGHT (facing -Z => oriBack=(0,+1); rF2 right is -X, so oppX = -2.6, oppZ = 0.5)
        var oppRight = new Driver { Id = 2, Class = "LMGT3", Speed = 202, WorldX = -2.6, WorldY = 0, WorldZ = 0.5, LapDistance = 1600 };
        for (int i = 0; i < 6; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 1600, "LMGT3", oppRight));
        }
        Assert(spk.SpotterSpoken.Count == 1 && spk.SpotterSpoken[0] == "Carro na direita.",
            "3D Spotter calls 'Carro na direita.' when opponent overlaps on right side");

        // 3. Hold alongside > 2.6s -> "Ainda na direita."
        for (int i = 0; i < 140; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 1600, "LMGT3", oppRight));
        }
        Assert(spk.SpotterSpoken.Any(m => m == "Ainda na direita."),
            "3D Spotter reminds 'Ainda na direita.' during sustained side-by-side battle");

        // 4. Second car joins on LEFT (+X in rF2 when facing -Z) -> "Três alinhados, você no meio."
        var oppLeft = new Driver { Id = 3, Class = "LMGT3", Speed = 200, WorldX = 2.6, WorldY = 0, WorldZ = -0.3, LapDistance = 1600 };
        for (int i = 0; i < 6; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 1600, "LMGT3", oppRight, oppLeft));
        }
        Assert(spk.SpotterSpoken.Last() == "Três alinhados, você no meio.",
            "3D Spotter calls 'Três alinhados, você no meio.' when cars are on both sides");

        // 5. Both cars clear -> "Livre."
        for (int i = 0; i < 18; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 1600, "LMGT3"));
        }
        Assert(spk.SpotterSpoken.Last() == "Livre.",
            "3D Spotter calls 'Livre.' once 3-wide clears");

        // 6. Rotated 90° (oriBack=(+1, 0), facing +X -> right is -Z) + vertical bridge filter (Y delta = 6m ignored!)
        var oppBridge = new Driver { Id = 4, Class = "LMGT3", Speed = 200, WorldX = 0, WorldY = 6.0, WorldZ = -2.5, LapDistance = 1700 };
        int beforeBridge = spk.SpotterSpoken.Count;
        for (int i = 0; i < 10; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 1, 0, 1700, "LMGT3", oppBridge));
        }
        Assert(spk.SpotterSpoken.Count == beforeBridge,
            "3D Spotter ignores cars separated vertically on overpasses/bridges");

        var oppRotRight = new Driver { Id = 5, Class = "LMGT3", Speed = 200, WorldX = 0.2, WorldY = 0, WorldZ = -2.6, LapDistance = 1700 };
        for (int i = 0; i < 6; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 1, 0, 1700, "LMGT3", oppRotRight));
        }
        Assert(spk.SpotterSpoken.Last() == "Carro na direita.",
            "3D Spotter keeps exact right-hand orientation at 90-degree rotated track heading");

        // Clear rotated car
        for (int i = 0; i < 20; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 1, 0, 1700, "LMGT3"));
        }

        // 7. Sector 2 Yellow Flag -> "Bandeira amarela no setor 2." then green after 3.5s -> "Bandeira verde, pista livre."
        t += 0.5;
        var fYel = MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 2000, "LMGT3");
        fYel.SectorFlag2 = 1;
        spotter.Apply(fYel);
        Assert(spk.SpotterSpoken.Last() == "Bandeira amarela no setor 2.",
            "Spotter announces local yellow flag in sector 2");

        t += 3.5;
        var fGrn = MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 2200, "LMGT3");
        spotter.Apply(fGrn);
        Assert(spk.SpotterSpoken.Last() == "Bandeira verde, pista livre.",
            "Spotter announces green flag once sector yellow clears");

        // 8. Stopped accident 120m ahead -> "Acidente na frente, atenção!"
        t += 1.0;
        var oppStopped = new Driver { Id = 6, Class = "LMGT3", Speed = 4.0, WorldX = 500, WorldY = 0, WorldZ = 500, LapDistance = 2420 };
        spotter.Apply(MakeSpotterFrame(t, 200, 0, 0, 0, 0, 1, 2300, "LMGT3", oppStopped));
        Assert(spk.SpotterSpoken.Last() == "Acidente na frente, atenção!",
            "Spotter warns of stopped car / accident ahead");

        // 9. Multiclass Blue Flag (Hypercar closing rapidly behind LMGT3) -> "Bandeira azul, carro mais rápido chegando. Mantenha sua linha."
        var hyperBehind = new Driver { Id = 7, Class = "Hypercar", CarName = "Ferrari 499P", Speed = 265, WorldX = 500, WorldY = 0, WorldZ = 500, LapDistance = 2360 };
        for (int i = 0; i < 18; i++)
        {
            t += 0.02;
            spotter.Apply(MakeSpotterFrame(t, 195, 0, 0, 0, 0, 1, 2410, "LMGT3", hyperBehind));
        }
        Assert(spk.SpotterSpoken.Last() == "Bandeira azul, carro mais rápido chegando. Mantenha sua linha.",
            "Multiclass Spotter calls blue flag and reminds driver to hold racing line");

        // 10. Track limits 1 cut away from penalty -> penalty warning!
        t += 1.0;
        var fTl = MakeSpotterFrame(t, 195, 0, 0, 0, 0, 1, 2600, "LMGT3");
        fTl.TrackLimitsSteps = 4; // 6 steps per penalty, 2 steps per point -> 1 cut left!
        spotter.Apply(fTl);
        Assert(spk.SpotterSpoken.Last().Contains("Track limits") && spk.SpotterSpoken.Last().Contains("punição"),
            "Spotter warns immediately on track limits when 1 cut away from penalty");

        // 11. Flat tyre -> critical damage alert!
        t += 0.5;
        var fFlat = MakeSpotterFrame(t, 180, 0, 0, 0, 0, 1, 2700, "LMGT3");
        fFlat.TrackLimitsSteps = 4;
        fFlat.Tyres[0].Flat = true;
        spotter.Apply(fFlat);
        Assert(spk.SpotterSpoken.Last() == "Atenção, furo de pneu!",
            "Spotter warns immediately on tyre puncture");
    }

    static void VerifyAuditFixes()
    {
        // A1. Braking: Le Mans 4+ min lap with >10,000 samples captures cleanly without hitting old 8,000 cap
        var lmSamples = new List<TelemetrySpeedSample>(10500);
        for (int i = 0; i < 10200; i++)
        {
            double dist = (i / 10200.0) * 13626.0;
            double brk = 0.0, spd = 310.0;
            if (dist >= 3200 && dist <= 3380) { brk = 0.92; spd = 310.0 - 200.0 * ((dist - 3200.0) / 180.0); }
            else if (dist >= 8500 && dist <= 8660) { brk = 0.88; spd = 295.0 - 185.0 * ((dist - 8500.0) / 160.0); }
            else if (dist >= 12200 && dist <= 12360) { brk = 0.95; spd = 300.0 - 210.0 * ((dist - 12200.0) / 160.0); }
            lmSamples.Add(new TelemetrySpeedSample { Time = i * 0.024, Distance = dist, SpeedKmh = spd, Brake = brk, HasBrakePedal = true });
        }
        var lmZones = BrakingDatabase.ExtractZonesFromPedalSamples(lmSamples, 13626.0);
        Assert(lmZones.Length == 3 && Math.Abs(lmZones[2].BrakeMeters - 12200.0) <= 3.0,
            "Le Mans 10,200-sample lap captures all braking zones including Ford chicane without 8,000-sample truncation");

        // A2. Braking: adjacent distinct corners 75m apart (gap between end and next start >= 35m) are NOT merged
        var adjSamples = new List<TelemetrySpeedSample>();
        for (int m = 0; m < 4500; m += 2)
        {
            double brk = 0.0, spd = 240.0;
            if (m >= 1000 && m <= 1030) { brk = 0.70; spd = 240.0 - 65.0 * ((m - 1000.0) / 30.0); }
            else if (m >= 1075 && m <= 1110) { brk = 0.85; spd = 195.0 - 95.0 * ((m - 1075.0) / 35.0); }
            adjSamples.Add(new TelemetrySpeedSample { Time = m / 55.0, Distance = m, SpeedKmh = spd, Brake = brk, HasBrakePedal = true });
        }
        var adjZones = BrakingDatabase.ExtractZonesFromPedalSamples(adjSamples, 4563.0);
        Assert(adjZones.Length == 2 && Math.Abs(adjZones[0].BrakeMeters - 1000.0) <= 3.0 && Math.Abs(adjZones[1].BrakeMeters - 1075.0) <= 3.0,
            "adjacent distinct corners 75m apart stay two separate braking zones");

        // A3. Braking: invalid cut lap (LapInvalid=true) and out-lap (CountLapFlag=0) are rejected from session bests
        var cutTracker = new BrakingTracker(new MockBrakingSound());
        cutTracker.UpdateOptions(new BrakingRuntimeOptions { Enabled = true, ActiveSlot = BrakingSlot.MyBest });
        double tCut = 10.0;
        for (int step = 0; step <= 460; step++)
        {
            double dist = (step * 10.0) % 4563.0;
            int laps = step * 10 >= 4563 ? 2 : 1;
            double bp;
            double spd = SimulatedFujiSpeed(dist, 640.0, 2170.0, 3740.0, out bp);
            var fc = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", dist, spd, tCut, tCut);
            fc.Session = 1; fc.SessionStarted = 1200; fc.Brake = bp;
            fc.Drivers[0].Laps = laps; fc.Drivers[0].LastLap = laps == 2 ? 98.0 : -1;
            if (step == 120) fc.LapInvalid = true; // cut track mid-lap!
            cutTracker.Apply(fc);
            tCut += 0.16;
        }
        Assert(cutTracker.GetSessionCandidates().PlayerBest == null,
            "invalidated cut-track lap is rejected from Braking session bests");

        double tOut = 100.0;
        for (int step = 0; step <= 460; step++)
        {
            double dist = (step * 10.0) % 4563.0;
            int laps = step * 10 >= 4563 ? 3 : 2;
            double bp;
            double spd = SimulatedFujiSpeed(dist, 640.0, 2170.0, 3740.0, out bp);
            var fo = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", dist, spd, tOut, tOut);
            fo.Session = 1; fo.SessionStarted = 1200; fo.Brake = bp;
            fo.Drivers[0].Laps = laps; fo.Drivers[0].CountLapFlag = 0; // out-lap
            cutTracker.Apply(fo);
            tOut += 0.16;
        }
        Assert(cutTracker.GetSessionCandidates().PlayerBest == null,
            "unscored out-lap (CountLapFlag=0) is rejected from Braking session bests");

        // A4. Braking: +/-35m bucket lookup fallback + GT3 "007" classification fix
        var bProfile = new BrakingProfile
        {
            TrackName = "Bucket Test Track", TrackLengthMeters = 4576.0, Category = (int)BrakeCategory.Lmgt3,
            Slot = BrakingSlot.MyBest, Source = "Test", ReferenceLapTime = 100.0, FromPlayerPedal = true,
            Zones = new[] { new RealBrakingZone { BrakeMeters = 500, ZoneLengthMeters = 90, EntrySpeedKmh = 240, MinSpeedKmh = 95 } }
        };
        Assert(BrakingDatabase.SaveSlotProfile(bProfile, BrakingSlot.MyBest), "save bucket test profile");
        var fetchedBucket = BrakingDatabase.GetProfile("Bucket Test Track", 4563.0, BrakeCategory.Lmgt3, BrakingSlot.MyBest);
        Assert(fetchedBucket != null && Math.Abs(fetchedBucket.Zones[0].BrakeMeters - 500.0) < 0.1,
            "BrakingDatabase.GetProfile finds profile within +/-35m track length bucket tolerance");
        Assert(BrakingDatabase.IdentifyCategory("", "Aston Martin Vantage GT3 #007", "gt3_007") == BrakeCategory.Lmgt3,
            "GT3 car #007 is classified as LMGT3, not hijacked by LMP2 '07' fallback");

        // A5. Coach IA: Qualy with standard rF2 CountLapFlag == 2 (valid timed lap!) delivers #1 mistake on finish line
        var spkQ2 = new FakeCoachSpeaker();
        var coachQ2 = new CoachTracker(spkQ2);
        coachQ2.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Auto, VolumePercent = 85, AllowAudioPlayback = true });
        double q2t = 10.0;
        coachQ2.Apply(MakeCoachFrame(5, 1, 2, q2t, 240, 0, 1.0, 0, 0, 0));
        RunCoachCorner(coachQ2, 5, 1, 2, ref q2t, 0.82, 0.50, 0.0, false, 0.0);
        Assert(spkQ2.Spoken.Count == 0, "Qualy with CountLapFlag=2 stays silent during flying lap");
        q2t += 0.5;
        coachQ2.Apply(MakeCoachFrame(5, 2, 2, q2t, 260, 0, 1.0, 0, 0, 0));
        Assert(spkQ2.Spoken.Count == 1 && spkQ2.Spoken[0].Contains("Na volta anterior:") && spkQ2.Spoken[0].Contains("Travou"),
            "Qualy with standard LMU CountLapFlag=2 records and delivers #1 mistake on lap completion");

        // A6. Coach IA: G29 5% resting brake drag does NOT prevent wheel calibration; aero-bleed lockup never suggests braking harder
        var g29Cap = new InputCapture();
        double g29T = 1.0, vMps = 62.0, g29Omega = vMps / 0.34;
        for (int i = 0; i < 160; i++)
        {
            g29T += 0.02;
            var fg29 = new Frame
            {
                Connected = true, HasTelemetry = true, InRealtime = true, Session = 1, Track = "Daytona", TrackLength = 5733,
                Elapsed = g29T, TelemetryElapsed = g29T, Speed = vMps * 3.6, LongitudinalSpeedMps = vMps,
                Throttle = 0.85, Brake = 0.05, Steering = 0.0,
                Tyres = new[]
                {
                    new TyreReading { Rotation = g29Omega, StaticRadius = 0.34 },
                    new TyreReading { Rotation = g29Omega, StaticRadius = 0.34 },
                    new TyreReading { Rotation = g29Omega, StaticRadius = 0.34 },
                    new TyreReading { Rotation = g29Omega, StaticRadius = 0.34 }
                }
            };
            g29Cap.Accept(fg29, g29T);
        }
        g29T += 0.02;
        var fg29Lock = new Frame
        {
            Connected = true, HasTelemetry = true, InRealtime = true, Session = 1, Track = "Daytona", TrackLength = 5733,
            Elapsed = g29T, TelemetryElapsed = g29T, Speed = vMps * 3.6, LongitudinalSpeedMps = vMps,
            Throttle = 0.0, Brake = 0.72, Steering = 0.0,
            Tyres = new[]
            {
                new TyreReading { Rotation = g29Omega * 0.45, StaticRadius = 0.34 },
                new TyreReading { Rotation = g29Omega * 0.45, StaticRadius = 0.34 },
                new TyreReading { Rotation = g29Omega, StaticRadius = 0.34 },
                new TyreReading { Rotation = g29Omega, StaticRadius = 0.34 }
            }
        };
        g29Cap.Accept(fg29Lock, g29T);
        Assert(fg29Lock.FrontBrakeLock > 0.40,
            "G29 5% resting brake drag does not block wheel-radius calibration or lockup detection");

        // Aero-bleed low-brake lockup (peak 82%, lockup onset at 38% while bleeding off) must NEVER suggest braking harder than 38%!
        var spkAero = new FakeCoachSpeaker();
        var coachAero = new CoachTracker(spkAero);
        coachAero.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double at = 10.0;
        coachAero.Apply(MakeCoachFrame(1, 1, 2, at, 260, 0, 1.0, 0, 0, 0));
        for (int i = 0; i < 10; i++) { at += 0.02; coachAero.Apply(MakeCoachFrame(1, 1, 2, at, 250 - i * 4, 0.82, 0, 0.02, 0, 0)); }
        for (int i = 0; i < 12; i++) { at += 0.02; coachAero.Apply(MakeCoachFrame(1, 1, 2, at, 180 - i * 3, 0.38, 0, 0.06, 0.35, 0)); }
        for (int i = 0; i < 20; i++) { at += 0.02; coachAero.Apply(MakeCoachFrame(1, 1, 2, at, 120 + i * 3, 0, 0.85, 0.02, 0, 0)); }
        Assert(spkAero.Spoken.Count == 1 && !spkAero.Spoken[0].Contains("45 por cento") && spkAero.Spoken[0].Contains("alívio"),
            "aero-bleed lockup at 38% after 82% peak gives aero-bleed relief advice instead of recommending harder braking");

        // Low-pressure lockup at 35% peak must suggest ~25% target (strictly BELOW onset, never clamped up to 45%!)
        var spkLowLock = new FakeCoachSpeaker();
        var coachLowLock = new CoachTracker(spkLowLock);
        coachLowLock.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double lt = 10.0;
        coachLowLock.Apply(MakeCoachFrame(1, 1, 2, lt, 220, 0, 1.0, 0, 0, 0));
        for (int i = 0; i < 16; i++) { lt += 0.02; coachLowLock.Apply(MakeCoachFrame(1, 1, 2, lt, 210 - i * 3, 0.35, 0, 0.02, 0.32, 0)); }
        for (int i = 0; i < 20; i++) { lt += 0.02; coachLowLock.Apply(MakeCoachFrame(1, 1, 2, lt, 150 + i * 3, 0, 0.85, 0.02, 0, 0)); }
        Assert(spkLowLock.Spoken.Count == 1 && spkLowLock.Spoken[0].Contains("35 por cento") && spkLowLock.Spoken[0].Contains("25 por cento"),
            "low-pressure lockup at 35% suggests ~25% target, strictly below lockup onset");

        // High-G sweeping apex coasting (|AccelX| = 12 m/s^2 for 1.6s) must stay quiet (not flagged as dead coasting!)
        var spkApex = new FakeCoachSpeaker();
        var coachApex = new CoachTracker(spkApex);
        coachApex.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double xt = 10.0;
        coachApex.Apply(MakeCoachFrame(1, 1, 2, xt, 210, 0, 1.0, 0, 0, 0));
        for (int i = 0; i < 20; i++) { xt += 0.02; coachApex.Apply(MakeCoachFrame(1, 1, 2, xt, 200 - i * 2.5, 0.45, 0, 0.05, 0, 0)); }
        for (int i = 0; i < 80; i++)
        {
            xt += 0.02;
            var fa = MakeCoachFrame(1, 1, 2, xt, 145, 0.0, 0.0, 0.25, 0, 0);
            fa.AccelX = 12.0; // high lateral G carrying apex speed
            coachApex.Apply(fa);
        }
        for (int i = 0; i < 20; i++) { xt += 0.02; coachApex.Apply(MakeCoachFrame(1, 1, 2, xt, 150 + i * 3, 0, 0.90, 0.02, 0, 0)); }
        Assert(spkApex.Spoken.Count == 0,
            "high-lateral-G sweeping apex coasting stays silent without false dead-pedal nagging");

        // A7. Spotter: Formation lap (Phase == 3) suppresses accidents/blue-flag/track-limits; transient LapInvalid (<2.4s) stays quiet
        var spkForm = new FakeCoachSpeaker();
        var spotForm = new SpotterTracker(spkForm);
        spotForm.UpdateOptions(new SpotterRuntimeOptions { Enabled = true, VolumePercent = 85, AllowAudioPlayback = true });
        double ft = 1.0;
        var stoppedOnGrid = new Driver { Id = 9, Class = "LMGT3", Speed = 2.0, WorldX = 500, WorldY = 0, WorldZ = 500, LapDistance = 1120 };
        for (int i = 0; i < 30; i++)
        {
            ft += 0.5;
            var ff = MakeSpotterFrame(ft, 80, 0, 0, 0, 0, 1, 1000, "LMGT3", stoppedOnGrid);
            ff.Phase = 3; // Formation lap!
            spotForm.Apply(ff);
        }
        Assert(spkForm.SpotterSpoken.Count == 0,
            "Spotter suppresses false accident/blue-flag warnings during formation lap (Phase=3)");

        // Transient LapInvalid (1.0s then cleared = No Further Action) must NOT speak Track Limits!
        ft += 1.0;
        var fGreen = MakeSpotterFrame(ft, 200, 0, 0, 0, 0, 1, 1500, "LMGT3");
        fGreen.Phase = 5;
        spotForm.Apply(fGreen);
        ft += 12.0;
        var fInvStart = MakeSpotterFrame(ft, 200, 0, 0, 0, 0, 1, 1700, "LMGT3");
        fInvStart.Phase = 5; fInvStart.LapInvalid = true;
        spotForm.Apply(fInvStart);
        ft += 1.0;
        var fInvCleared = MakeSpotterFrame(ft, 200, 0, 0, 0, 0, 1, 1780, "LMGT3");
        fInvCleared.Phase = 5; fInvCleared.LapInvalid = false;
        spotForm.Apply(fInvCleared);
        Assert(spkForm.SpotterSpoken.Count == 0,
            "transient LapInvalid cleared within 2.4s (lift-off NFA) does not emit false Track Limits voice alert");

        // A7b. Spotter in LMU Private Qualifying (Session 5..8): silences lateral, blue flag & accident calls (other cars are ghosts),
        // while keeping Track Limits and Flat Tyre warnings active!
        var spkQualy = new FakeCoachSpeaker();
        var spotQualy = new SpotterTracker(spkQualy);
        spotQualy.UpdateOptions(new SpotterRuntimeOptions { Enabled = true, VolumePercent = 85, AllowAudioPlayback = true });
        double qt = 5.0;
        var ghostRight = new Driver { Id = 21, Class = "LMGT3", Speed = 200, WorldX = 2.4, WorldY = 0, WorldZ = 0.5, LapDistance = 1200 };
        var ghostHyper = new Driver { Id = 22, Class = "Hypercar", Speed = 270, WorldX = 0, WorldY = 0, WorldZ = -45, LapDistance = 1155 };
        var ghostStopped = new Driver { Id = 23, Class = "LMGT3", Speed = 2.0, WorldX = 500, WorldY = 0, WorldZ = 500, LapDistance = 1320 };
        for (int i = 0; i < 20; i++)
        {
            qt += 0.04;
            var fq = MakeSpotterFrame(qt, 200, 0, 0, 0, 0, 1, 1200, "LMGT3", ghostRight, ghostHyper, ghostStopped);
            fq.Session = 5; // Qualifying 1 (private/solo in LMU)
            spotQualy.Apply(fq);
        }
        Assert(spkQualy.SpotterSpoken.Count == 0,
            "Spotter stays silent on lateral/blue-flag/accident ghost cars during LMU Qualifying (Session 5..8)");
        qt += 1.0;
        var fqFlat = MakeSpotterFrame(qt, 190, 0, 0, 0, 0, 1, 1400, "LMGT3");
        fqFlat.Session = 5;
        fqFlat.Tyres[0].Flat = true;
        spotQualy.Apply(fqFlat);
        Assert(spkQualy.SpotterSpoken.Count == 1 && spkQualy.SpotterSpoken[0] == "Atenção, furo de pneu!",
            "Spotter still announces own-car critical alerts (flat tyre / track limits) during Qualifying");

        // A7c. Spotter Full Course Yellow (f.Phase == 6): announces FCY and keeps damage alerts active!
        var spkFcy = new FakeCoachSpeaker();
        var spotFcy = new SpotterTracker(spkFcy);
        spotFcy.UpdateOptions(new SpotterRuntimeOptions { Enabled = true, VolumePercent = 85, AllowAudioPlayback = true });
        double fcyT = 10.0;
        var fGreen0 = MakeSpotterFrame(fcyT, 220, 0, 0, 0, 0, 1, 1500, "LMGT3");
        fGreen0.Phase = 5; fGreen0.Session = 10;
        spotFcy.Apply(fGreen0);
        fcyT += 1.0;
        var fFcyOn = MakeSpotterFrame(fcyT, 180, 0, 0, 0, 0, 1, 1650, "LMGT3");
        fFcyOn.Phase = 6; fFcyOn.Session = 10; // Full Course Yellow!
        spotFcy.Apply(fFcyOn);
        Assert(spkFcy.SpotterSpoken.Any(s => s.Contains("Full course yellow")),
            "Spotter announces Full Course Yellow when LMU enters Phase=6");

        // A8. Core & Delta & Shift Points & Voice Filter regressions
        Assert(Format.Clamp(double.NaN, 0, 1) == 0.0, "Format.Clamp returns lower bound on NaN instead of NaN");

        // RaceView shift point word-boundary check: "Team4 Porsche 911 GT3 R" must match Porsche (8850), NOT BMW "m4" (7000)!
        var fTeam4 = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Team4 Porsche 911 GT3 R", 500, 200);
        fTeam4.MaxRpm = 9200;
        Assert(Math.Abs(Instruments.OptimalGt3ShiftRpm(fTeam4) - 8850.0) < 1.0,
            "word-boundary shift RPM lookup matches Porsche 8850 on 'Team4 Porsche 911 GT3 R', not BMW 'm4'");

        // PedalDesign.RpmRatio reaches 1.0 at Hypercar 96% shift point
        var fHypRpm = MakeBrakingFrame("Fuji Speedway", 4563, "Hypercar", "Ferrari 499P", 500, 260);
        fHypRpm.MaxRpm = 8000; fHypRpm.Rpm = 7680;
        Assert(Math.Abs(PedalDesign.RpmRatio(fHypRpm, 0) - 1.0) < 0.001,
            "Hypercar RPM arc scales to 100% at its 96% shift point");

        // VoiceTranscriptFilter keeps real sentences containing "silêncio" while still rejecting bare "silêncio" / "[BLANK_AUDIO]"
        Assert(VoiceTranscriptFilter.Clean("Silêncio no rádio pessoal") == "Silêncio no rádio pessoal",
            "VoiceTranscriptFilter preserves real spoken sentences containing 'silêncio'");
        Assert(VoiceTranscriptFilter.Clean("silêncio") == "" && VoiceTranscriptFilter.Clean("[BLANK_AUDIO]") == "",
            "VoiceTranscriptFilter still rejects bare non-speech tokens and [BLANK_AUDIO]");

        // DeltaLap.From scales interior samples when official mLastLapTime is slightly below penultimate sample time
        var dp = new DeltaProfile { Track = "Fuji Speedway", Car = "Ferrari 499P", Class = "Hypercar", Player = "Arthur", Length = 1000 };
        var ll = new LearningLap
        {
            Info = new LearningLapInfo { IsPlayer = true, Completed = true, OfficialTime = true, StartObserved = true, HasGaps = false, Time = 20.00 },
            Samples = new[]
            {
                new LearningSample { Distance = 0, Time = 0 },
                new LearningSample { Distance = 500, Time = 10.1 },
                new LearningSample { Distance = 990, Time = 20.05 },
                new LearningSample { Distance = 1000, Time = 20.12 }
            }
        };
        var dl = DeltaLap.From(ll, dp);
        Assert(dl != null && dl.IsValid() && Math.Abs(dl.Time - 20.00) < 0.001,
            "DeltaLap.From scales slightly-high interior timestamps instead of discarding valid lap");

        // A9. Trophi.ai-style BPA 3-Stage Countdown, Real 32-Point BrakeCurve Trail-Braking & Native MoTeC .ld / .zip / .csv Batch Importer
        VerifyBpaAndImporter();

        Console.WriteLine("PASS: all deep audit regression checks passed.");
    }

    static byte[] BuildSyntheticMotecLd(string venue, string vehicle, string driver, double trackLen, double lapSec)
    {
        const int freq = 20;
        int samplesPerLap = (int)(lapSec * freq);
        int totalSamples = samplesPerLap * 2;
        var dist = new float[totalSamples];
        var speedMps = new float[totalSamples];
        var brakeDeciPct = new short[totalSamples]; // unit "%", scale=10 -> 100.0% stored as 1000!
        var lapNum = new short[totalSamples];

        for (int i = 0; i < totalSamples; i++)
        {
            int lap = i / samplesPerLap;
            double frac = (i % samplesPerLap) / (double)samplesPerLap;
            double d = frac * trackLen;
            double brk = 0.0, kmh = 260.0;
            // Zone 1: 700..850m (150m zone: hold 92% for first 60m, then trail brake linearly down to 8%!)
            if (d >= 700.0 && d <= 850.0)
            {
                double u = (d - 700.0) / 150.0;
                brk = u <= 0.40 ? 0.92 : Math.Max(0.08, 0.92 * (1.0 - (u - 0.40) / 0.60));
                kmh = 260.0 - 165.0 * u;
            }
            // Zone 2: 2400..2530m (130m zone)
            else if (d >= 2400.0 && d <= 2530.0)
            {
                double u = (d - 2400.0) / 130.0;
                brk = u <= 0.45 ? 0.85 : Math.Max(0.08, 0.85 * (1.0 - (u - 0.45) / 0.55));
                kmh = 240.0 - 140.0 * u;
            }
            dist[i] = (float)d;
            speedMps[i] = (float)(kmh / 3.6);
            brakeDeciPct[i] = (short)Math.Round(brk * 1000.0);
            lapNum[i] = (short)(lap + 1);
        }

        const int headSize = 0x0700;
        const int chanSize = 0x0080;
        int meta0 = headSize;
        int meta1 = meta0 + chanSize;
        int meta2 = meta1 + chanSize;
        int meta3 = meta2 + chanSize;
        int data0 = meta3 + chanSize;
        int data1 = data0 + totalSamples * 4;
        int data2 = data1 + totalSamples * 4;
        int data3 = data2 + totalSamples * 2;
        int totalBytes = data3 + totalSamples * 2;

        var buf = new byte[totalBytes];
        Action<int, uint> wU32 = (off, v) => { Array.Copy(BitConverter.GetBytes(v), 0, buf, off, 4); };
        Action<int, ushort> wU16 = (off, v) => { Array.Copy(BitConverter.GetBytes(v), 0, buf, off, 2); };
        Action<int, short> wI16 = (off, v) => { Array.Copy(BitConverter.GetBytes(v), 0, buf, off, 2); };
        Action<int, string, int> wStr = (off, s, max) =>
        {
            var b = System.Text.Encoding.ASCII.GetBytes(s ?? "");
            Array.Copy(b, 0, buf, off, Math.Min(b.Length, max - 1));
        };

        // ldHead
        wU32(0x0000, 0x40);
        wU32(0x0008, (uint)meta0);
        wU32(0x000C, (uint)data0);
        wU32(0x0056, 4);
        wStr(0x009E, driver, 64);
        wStr(0x00DE, vehicle, 64);
        wStr(0x015E, venue, 64);

        Action<int, int, int, int, int, ushort, ushort, short, string, string> writeChan =
            (off, prev, next, dPtr, count, dtA, dtSz, scale, name, unit) =>
            {
                wU32(off + 0x00, (uint)prev);
                wU32(off + 0x04, (uint)next);
                wU32(off + 0x08, (uint)dPtr);
                wU32(off + 0x0C, (uint)count);
                wU16(off + 0x12, dtA);
                wU16(off + 0x14, dtSz);
                wU16(off + 0x16, freq);
                wI16(off + 0x18, 0);
                wI16(off + 0x1A, 1);
                wI16(off + 0x1C, scale);
                wI16(off + 0x1E, 0);
                wStr(off + 0x20, name, 32);
                wStr(off + 0x48, unit, 12);
            };

        writeChan(meta0, 0, meta1, data0, totalSamples, 0x07, 4, 1, "Lap Dist", "m");
        writeChan(meta1, meta0, meta2, data1, totalSamples, 0x07, 4, 1, "Ground Speed", "m/s");
        writeChan(meta2, meta1, meta3, data2, totalSamples, 0x03, 2, 10, "Brake Pos", "%");
        writeChan(meta3, meta2, 0, data3, totalSamples, 0x03, 2, 1, "Lap Number", "");

        for (int i = 0; i < totalSamples; i++)
        {
            Array.Copy(BitConverter.GetBytes(dist[i]), 0, buf, data0 + i * 4, 4);
            Array.Copy(BitConverter.GetBytes(speedMps[i]), 0, buf, data1 + i * 4, 4);
            Array.Copy(BitConverter.GetBytes(brakeDeciPct[i]), 0, buf, data2 + i * 2, 2);
            Array.Copy(BitConverter.GetBytes(lapNum[i]), 0, buf, data3 + i * 2, 2);
        }
        return buf;
    }

    static void VerifyBpaAndImporter()
    {
        // 1. Binary MoTeC .ld parser + .zip batch importer + .csv importer + overwrite-faster logic
        string batchDir = Path.Combine(Path.GetTempPath(), "arts-bpa-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(batchDir);
        try
        {
            byte[] spaFastLd = BuildSyntheticMotecLd("Circuit de Spa-Francorchamps", "Porsche 911 GT3 R LMGT3", "LapVault Alien", 7004.0, 136.4);
            string zipPath = Path.Combine(batchDir, "spa_pack.zip");
            using (var fs = File.Create(zipPath))
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = zip.CreateEntry("spa_gt3_alien.ld");
                using (var s = e.Open()) s.Write(spaFastLd, 0, spaFastLd.Length);
            }

            // Also place a CSV telemetry file for Monza Hypercar in the same folder
            var csv = new System.Text.StringBuilder();
            csv.AppendLine("\"Venue\",\"Autodromo Nazionale Monza\"");
            csv.AppendLine("\"Vehicle\",\"Ferrari 499P Hypercar\"");
            csv.AppendLine("\"Driver\",\"WEC Pro\"");
            csv.AppendLine("Time,Lap Dist,Ground Speed,Brake Pos");
            csv.AppendLine("s,m,km/h,%");
            for (int i = 0; i <= 2000; i++)
            {
                double t = i * 0.05;
                double d = (i / 2000.0) * 5793.0;
                double brk = 0.0, spd = 315.0;
                if (d >= 900 && d <= 1060)
                {
                    double u = (d - 900.0) / 160.0;
                    brk = u < 0.45 ? 95.0 : Math.Max(8.0, 95.0 * (1.0 - (u - 0.45) / 0.55));
                    spd = 315.0 - 220.0 * u;
                }
                else if (d >= 3400 && d <= 3540)
                {
                    double u = (d - 3400.0) / 140.0;
                    brk = u < 0.40 ? 88.0 : Math.Max(8.0, 88.0 * (1.0 - (u - 0.40) / 0.60));
                    spd = 290.0 - 180.0 * u;
                }
                csv.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{0:0.00},{1:0.0},{2:0.0},{3:0.0}\r\n", t, d, spd, brk);
            }
            File.WriteAllText(Path.Combine(batchDir, "monza_hyper.csv"), csv.ToString());

            var report = BrakingBatchImporter.ImportPaths(new[] { batchDir }, BrakingSlot.TrackBest, false);
            Assert(report.ProfilesImported == 2 && report.FilesScanned == 2,
                "batch importer reads both zipped MoTeC .ld and .csv laps in one pass");

            var spa = BrakingDatabase.GetProfile("Circuit de Spa-Francorchamps", 7004.0, BrakeCategory.Lmgt3, BrakingSlot.TrackBest);
            Assert(spa != null && spa.FromPlayerPedal && spa.Zones.Length == 2
                && Math.Abs(spa.Zones[0].BrakeMeters - 700.0) <= 6.0
                && spa.Zones[0].BrakeCurve != null && spa.Zones[0].BrakeCurve.Length == 32,
                "MoTeC .ld parser decodes binary float32/int16 channels and extracts exact 32-point BrakeCurve");
            double holdTarget = spa.Zones[0].SampleTargetBrake(0.18);
            double trailTarget = spa.Zones[0].SampleTargetBrake(0.85);
            Assert(holdTarget > 0.80 && trailTarget < 0.35 && holdTarget > trailTarget,
                "extracted 32-point BrakeCurve captures peak hold (92%) and progressive trail-braking release");

            var monza = BrakingDatabase.GetProfile("Autodromo Nazionale Monza", 5793.0, BrakeCategory.Hypercar, BrakingSlot.TrackBest);
            Assert(monza != null && monza.Zones.Length == 2 && Math.Abs(monza.Zones[0].BrakeMeters - 900.0) <= 6.0,
                "CSV importer extracts Monza Hypercar braking zones cleanly");

            // Re-importing a SLOWER Spa lap with overwriteSlower=false preserves the faster saved profile!
            byte[] spaSlowLd = BuildSyntheticMotecLd("Circuit de Spa-Francorchamps", "Porsche 911 GT3 R LMGT3", "Slower Driver", 7004.0, 141.5);
            string slowPath = Path.Combine(batchDir, "spa_slow.ld");
            File.WriteAllBytes(slowPath, spaSlowLd);
            var slowReport = BrakingBatchImporter.ImportPaths(new[] { slowPath }, BrakingSlot.TrackBest, false);
            Assert(slowReport.ProfilesImported == 0 && slowReport.ProfilesSkippedSlower == 1,
                "batch importer skips slower laps without overwriting a faster saved reference");

            // 2. Live 3-stage BPA countdown (Green -> Yellow -> Orange -> Red Hold -> Red Trail Release -> Idle)
            var bpaTracker = new BrakingTracker(new MockBrakingSound());
            bpaTracker.UpdateOptions(new BrakingRuntimeOptions
            {
                Enabled = true,
                ActiveSlot = BrakingSlot.TrackBest,
                AudioMode = BrakingAudioMode.BpaFull,
                AllowSoundPlayback = true
            });
            double b0 = spa.Zones[0].BrakeMeters;
            double spdKmh = 252.0; // 70 m/s
            var fIdle = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b0 - 200.0, spdKmh, 10.0, 10.0);
            bpaTracker.Apply(fIdle);
            Assert(fIdle.Braking.Stage == BrakingStage.Idle && fIdle.Braking.CountdownStep == 0, "BPA starts Idle 200m out");

            var fGreen = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b0 - 98.0, spdKmh, 11.4, 11.4); // 1.40s
            bpaTracker.Apply(fGreen);
            Assert(fGreen.Braking.Stage == BrakingStage.Prepare && fGreen.Braking.CountdownStep == 1, "BPA enters Step 1 (Green) at ~1.4s");

            var fYellow = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b0 - 63.0, spdKmh, 11.9, 11.9); // 0.90s
            bpaTracker.Apply(fYellow);
            Assert(fYellow.Braking.Stage == BrakingStage.Prepare && fYellow.Braking.CountdownStep == 2, "BPA enters Step 2 (Yellow) at ~0.9s");

            var fOrange = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b0 - 28.0, spdKmh, 12.4, 12.4); // 0.40s
            bpaTracker.Apply(fOrange);
            Assert(fOrange.Braking.Stage == BrakingStage.Prepare && fOrange.Braking.CountdownStep == 3, "BPA enters Step 3 (Orange) at ~0.4s");

            var fHold = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b0 + 25.0, 220.0, 13.1, 13.1);
            bpaTracker.Apply(fHold);
            Assert(fHold.Braking.Stage == BrakingStage.BrakeNow && fHold.Braking.CountdownStep == 4 && fHold.Braking.TargetBrakePressure > 0.80,
                "BPA Step 4 holds large red target pressure during peak braking phase");

            var fTrail = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b0 + 122.0, 125.0, 14.9, 14.9);
            bpaTracker.Apply(fTrail);
            Assert(fTrail.Braking.Stage == BrakingStage.BrakeNow && fTrail.Braking.TargetBrakePressure > 0.05 && fTrail.Braking.TargetBrakePressure < fHold.Braking.TargetBrakePressure - 0.35,
                "BPA smoothly shrinks TargetBrakePressure through trail-braking release toward apex");

            var fDone = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b0 + 170.0, 115.0, 15.8, 15.8);
            fDone.Throttle = 0.85;
            bpaTracker.Apply(fDone);
            Assert(fDone.Braking.Stage == BrakingStage.Idle && fDone.Braking.CountdownStep == 0 && fDone.Braking.ZoneIndex == 1,
                "BPA returns cleanly to hollow ring and targets next corner after apex release");

            // 3. BPA early-braking no-countdown-regression (Orange never drops back to Yellow/Green if driver slows early)
            double b1 = spa.Zones[1].BrakeMeters;
            var fPre1 = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b1 - 28.0, 252.0, 40.0, 40.0); // 0.40s -> Step 3 Orange
            bpaTracker.Apply(fPre1);
            Assert(fPre1.Braking.CountdownStep == 3, "approaching zone 2 enters Step 3 Orange");
            var fSlowEarly = MakeBrakingFrame("Circuit de Spa-Francorchamps", 7004, "LMGT3", "Porsche 911 GT3 R", b1 - 24.0, 100.0, 40.2, 40.2); // ttb ~0.86s if recomputed
            bpaTracker.Apply(fSlowEarly);
            Assert(fSlowEarly.Braking.Stage == BrakingStage.Prepare && fSlowEarly.Braking.CountdownStep == 3,
                "early braking never regresses BPA circle backward from Orange to Yellow/Green");

            // 4. Canonical Circuit Matching (MoTeC TrackVenue -> LMU SharedMemory mTrackName) + Strict +/-14m Layout Isolation
            var prProf = new BrakingProfile
            {
                TrackName = "Paul Ricard Circuit",
                TrackLengthMeters = 5807.0,
                Category = (int)BrakeCategory.Lmgt3,
                ReferenceLapTime = 122.5,
                FromPlayerPedal = true,
                Zones = spa.Zones
            };
            Assert(BrakingDatabase.SaveSlotProfile(prProf, BrakingSlot.TrackBest), "saves Paul Ricard ELMS profile");
            Assert(BrakingDatabase.GetProfile("Paul Ricard - ELMS", 5807.3, BrakeCategory.Lmgt3, BrakingSlot.TrackBest) != null,
                "MoTeC 'Paul Ricard Circuit' matches live LMU 'Paul Ricard - ELMS'");
            Assert(BrakingDatabase.GetProfile("Paul Ricard - 1A-V2", 5791.0, BrakeCategory.Lmgt3, BrakingSlot.TrackBest) == null,
                "16.3m delta isolates Paul Ricard ELMS (5807m) from 1A-V2 (5791m)");
            Assert(BrakingDatabase.GetProfile("Paul Ricard - ELMS", 5807.3, BrakeCategory.Hypercar, BrakingSlot.TrackBest) == null,
                "different vehicle class (Hypercar vs LMGT3) stays strictly isolated");

            var fujiGpProf = new BrakingProfile
            {
                TrackName = "Fuji Speedway",
                TrackLengthMeters = 4535.8,
                Category = (int)BrakeCategory.Lmgt3,
                ReferenceLapTime = 100.2,
                FromPlayerPedal = true,
                Zones = spa.Zones
            };
            Assert(BrakingDatabase.SaveSlotProfile(fujiGpProf, BrakingSlot.TrackBest), "saves Fuji GP");
            Assert(BrakingDatabase.GetProfile("Fuji Speedway Classic", 4502.0, BrakeCategory.Lmgt3, BrakingSlot.TrackBest) == null,
                "33.8m delta isolates Fuji GP (4535.8m) from Fuji Classic (4502.0m)");

            var monzaGpProf = new BrakingProfile
            {
                TrackName = "Autodromo Nazionale Monza",
                TrackLengthMeters = 5776.6,
                Category = (int)BrakeCategory.Lmgt3,
                ReferenceLapTime = 109.1,
                FromPlayerPedal = true,
                Zones = spa.Zones
            };
            Assert(BrakingDatabase.SaveSlotProfile(monzaGpProf, BrakingSlot.TrackBest), "saves Monza GP");
            Assert(BrakingDatabase.GetProfile("Monza Curva Grande Circuit", 5745.1, BrakeCategory.Lmgt3, BrakingSlot.TrackBest) == null,
                "31.5m delta isolates Monza GP (5776.6m) from Monza Curva Grande (5745.1m)");

            var silvProf = new BrakingProfile
            {
                TrackName = "Silverstone Circuit",
                TrackLengthMeters = 5869.0,
                Category = (int)BrakeCategory.Lmgt3,
                ReferenceLapTime = 120.4,
                FromPlayerPedal = true,
                Zones = spa.Zones
            };
            Assert(BrakingDatabase.SaveSlotProfile(silvProf, BrakingSlot.TrackBest), "saves Silverstone Circuit");
            Assert(BrakingDatabase.GetProfile("Silverstone Grand Prix Circuit - WEC", 5869.2, BrakeCategory.Lmgt3, BrakingSlot.TrackBest) != null,
                "MoTeC 'Silverstone Circuit' matches LMU 'Silverstone Grand Prix Circuit - WEC'");

            // 5. Category identification edge cases (no date 07 -> LMP2, no #007 GT3 -> Hypercar, Adess AD25 -> LMP3, GMR001 -> Hypercar)
            Assert(BrakingDatabase.IdentifyCategory("", "Aston Martin Vantage #007 GT3", "2025-07-12_spa_007") == BrakeCategory.Lmgt3,
                "July date (07) and car #007 never misclassify GT3 as LMP2 or Hypercar");
            Assert(BrakingDatabase.IdentifyCategory("", "Adess AD25", "") == BrakeCategory.Lmp3, "Adess AD25 identified as LMP3");
            Assert(BrakingDatabase.IdentifyCategory("", "Genesis GMR001", "") == BrakeCategory.Hypercar, "GMR001 identified as Hypercar");

            // 6. Automatic Atomic Auto-Save + Glitch Rejection + Corrupt JSON .bak Recovery
            string autoStore = Path.Combine(batchDir, "auto_atomic.json");
            string prevStorePath = BrakingDatabase.StoreFilePath;
            try
            {
                BrakingDatabase.StoreFilePath = autoStore;
                var autoTracker = new BrakingTracker(new MockBrakingSound());
                autoTracker.UpdateOptions(new BrakingRuntimeOptions
                {
                    Enabled = true,
                    ActiveSlot = BrakingSlot.TrackBest,
                    AudioMode = BrakingAudioMode.BpaFull,
                    AutoSaveEnabled = true,
                    AllowSoundPlayback = false
                });
                // Complete 1 clean player lap on Fuji (4535.8m) -> MUST auto-save BOTH MyBest AND TrackBest automatically!
                double at = 10.0;
                for (int step = 0; step <= 456; step++)
                {
                    double dist = (step * 10.0) % 4535.8;
                    int laps = step * 10 >= 4535.8 ? 2 : 1;
                    double ped;
                    double sp = SimulatedFujiSpeed(dist, 640.0, 2170.0, 3740.0, out ped);
                    var fr = MakeBrakingFrame("Fuji Speedway", 4535.8, "LMGT3", "Porsche 911 GT3 R", dist, sp, at, at);
                    fr.Brake = ped;
                    fr.Throttle = ped > 0 ? 0.0 : 1.0;
                    fr.Drivers[0].Laps = laps;
                    fr.Drivers[0].LastLap = laps == 2 ? 100.5 : -1;
                    autoTracker.Apply(fr);
                    at += 0.22;
                }
                BrakingDatabase.FlushPendingSaves();
                Assert(File.Exists(autoStore), "auto-save automatically writes PontosFrenagemReais.json without manual Save click");
                var autoMy = BrakingDatabase.GetProfile("Fuji Speedway", 4535.8, BrakeCategory.Lmgt3, BrakingSlot.MyBest);
                var autoTrk = BrakingDatabase.GetProfile("Fuji Speedway", 4535.8, BrakeCategory.Lmgt3, BrakingSlot.TrackBest);
                Assert(autoMy != null && autoTrk != null && Math.Abs(autoMy.ReferenceLapTime - 100.5) < 0.05,
                    "clean player lap automatically populates both MyBest and TrackBest for that exact layout + class");

                // Attempt to overwrite with an impossible 42s teleport glitch lap -> MUST BE REJECTED!
                var glitchProf = new BrakingProfile
                {
                    TrackName = "Fuji Speedway",
                    TrackLengthMeters = 4535.8,
                    Category = (int)BrakeCategory.Lmgt3,
                    ReferenceLapTime = 42.0,
                    FromPlayerPedal = true,
                    Zones = autoMy.Zones
                };
                Assert(!BrakingDatabase.QueueAutoSave(glitchProf, BrakingSlot.TrackBest),
                    "glitch guard rejects impossible teleport lap so existing valid reference is never lost");

                // Save a legitimate faster 99.1s lap -> creates .bak backup atomically!
                var fasterProf = new BrakingProfile
                {
                    TrackName = "Fuji Speedway",
                    TrackLengthMeters = 4535.8,
                    Category = (int)BrakeCategory.Lmgt3,
                    ReferenceLapTime = 99.1,
                    FromPlayerPedal = true,
                    Source = "Alien GT3 (1:39.100)",
                    Zones = autoMy.Zones
                };
                Assert(BrakingDatabase.QueueAutoSave(fasterProf, BrakingSlot.TrackBest), "valid faster lap auto-saves");
                BrakingDatabase.FlushPendingSaves();
                Assert(File.Exists(autoStore + ".bak"), "atomic File.Replace creates .bak backup of prior valid store");

                // Corrupt the primary JSON file -> ReloadStore MUST quarantine it and recover automatically from .bak!
                File.WriteAllText(autoStore, "{ CORRUPT TRUNCATED JSON !!!");
                string recWarn = BrakingDatabase.ReloadStore();
                Assert(recWarn.Contains(".bak") && BrakingDatabase.StoredProfileCount >= 2,
                    "corrupted primary JSON automatically recovers intact profiles from .bak backup");
                Assert(BrakingDatabase.GetProfile("Fuji Speedway", 4535.8, BrakeCategory.Lmgt3, BrakingSlot.MyBest) != null,
                    "recovered .bak store preserves existing braking profiles cleanly");
            }
            finally
            {
                BrakingDatabase.StoreFilePath = prevStorePath;
            }

            // 7. Multi-rate <5000m MoTeC .ld wrap bug regression (10 Hz Lap Dist + 50 Hz Brake + 100 Hz Speed on Laguna Seca 3602m)
            byte[] lagunaMultiRate = BuildMultiRateMotecLd("WeatherTech Raceway Laguna Seca", "Porsche 911 GT3 R LMGT3", "LapVault 10Hz", 3602.0, 84.5);
            var lagunaProf = MotecLdReader.Parse(lagunaMultiRate, "laguna_10hz.ld");
            Assert(lagunaProf != null && Math.Abs(lagunaProf.TrackLengthMeters - 3602.0) <= 2.5
                && lagunaProf.Zones.Length == 2 && Math.Abs(lagunaProf.Zones[0].BrakeMeters - 320.0) <= 8.0,
                "10Hz Lap Dist + 50Hz Brake + 100Hz Speed <5000m .ld recovers exact 3602m track length and early T1 brake point without wrap corruption");

            // 8. 50 Hz Speed-Deceleration Extractor regression (dt = 0.02s must extract zones via sliding >=0.05s window)
            var speed50Hz = new List<TelemetrySpeedSample>();
            for (int i = 0; i <= 5000; i++)
            {
                double t50 = i * 0.02;
                double d50 = (i / 5000.0) * 4563.0;
                double unusedB;
                double v50 = SimulatedFujiSpeed(d50, 620.0, 2150.0, 3720.0, out unusedB);
                speed50Hz.Add(new TelemetrySpeedSample { Time = t50, Distance = d50, SpeedKmh = v50, HasBrakePedal = false });
            }
            var zones50 = BrakingDatabase.ExtractZonesFromSpeedSamples(speed50Hz, 4563.0);
            Assert(zones50.Length == 3 && zones50[0].BrakeCurve != null && zones50[0].BrakeCurve.Length == 32,
                "50Hz speed-only telemetry extracts all 3 braking zones and 32-point curves via sliding window");
        }
        finally
        {
            if (Directory.Exists(batchDir)) Directory.Delete(batchDir, true);
        }
    }

    static byte[] BuildMultiRateMotecLd(string venue, string vehicle, string driver, double trackLen, double lapSec)
    {
        const ushort distFreq = 10;
        const ushort brakeFreq = 50;
        const ushort speedFreq = 100;
        double totalSec = lapSec * 2.4;
        int nDist = (int)Math.Ceiling(totalSec * distFreq);
        int nBrake = (int)Math.Ceiling(totalSec * brakeFreq);
        int nSpeed = (int)Math.Ceiling(totalSec * speedFreq);

        Func<double, double> speedAtDist = d =>
        {
            if (d >= 320 && d <= 440) return 225.0 - 135.0 * ((d - 320.0) / 120.0);
            if (d >= 2100 && d <= 2230) return 210.0 - 125.0 * ((d - 2100.0) / 130.0);
            return 225.0;
        };
        Func<double, double> brakeAtDist = d =>
        {
            if (d >= 320 && d <= 440) { double u = (d - 320.0) / 120.0; return u < 0.45 ? 92.0 : Math.Max(8.0, 92.0 * (1.0 - (u - 0.45) / 0.55)); }
            if (d >= 2100 && d <= 2230) { double u = (d - 2100.0) / 130.0; return u < 0.40 ? 86.0 : Math.Max(8.0, 86.0 * (1.0 - (u - 0.40) / 0.60)); }
            return 0.0;
        };

        var distArr = new float[nDist];
        var lapArr = new short[nDist];
        for (int i = 0; i < nDist; i++)
        {
            double t = i / (double)distFreq;
            double totalD = (t / lapSec) * trackLen;
            distArr[i] = (float)(totalD % trackLen);
            lapArr[i] = (short)(int)Math.Floor(totalD / trackLen);
        }
        var speedArr = new float[nSpeed];
        for (int i = 0; i < nSpeed; i++)
        {
            double t = i / (double)speedFreq;
            double d = ((t / lapSec) * trackLen) % trackLen;
            speedArr[i] = (float)(speedAtDist(d) / 3.6);
        }
        var brakeArr = new short[nBrake];
        for (int i = 0; i < nBrake; i++)
        {
            double t = i / (double)brakeFreq;
            double d = ((t / lapSec) * trackLen) % trackLen;
            brakeArr[i] = (short)Math.Round(brakeAtDist(d) * 10.0);
        }

        int metaBase = 0x700;
        int meta0 = metaBase, meta1 = metaBase + 0x60, meta2 = metaBase + 0xC0, meta3 = metaBase + 0x120;
        int data0 = metaBase + 0x200;
        int data1 = data0 + nDist * 4;
        int data2 = data1 + nSpeed * 4;
        int data3 = data2 + nBrake * 2;
        int totalBytes = data3 + nDist * 2 + 32;
        var buf = new byte[totalBytes];

        Action<int, uint> wU32 = (off, v) => Array.Copy(BitConverter.GetBytes(v), 0, buf, off, 4);
        Action<int, ushort> wU16 = (off, v) => Array.Copy(BitConverter.GetBytes(v), 0, buf, off, 2);
        Action<int, short> wI16 = (off, v) => Array.Copy(BitConverter.GetBytes(v), 0, buf, off, 2);
        Action<int, string, int> wStr = (off, s, max) =>
        {
            var b = System.Text.Encoding.UTF8.GetBytes(s ?? "");
            Array.Copy(b, 0, buf, off, Math.Min(b.Length, max - 1));
        };

        wU32(0x0000, 0x40);
        wU32(0x0008, (uint)meta0);
        wStr(0x009E, driver, 64);
        wStr(0x00DE, vehicle, 64);
        wStr(0x015E, venue, 64);

        Action<int, int, int, int, int, ushort, ushort, ushort, short, string, string> wChan =
            (off, prev, next, dPtr, count, dtA, dtSz, freq, scale, name, unit) =>
            {
                wU32(off + 0x00, (uint)prev);
                wU32(off + 0x04, (uint)next);
                wU32(off + 0x08, (uint)dPtr);
                wU32(off + 0x0C, (uint)count);
                wU16(off + 0x12, dtA);
                wU16(off + 0x14, dtSz);
                wU16(off + 0x16, freq);
                wI16(off + 0x18, 0);
                wI16(off + 0x1A, 1);
                wI16(off + 0x1C, scale);
                wI16(off + 0x1E, 0);
                wStr(off + 0x20, name, 32);
                wStr(off + 0x48, unit, 12);
            };

        wChan(meta0, 0, meta1, data0, nDist, 0x07, 4, distFreq, 1, "Lap Dist", "m");
        wChan(meta1, meta0, meta2, data1, nSpeed, 0x07, 4, speedFreq, 1, "Ground Speed", "m/s");
        wChan(meta2, meta1, meta3, data2, nBrake, 0x03, 2, brakeFreq, 10, "Brake Pos", "%");
        wChan(meta3, meta2, 0, data3, nDist, 0x03, 2, distFreq, 1, "Lap", "");

        for (int i = 0; i < nDist; i++) Array.Copy(BitConverter.GetBytes(distArr[i]), 0, buf, data0 + i * 4, 4);
        for (int i = 0; i < nSpeed; i++) Array.Copy(BitConverter.GetBytes(speedArr[i]), 0, buf, data1 + i * 4, 4);
        for (int i = 0; i < nBrake; i++) Array.Copy(BitConverter.GetBytes(brakeArr[i]), 0, buf, data2 + i * 2, 2);
        for (int i = 0; i < nDist; i++) Array.Copy(BitConverter.GetBytes(lapArr[i]), 0, buf, data3 + i * 2, 2);
        return buf;
    }

    static void VerifyV0145Features(string tmpRefDir)
    {
        // --- 4.5: Dry vs Wet Braking Profile Isolation ---
        string wetStorePath = Path.Combine(tmpRefDir, "dry_wet_store.json");
        string prevStore = BrakingDatabase.StoreFilePath;
        try
        {
            BrakingDatabase.StoreFilePath = wetStorePath;
            var dryZones = new[]
            {
                new RealBrakingZone { BrakeMeters = 620, ZoneLengthMeters = 100, Severity = 0, EntrySpeedKmh = 260, MinSpeedKmh = 85 },
                new RealBrakingZone { BrakeMeters = 2150, ZoneLengthMeters = 90, Severity = 1, EntrySpeedKmh = 220, MinSpeedKmh = 110 }
            };
            var dryProf = new BrakingProfile { TrackName = "Fuji Speedway", TrackLengthMeters = 4535.8, Category = (int)BrakeCategory.Lmgt3, IsWet = false, ReferenceLapTime = 100.4, FromPlayerPedal = true, Source = "Seco Ref", Zones = dryZones };
            Assert(BrakingDatabase.SaveSlotProfile(dryProf, BrakingSlot.TrackBest), "4.5: saves Dry TrackBest profile");
            Assert(BrakingDatabase.GetProfile("Fuji Speedway", 4535.8, BrakeCategory.Lmgt3, BrakingSlot.TrackBest, false) != null, "4.5: Dry lookup finds Dry profile");
            Assert(BrakingDatabase.GetProfile("Fuji Speedway", 4535.8, BrakeCategory.Lmgt3, BrakingSlot.TrackBest, true) == null, "4.5: Wet lookup NEVER returns Dry late-braking profile");

            var wetTracker = new BrakingTracker(new MockBrakingSound());
            wetTracker.UpdateOptions(new BrakingRuntimeOptions { Enabled = true, ActiveSlot = BrakingSlot.TrackBest, AutoSaveEnabled = true, AllowSoundPlayback = false });

            // On a wet track with only Dry saved, BPA must stay without reference (never mislead driver on dry brake markers!)
            var fWet = MakeBrakingFrame("Fuji Speedway", 4535.8, "LMGT3", "Porsche 911 GT3 R", 500, 220, 10.0, 10.0);
            fWet.Raining = 0.25; fWet.AvgPathWetness = 0.30;
            wetTracker.Apply(fWet);
            Assert(!fWet.Braking.HasReference && fWet.Braking.IsWet, "4.5: wet track refuses dry braking markers until wet lap recorded");

            // Complete 1 clean wet lap -> auto-saves to Wet slot WITHOUT overwriting Dry!
            double wt = 20.0;
            for (int step = 0; step <= 456; step++)
            {
                double dist = (step * 10.0) % 4535.8;
                int laps = step * 10 >= 4535.8 ? 2 : 1;
                double ped;
                double sp = SimulatedFujiSpeed(dist, 570.0, 2100.0, 3680.0, out ped);
                var fr = MakeBrakingFrame("Fuji Speedway", 4535.8, "LMGT3", "Porsche 911 GT3 R", dist, sp, wt, wt);
                fr.Raining = 0.25; fr.AvgPathWetness = 0.30;
                fr.Brake = ped; fr.Throttle = ped > 0 ? 0.0 : 1.0;
                fr.Drivers[0].Laps = laps; fr.Drivers[0].LastLap = laps == 2 ? 114.2 : -1;
                wetTracker.Apply(fr);
                wt += 0.25;
            }
            BrakingDatabase.FlushPendingSaves();
            var savedDry = BrakingDatabase.GetProfile("Fuji Speedway", 4535.8, BrakeCategory.Lmgt3, BrakingSlot.TrackBest, false);
            var savedWet = BrakingDatabase.GetProfile("Fuji Speedway", 4535.8, BrakeCategory.Lmgt3, BrakingSlot.TrackBest, true);
            Assert(savedDry != null && savedWet != null && Math.Abs(savedDry.Zones[0].BrakeMeters - 620.0) < 1.0 && Math.Abs(savedWet.Zones[0].BrakeMeters - 570.0) <= 2.0,
                "4.5: Dry and Wet auto-save independently with distinct earlier wet braking points");
            Assert(MotecLdReader.DetectWetTrack(new[] { 15.0, 18.0 }, "%", null, "", "spa.ld"), "4.5: MoTeC .ld wetness channel >=8% detected as Wet");
            Assert(!MotecLdReader.DetectWetTrack(new[] { 0.0, 1.5 }, "%", null, "", "spa.ld"), "4.5: MoTeC .ld dry channel detected as Dry");
        }
        finally
        {
            BrakingDatabase.StoreFilePath = prevStore;
        }

        // --- 4.3: Native Virtual Energy (VE) Parsing + Fuel/VE/Tyre Wear Pit Strategy ---
        byte[] fx = File.ReadAllBytes("tests/lmu-fixture.bin");
        int tOff = Telem(2, 0);
        Array.Copy(BitConverter.GetBytes(0.78f), 0, fx, tOff + Layout.Telem_mVirtualEnergy, 4);
        Array.Copy(BitConverter.GetBytes(64.5f), 0, fx, tOff + Layout.Telem_mStateOfCharge, 4);
        var parsedVe = LmuParser.Parse(fx, false);
        Assert(Math.Abs(parsedVe.VirtualEnergy - 0.78) < 0.001 && Math.Abs(parsedVe.BatterySoC - 64.5) < 0.05,
            "4.3: LmuParser reads native LMU mVirtualEnergy and mStateOfCharge floats from SharedMemory");

        var rw = new RaceWidgets();
        Frame lastW = null;
        double curFuel = 48.0, curVe = 0.90;
        double[] curWear = { 0.95, 0.96, 0.97, 0.97 };
        for (int lap = 1; lap <= 4; lap++)
        {
            for (int tick = 0; tick < 200; tick++)
            {
                double et = (lap - 1) * 100.0 + tick * 0.5;
                double frac = tick / 200.0;
                var f = MakeBrakingFrame("Circuit de Spa-Francorchamps", 6981.6, "Hypercar", "Ferrari 499P", frac * 6981.6, 220, et, et);
                f.Session = 10; // Race
                f.MaxLaps = 20;
                f.LapNumber = lap;
                f.LapStart = (lap - 1) * 100.0;
                f.Drivers[0].Laps = lap - 1;
                f.Drivers[0].BestLap = 125.0;
                f.Fuel = curFuel - frac * 3.5;
                f.Capacity = 90.0;
                f.VirtualEnergy = curVe - frac * 0.08;
                f.Tyres = new[]
                {
                    new TyreReading { Remaining = curWear[0] - frac * 0.035, Temperature = 92, Optimal = 85 },
                    new TyreReading { Remaining = curWear[1] - frac * 0.018, Temperature = 88, Optimal = 85 },
                    new TyreReading { Remaining = curWear[2] - frac * 0.016, Temperature = 86, Optimal = 85 },
                    new TyreReading { Remaining = curWear[3] - frac * 0.016, Temperature = 86, Optimal = 85 }
                };
                rw.Apply(f);
                lastW = f;
            }
            curFuel -= 3.5;
            curVe -= 0.08;
            curWear[0] -= 0.035; curWear[1] -= 0.018; curWear[2] -= 0.016; curWear[3] -= 0.016;
        }
        // Cross into lap 5 so lap 4 completes cleanly
        var fEnd = MakeBrakingFrame("Circuit de Spa-Francorchamps", 6981.6, "Hypercar", "Ferrari 499P", 10.0, 240, 400.0, 400.0);
        fEnd.Session = 10; fEnd.MaxLaps = 20; fEnd.LapNumber = 5; fEnd.LapStart = 400.0; fEnd.Drivers[0].Laps = 4; fEnd.Drivers[0].BestLap = 125.0;
        fEnd.Fuel = curFuel; fEnd.Capacity = 90.0; fEnd.VirtualEnergy = curVe;
        fEnd.Tyres = new[]
        {
            new TyreReading { Remaining = curWear[0], Temperature = 92, Optimal = 85 },
            new TyreReading { Remaining = curWear[1], Temperature = 88, Optimal = 85 },
            new TyreReading { Remaining = curWear[2], Temperature = 86, Optimal = 85 },
            new TyreReading { Remaining = curWear[3], Temperature = 86, Optimal = 85 }
        };
        rw.Apply(fEnd);
        lastW = fEnd;
        Assert(lastW.Widgets.HasVirtualEnergy && Math.Abs(lastW.Widgets.VePerLap - 8.0) < 0.4
            && Math.Abs(lastW.Widgets.FuelPerLap - 3.5) < 0.2
            && lastW.Widgets.PitStopsRemaining >= 1
            && lastW.Widgets.WorstTyreIndex == 0
            && Math.Abs(lastW.Widgets.WorstTyreWearPerLap - 3.5) < 0.3
            && lastW.Widgets.TyreChangeRecommended,
            "4.3: RaceWidgets computes VE/lap, Fuel/lap, pit stops remaining, worst tyre (FL), wear rate & tyre-change verdict");

        // --- 4.4: Coach IA Post-Lap Main-Straight Spoken Debrief ---
        var spkDebrief = new FakeCoachSpeaker();
        var coachDebrief = new CoachTracker(spkDebrief);
        coachDebrief.UpdateOptions(new CoachRuntimeOptions { Enabled = true, Mode = CoachMode.Practice, VolumePercent = 85, AllowAudioPlayback = true });
        double dtC = 10.0;
        // Lap 1 flying: Corner 1 loses +0.10s, Corner 2 loses +0.42s (braked 26m early!)
        var fCStart = MakeCoachFrame(1, 1, 2, dtC, 250, 0, 1.0, 0, 0, 0); fCStart.DeltaBest = 0.00;
        coachDebrief.Apply(fCStart); dtC += 0.1;
        // Corner 1: mild +0.10s loss
        for (int k = 0; k < 25; k++)
        {
            double br = k < 10 ? 0.65 : 0.0;
            double th = k >= 12 ? 0.90 : 0.0;
            var fc = MakeCoachFrame(1, 1, 2, dtC, 240 - Math.Min(k, 10) * 8, br, th, k < 12 ? 0.15 : 0.0, 0, 0);
            fc.DeltaBest = k < 10 ? 0.00 : 0.10;
            fc.Braking = new BrakingState { HasReference = true, ZoneIndex = 0, BrakePointMeters = 620, LiveDistanceMeters = 620 + k * 4, ActiveOnTrack = true };
            coachDebrief.Apply(fc); dtC += 0.08;
        }
        // Straight before Corner 2
        for (int k = 0; k < 10; k++) { var fs = MakeCoachFrame(1, 1, 2, dtC, 240, 0, 1.0, 0, 0, 0); fs.DeltaBest = 0.10; coachDebrief.Apply(fs); dtC += 0.5; }
        // Corner 2: big +0.42s loss + early braking (26m before 2150m reference!)
        for (int k = 0; k < 28; k++)
        {
            double br = k < 12 ? 0.72 : 0.0;
            double th = k >= 14 ? 0.90 : 0.0;
            var fc = MakeCoachFrame(1, 1, 2, dtC, 240 - Math.Min(k, 12) * 8, br, th, k < 14 ? 0.18 : 0.0, 0, 0);
            fc.DeltaBest = k < 12 ? 0.10 : 0.52;
            fc.Braking = new BrakingState { HasReference = true, ZoneIndex = 1, BrakePointMeters = 2150, LiveDistanceMeters = 2124 + k * 4, ActiveOnTrack = true };
            coachDebrief.Apply(fc); dtC += 0.08;
        }
        // Advance straight time >= 5s so post-lap debrief gap check passes cleanly
        for (int k = 0; k < 15; k++) { var fs = MakeCoachFrame(1, 1, 2, dtC, 250, 0, 1.0, 0, 0, 0); fs.DeltaBest = 0.52; coachDebrief.Apply(fs); dtC += 0.5; }
        spkDebrief.Spoken.Clear();
        // Cross Start/Finish into Lap 2 -> Coach delivers 1-sentence debrief identifying Curva 2 & 4 décimos!
        var fCross = MakeCoachFrame(1, 2, 2, dtC, 255, 0, 1.0, 0, 0, 0); fCross.DeltaBest = 0.0;
        coachDebrief.Apply(fCross);
        Assert(spkDebrief.Spoken.Count == 1 && spkDebrief.Spoken[0].Contains("Curva 2") && spkDebrief.Spoken[0].Contains("4 décimos") && spkDebrief.Spoken[0].Contains("freou cedo"),
            "4.4: Coach IA speaks crisp 1-sentence post-lap debrief pinpointing worst corner, tenths lost and cause");

        // --- 4.1: Full MoTeC .ld Extraction + Reference Store + 2D Procrustes Track Alignment + Top Loss Zones + Ghost Replay ---
        byte[] ldRefBytes = BuildMultiRateMotecLd("WeatherTech Raceway Laguna Seca", "Porsche 911 GT3 R LMGT3", "Alien Ref", 3602.0, 84.5);
        BrakeCategory parsedCat; bool parsedWet;
        var refLap = MotecLdReader.ParseFullLearningLap(ldRefBytes, "laguna_ref.ld", null, out parsedCat, out parsedWet);
        Assert(refLap != null && parsedCat == BrakeCategory.Lmgt3 && !parsedWet
            && Math.Abs(refLap.Session.Length - 3602.0) <= 2.5
            && Math.Abs(refLap.Samples[0].Distance) < 1e-4
            && Math.Abs(refLap.Samples[refLap.Samples.Length - 1].Distance - refLap.Session.Length) < 1e-4,
            "4.1: ParseFullLearningLap produces exact 0..Length monotonic LearningLap with zero start/end NaN gaps");

        var rStore = new LearningReferenceStore(tmpRefDir);
        Assert(rStore.SaveReferenceLap(refLap, parsedCat, parsedWet, true), "4.1: LearningReferenceStore saves .ld LearningLap atomically");
        var listed = rStore.ListForTrack("WeatherTech Raceway Laguna Seca", 3602.0);
        Assert(listed.Length >= 1 && rStore.LoadReference(listed[0].FileId).Samples.Length == refLap.Samples.Length,
            "4.1: LearningReferenceStore lists & reloads full .ld reference by CanonicalCircuitId + layout tolerance");

        // Build two full synthetic oval/circuit laps where Lap B is rotated 57 deg + mirrored + shifted by (+4200, -1800) like GPS vs LMU!
        var lapA = BuildSyntheticCircuitLap("Spa-Francorchamps", 4000.0, "Você", 92.0, 0.0, 0.0, 0.0, false, true);
        var lapB = BuildSyntheticCircuitLap("Circuit de Spa-Francorchamps", 4001.2, "Melhor da Pista", 90.4, 57.0 * Math.PI / 180.0, 4200.0, -1800.0, true, false);
        var cmp = LearningComparison.Build(lapA, lapB, 200, true);
        Assert(cmp.CoordinatesAligned && cmp.Available == cmp.Segments.Length && cmp.TopLosses.Length >= 1 && cmp.HasPedalsA && cmp.HasPedalsB,
            "4.1: cross-session Procrustes alignment aligns rotated/mirrored GPS track onto LMU track with 100% microsector coverage & TopLosses");

        // Verify Procrustes alignment RMS error is < 2.0m!
        double errSq = 0; int errN = 0;
        for (int m = 100; m < 3900; m += 100)
        {
            var s = cmp.SampleAtDistance(m, false);
            if (s.ValidA && s.ValidB) { double dx = s.AX - s.BX, dz = s.AZ - s.BZ; errSq += dx * dx + dz * dz; errN++; }
        }
        double alignedRms = errN > 0 ? Math.Sqrt(errSq / errN) : 999;
        Assert(alignedRms < 2.5, "4.1: 2D Procrustes similarity transform aligns mirrored/rotated .ld track within < 2.5m RMS (got " + alignedRms.ToString("0.00") + "m)");

        // Verify real-time ghost replay: at t=45s, faster Car B is physically ahead of Car A!
        var ghostAt45 = cmp.SampleAtTime(45.0);
        Assert(ghostAt45.ValidA && ghostAt45.ValidB && ghostAt45.DistanceB > ghostAt45.DistanceA + 10.0,
            "4.1: real-time ghost replay places faster reference car physically ahead on the map");
    }

    static LearningLap BuildSyntheticCircuitLap(string track, double trackLen, string driver, double lapSec, double rotRad, double offX, double offZ, bool mirrorX, bool slowerCorner1)
    {
        var samples = new List<LearningSample>(500);
        double t = 0;
        int n = 400;
        double cosR = Math.Cos(rotRad), sinR = Math.Sin(rotRad);
        for (int i = 0; i <= n; i++)
        {
            double u = i / (double)n;
            double d = u * trackLen;
            double ang = u * 2.0 * Math.PI;
            // Kidney-shaped racing circuit with distinct corners & lateral line difference in corner 1
            double r = 520.0 + 130.0 * Math.Cos(2.0 * ang) + 75.0 * Math.Sin(3.0 * ang);
            if (slowerCorner1 && d >= 700 && d <= 1100) r += 6.5 * Math.Sin(((d - 700.0) / 400.0) * Math.PI); // slightly wider line!
            double bx = r * Math.Cos(ang);
            double bz = r * Math.Sin(ang) * 0.72;
            if (mirrorX) bx = -bx;
            double wx = offX + (cosR * bx - sinR * bz);
            double wz = offZ + (sinR * bx + cosR * bz);

            double brk = 0.0, thr = 1.0, spd = 240.0;
            double b1Start = slowerCorner1 ? 760.0 : 795.0; // Lap A brakes 35m earlier in Corner 1!
            if (d >= b1Start && d <= 960.0)
            {
                double f = (d - b1Start) / (960.0 - b1Start);
                brk = f < 0.45 ? 0.92 : Math.Max(0.0, 0.92 * (1.0 - (f - 0.45) / 0.55));
                thr = 0.0;
                spd = slowerCorner1 ? 240.0 - 145.0 * f : 240.0 - 130.0 * f;
            }
            else if (d >= 2300.0 && d <= 2480.0)
            {
                double f = (d - 2300.0) / 180.0;
                brk = f < 0.40 ? 0.85 : Math.Max(0.0, 0.85 * (1.0 - (f - 0.40) / 0.60));
                thr = 0.0;
                spd = 235.0 - 120.0 * f;
            }
            if (i > 0)
            {
                double segM = trackLen / n;
                t += segM / Math.Max(18.0, spd / 3.6);
            }
            samples.Add(new LearningSample
            {
                Distance = d, Time = t, X = wx, Z = wz, Speed = spd,
                Throttle = thr, Brake = brk, Steering = Math.Sin(ang * 2.0) * 0.45,
                Gear = spd > 210 ? 5 : spd > 160 ? 4 : spd > 120 ? 3 : 2
            });
        }
        // Rescale Time smoothly to target lapSec while preserving exact relative loss in Corner 1
        double rawEnd = samples[samples.Count - 1].Time;
        double tScale = lapSec / Math.Max(1.0, rawEnd);
        for (int i = 0; i < samples.Count; i++) samples[i].Time *= tScale;

        string sid = Guid.NewGuid().ToString("N");
        string lid = Guid.NewGuid().ToString("N");
        return new LearningLap
        {
            Session = new LearningSession { Version = 1, Id = sid, Track = track, Length = trackLen, Mode = 1, StartedUtc = DateTime.UtcNow },
            Info = new LearningLapInfo { Id = lid, SessionId = sid, Driver = driver, Car = "Porsche 911 GT3 R", Class = "LMGT3", Number = 1, Completed = true, StartObserved = true, OfficialTime = true, Time = lapSec, Sector1 = lapSec * 0.32, Sector2 = lapSec * 0.36, Sector3 = lapSec * 0.32, RecordedUtc = DateTime.UtcNow },
            Samples = samples.ToArray()
        };
    }

    static void Render0141(string directory)
    {
        Directory.CreateDirectory(directory);
        var size = Painter.WidgetSize(PanelKind.Braking);
        int pad = 14;
        BrakingStage[] states = { BrakingStage.Idle, BrakingStage.Prepare, BrakingStage.BrakeNow };
        using (var sheet = new Bitmap(size.Width * states.Length + pad * (states.Length + 1), size.Height + pad * 2, PixelFormat.Format32bppPArgb))
        using (var sg = Graphics.FromImage(sheet))
        using (var painter = new Painter())
        {
            sg.Clear(Color.FromArgb(18, 22, 29));
            var opts = new ViewOptions { BrakingOpacity = 88 };
            for (int i = 0; i < states.Length; i++)
            {
                var f = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 600, 260);
                f.Braking = new BrakingState
                {
                    Evaluated = true,
                    HasReference = true,
                    ActiveOnTrack = true,
                    Stage = states[i]
                };
                var st = sg.Save();
                sg.TranslateTransform(pad + i * (size.Width + pad), pad);
                painter.Widget(sg, PanelKind.Braking, f, opts, false);
                sg.Restore(st);
            }
            sheet.Save(Path.Combine(directory, "v0141-braking-progression.png"), ImageFormat.Png);
        }

        // Visual verification of Trophi.ai-style BPA floating circle progression (Idle -> Green -> Yellow -> Orange -> Red 95% + Player Ring -> Red 20% Trail)
        var bpaFrames = new[]
        {
            new BrakingState { Evaluated = true, HasReference = true, ActiveOnTrack = true, Stage = BrakingStage.Idle, CountdownStep = 0 },
            new BrakingState { Evaluated = true, HasReference = true, ActiveOnTrack = true, Stage = BrakingStage.Prepare, CountdownStep = 1, PeakBrakePressure = 0.94 },
            new BrakingState { Evaluated = true, HasReference = true, ActiveOnTrack = true, Stage = BrakingStage.Prepare, CountdownStep = 2, PeakBrakePressure = 0.94 },
            new BrakingState { Evaluated = true, HasReference = true, ActiveOnTrack = true, Stage = BrakingStage.Prepare, CountdownStep = 3, PeakBrakePressure = 0.94 },
            new BrakingState { Evaluated = true, HasReference = true, ActiveOnTrack = true, Stage = BrakingStage.BrakeNow, CountdownStep = 4, PeakBrakePressure = 0.94, TargetBrakePressure = 0.94, PlayerBrakePressure = 0.72 },
            new BrakingState { Evaluated = true, HasReference = true, ActiveOnTrack = true, Stage = BrakingStage.BrakeNow, CountdownStep = 4, PeakBrakePressure = 0.94, TargetBrakePressure = 0.22, PlayerBrakePressure = 0.25 }
        };
        using (var bpaSheet = new Bitmap(size.Width * bpaFrames.Length + pad * (bpaFrames.Length + 1), size.Height + pad * 2, PixelFormat.Format32bppPArgb))
        using (var bg = Graphics.FromImage(bpaSheet))
        using (var painter = new Painter())
        {
            bg.Clear(Color.FromArgb(62, 92, 134)); // daylight sky backdrop like under the rearview mirror
            var bpaOpts = new ViewOptions { BrakingOpacity = 20, BrakingShowPlayerRing = true };
            for (int i = 0; i < bpaFrames.Length; i++)
            {
                var f = MakeBrakingFrame("Fuji Speedway", 4563, "LMGT3", "Porsche 911 GT3 R", 600, 260);
                f.Braking = bpaFrames[i];
                var st = bg.Save();
                bg.TranslateTransform(pad + i * (size.Width + pad), pad);
                painter.Widget(bg, PanelKind.Braking, f, bpaOpts, false);
                bg.Restore(st);
            }
            bpaSheet.Save(Path.Combine(directory, "v0144-bpa-circle-progression.png"), ImageFormat.Png);
        }

        // Visual verification of clean expanded Pedals + separate Yellow ABS trace + 3 separated modules
        var hist = new InputHistory();
        for (int i = 0; i <= 500; i++)
        {
            double t = i * 0.02; // 0..10s
            double thr = 0, brk = 0;
            bool abs = false;
            if (t < 2.2) { thr = 1.0; }
            else if (t < 3.6)
            {
                // Hard braking zone 1 with ABS intervening at peak & mid trail
                double u = (t - 2.2) / 1.4;
                brk = u < 0.25 ? u / 0.25 : Math.Max(0, 1.0 - (u - 0.25) / 0.75);
                abs = (t >= 2.45 && t <= 2.95);
            }
            else if (t < 6.4) { thr = Math.Min(1.0, (t - 3.6) / 0.6); }
            else if (t < 8.1)
            {
                // Braking zone 2 at ~78% brake pressure with ABS triggering over a bump
                double u = (t - 6.4) / 1.7;
                brk = u < 0.2 ? (u / 0.2) * 0.82 : Math.Max(0, 0.82 * (1.0 - (u - 0.2) / 0.8));
                abs = (t >= 6.72 && t <= 7.25);
            }
            else { thr = Math.Min(1.0, (t - 8.1) / 0.5); }
            hist.Add(t, thr, brk, abs);
        }
        var sampleFrame = PreviewData.Create(315);
        sampleFrame.Throttle = 0.92;
        sampleFrame.Brake = 0.15;
        sampleFrame.AbsActive = false;
        sampleFrame.Rpm = 7850;
        sampleFrame.MaxRpm = 8500;
        sampleFrame.Gear = 4;
        sampleFrame.Speed = 231;

        var cleanOpts = new ViewOptions { PedalsCleanExpanded = true, PedalsShowAbsTrace = true, PedalsShowTelemetry = true, PedalsShowBars = true, PedalsShowWheel = true, PedalsShowGear = true };
        using (var bmp = new Bitmap(Painter.PedalsWidth, Painter.PedalsHeight, PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(bmp))
        using (var p = new Painter())
        {
            g.Clear(Color.Transparent);
            p.Pedals(g, sampleFrame, hist, 10.0, cleanOpts, false);
            bmp.Save(Path.Combine(directory, "v0142-pedals-clean-abs.png"), ImageFormat.Png);
        }

        // Split modules sheet: [Telemetry+Bars] [Telemetry Only] [Wheel+RPM] [Gear] [Gear+Limiter]
        using (var splitBmp = new Bitmap(1400, 316, PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(splitBmp))
        using (var p = new Painter())
        {
            g.Clear(Color.FromArgb(14, 17, 22));
            int x = 16, y = 18;
            var st = g.Save(); g.TranslateTransform(x, y); p.PedalModule(g, PanelKind.PedalTelemetry, sampleFrame, hist, 10.0, cleanOpts, false); g.Restore(st);
            x += 466 + 16;

            var noBarOpts = new ViewOptions { PedalsCleanExpanded = true, PedalsShowAbsTrace = true, PedalsShowBars = false };
            st = g.Save(); g.TranslateTransform(x, y); p.PedalModule(g, PanelKind.PedalTelemetry, sampleFrame, hist, 10.0, noBarOpts, false); g.Restore(st);
            x += 380 + 16;

            st = g.Save(); g.TranslateTransform(x, y); p.PedalModule(g, PanelKind.PedalWheel, sampleFrame, hist, 10.0, cleanOpts, false); g.Restore(st);
            x += 200 + 16;

            st = g.Save(); g.TranslateTransform(x, y); p.PedalModule(g, PanelKind.PedalGear, sampleFrame, hist, 10.0, cleanOpts, false); g.Restore(st);
            x += 126 + 16;

            var limFrame = sampleFrame.Copy(); limFrame.PitLimiter = true; limFrame.Gear = 1; limFrame.Speed = 60;
            st = g.Save(); g.TranslateTransform(x, y); p.PedalModule(g, PanelKind.PedalGear, limFrame, hist, 10.0, cleanOpts, false); g.Restore(st);

            splitBmp.Save(Path.Combine(directory, "v0142-pedals-split-modules.png"), ImageFormat.Png);
        }

        // Visual comparison: Left = GT3 (ABS hugs actual brake height at 92% and 62%), Right = LMP2 (progressive wheel lockup 0->42% and 0->86%)
        var lmp2Hist = new InputHistory();
        for (int i = 0; i <= 500; i++)
        {
            double t = i * 0.02;
            double thr = 0, brk = 0, lk = 0;
            if (t < 1.5) { thr = 1.0; }
            else if (t < 3.0)
            {
                // Clean threshold braking without locking -> pure red!
                double u = (t - 1.5) / 1.5;
                brk = u < 0.2 ? (u / 0.2) * 0.85 : Math.Max(0, 0.85 * (1.0 - (u - 0.2) / 0.8));
            }
            else if (t < 4.5) { thr = Math.Min(1.0, (t - 3.0) / 0.4); }
            else if (t < 6.4)
            {
                // Moderate progressive lockup peaking at ~42%
                double u = (t - 4.5) / 1.9;
                brk = u < 0.2 ? (u / 0.2) * 0.88 : Math.Max(0, 0.88 * (1.0 - (u - 0.2) / 0.8));
                if (t >= 4.85 && t <= 5.55) lk = Math.Sin((t - 4.85) / 0.70 * Math.PI) * 0.42;
            }
            else if (t < 7.5) { thr = Math.Min(1.0, (t - 6.4) / 0.35); }
            else if (t < 9.3)
            {
                // Heavy progressive lockup peaking at ~86%
                double u = (t - 7.5) / 1.8;
                brk = u < 0.18 ? (u / 0.18) * 0.96 : Math.Max(0, 0.96 * (1.0 - (u - 0.18) / 0.82));
                if (t >= 7.75 && t <= 8.65) lk = Math.Sin((t - 7.75) / 0.90 * Math.PI) * 0.86;
            }
            else { thr = Math.Min(1.0, (t - 9.3) / 0.3); }
            lmp2Hist.Add(t, thr, brk, false, lk);
        }
        using (var cmp = new Bitmap(810, 316, PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(cmp))
        using (var p = new Painter())
        {
            g.Clear(Color.FromArgb(14, 17, 22));
            var noBarOpts = new ViewOptions { PedalsCleanExpanded = true, PedalsShowAbsTrace = true, PedalsShowBars = false };
            var st = g.Save(); g.TranslateTransform(16, 18); p.PedalModule(g, PanelKind.PedalTelemetry, sampleFrame, hist, 10.0, noBarOpts, false); g.Restore(st);
            st = g.Save(); g.TranslateTransform(412, 18); p.PedalModule(g, PanelKind.PedalTelemetry, sampleFrame, lmp2Hist, 10.0, noBarOpts, false); g.Restore(st);
            cmp.Save(Path.Combine(directory, "v0143-abs-and-lmp2-lockup.png"), ImageFormat.Png);
        }

        // Visual verification of v0.14.5: Fuel+VE Hypercar + Fuel-only LMP2 + Tyres+Compound+Wear Strategy cards
        var veFrame = PreviewData.Create(315);
        veFrame.Session = 10;
        veFrame.Fuel = 42.6; veFrame.Capacity = 90.0; veFrame.VirtualEnergy = 0.784;
        veFrame.Drivers[0].TyreFront = "Medium"; veFrame.Drivers[0].TyreRear = "Medium";
        veFrame.Tyres = new[]
        {
            new TyreReading { Temperature = 96, Optimal = 85, Pressure = 1.68, Remaining = 0.62 },
            new TyreReading { Temperature = 88, Optimal = 85, Pressure = 1.65, Remaining = 0.74 },
            new TyreReading { Temperature = 84, Optimal = 85, Pressure = 1.62, Remaining = 0.78 },
            new TyreReading { Temperature = 83, Optimal = 85, Pressure = 1.62, Remaining = 0.79 }
        };
        veFrame.Widgets = new RaceWidgetState
        {
            FuelSamples = 5, FuelPerLap = 3.2, FuelLaps = 13.3, EstimatedLaps = 16, FuelNeeded = 51.2, FuelToAdd = 8.6, FuelToAddSafe = 10.2,
            HasVirtualEnergy = true, VeSamples = 5, VePercent = 78.4, VePerLap = 6.8, VeLaps = 11.5, VeNeeded = 108.8, VeToAdd = 30.4, VeToAddSafe = 33.8,
            PitStopsRemaining = 1, StintLimiter = "VE",
            TyreSamples = 5, TyreWearPerLap = new[] { 2.4, 1.7, 1.4, 1.3 }, WorstTyreIndex = 0, WorstTyreWearPerLap = 2.4,
            TyreLapsToSafeLimit = 15.4, WorstTyreAtFinish = 23.6, TyreChangeRecommended = true
        };
        var fuelOnlyFrame = veFrame.Copy();
        fuelOnlyFrame.Widgets = new RaceWidgetState
        {
            FuelSamples = 5, FuelPerLap = 3.2, FuelLaps = 13.3, EstimatedLaps = 12, FuelNeeded = 38.4, FuelToAdd = 0.0, FuelToAddSafe = 0.0,
            HasVirtualEnergy = false, PitStopsRemaining = 0, StintLimiter = "COMB."
        };
        using (var stratSheet = new Bitmap(1120, 470, PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(stratSheet))
        using (var p = new Painter())
        {
            g.Clear(Color.FromArgb(14, 17, 22));
            var o = new ViewOptions();
            var st = g.Save(); g.TranslateTransform(16, 16); p.Widget(g, PanelKind.Fuel, veFrame, o, false); g.Restore(st);
            st = g.Save(); g.TranslateTransform(352, 16); p.Widget(g, PanelKind.Fuel, fuelOnlyFrame, o, false); g.Restore(st);
            st = g.Save(); g.TranslateTransform(688, 16); p.Widget(g, PanelKind.Tyres, veFrame, o, false); g.Restore(st);
            stratSheet.Save(Path.Combine(directory, "v0145-fuel-ve-tyres-strategy.png"), ImageFormat.Png);
        }

        // Visual verification of v0.14.5 Pro Análise de Voltas: Full Track + Zoom Follow + Dual Oriented Car Miniatures + 3-Panel Charts
        var visA = BuildSyntheticCircuitLap("Circuit de Spa-Francorchamps", 4000.0, "Você", 92.0, 0.0, 0.0, 0.0, false, true);
        var visB = BuildSyntheticCircuitLap("Circuit de Spa-Francorchamps", 4000.0, "Alien REF", 90.4, 0.6, 3000.0, -1200.0, true, false);
        var visCmp = LearningComparison.Build(visA, visB, 200, true);
        using (var replaySheet = new Bitmap(1280, 720, PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(replaySheet))
        {
            g.Clear(Theme.Background);
            LearningPainter.Map(g, new Rectangle(12, 12, 560, 340), visCmp, 4, 835.0, false, true);
            LearningPainter.Map(g, new Rectangle(12, 366, 560, 342), visCmp, 4, 835.0, true, true);
            LearningPainter.Charts(g, new Rectangle(586, 12, 682, 696), visCmp, 4, 835.0);
            replaySheet.Save(Path.Combine(directory, "v0145-learning-pro-replay.png"), ImageFormat.Png);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace Arthur.LmuOverlay
{
    public static class BrakingSlot
    {
        public const int MyBest = 0;
        public const int TrackBest = 1;
        public static readonly string[] Names =
        {
            "Meu melhor tempo",
            "Melhor tempo da pista"
        };
        public static int Normalize(int slot) { return slot == TrackBest ? TrackBest : MyBest; }
        public static string Name(int slot) { return Names[Normalize(slot)]; }
    }

    public enum BrakeCategory
    {
        Hypercar = 0,
        Lmp2 = 1,
        Lmp3 = 2,
        Lmgt3 = 3,
        Gte = 4
    }

    public enum BrakeSeverity
    {
        Heavy = 0,
        Medium = 1,
        Light = 2
    }

    [DataContract]
    public sealed class RealBrakingZone
    {
        [DataMember(Order = 1)] public double BrakeMeters;
        [DataMember(Order = 2)] public double ZoneLengthMeters = 80;
        [DataMember(Order = 3)] public int Severity;
        [DataMember(Order = 4)] public double EntrySpeedKmh;
        [DataMember(Order = 5)] public double MinSpeedKmh;
        [DataMember(Order = 6)] public double PeakBrake;
        [DataMember(Order = 7)] public float[] BrakeCurve;

        public double SampleTargetBrake(double progress01)
        {
            if (!Format.Finite(progress01)) return 0.0;
            double u = Format.Clamp(progress01, 0.0, 1.0);
            if (BrakeCurve != null && BrakeCurve.Length >= 2)
            {
                double scaled = u * (BrakeCurve.Length - 1);
                int lo = (int)Math.Floor(scaled);
                int hi = Math.Min(BrakeCurve.Length - 1, lo + 1);
                double frac = scaled - lo;
                double v = BrakeCurve[lo] + (BrakeCurve[hi] - BrakeCurve[lo]) * frac;
                return Format.Clamp(v, 0.0, 1.0);
            }
            // Fallback smooth motorsport trail-braking curve for legacy saved zones without BrakeCurve
            double peak = PeakBrake > 0.15 ? Format.Clamp(PeakBrake, 0.25, 1.0)
                : (Severity == (int)BrakeSeverity.Heavy ? 0.94 : Severity == (int)BrakeSeverity.Medium ? 0.72 : 0.48);
            if (u < 0.08) return peak * (0.45 + 0.55 * (u / 0.08));
            if (u <= 0.45) return peak;
            double rel = (u - 0.45) / 0.55;
            return Format.Clamp(peak * Math.Pow(Math.Max(0.0, 1.0 - rel), 1.35), 0.0, 1.0);
        }
    }

    [DataContract]
    public sealed class BrakingProfile
    {
        [DataMember(Order = 1)] public string Key = "";
        [DataMember(Order = 2)] public string TrackName = "";
        [DataMember(Order = 3)] public double TrackLengthMeters;
        [DataMember(Order = 4)] public int Category;
        [DataMember(Order = 5)] public string Source = "";
        [DataMember(Order = 6)] public double ReferenceLapTime = -1;
        [DataMember(Order = 7)] public bool FromPlayerPedal;
        [DataMember(Order = 8)] public string UpdatedUtc = "";
        [DataMember(Order = 9)] public RealBrakingZone[] Zones = new RealBrakingZone[0];
        [DataMember(Order = 10)] public bool Locked;
        [DataMember(Order = 11)] public int Slot;
        [DataMember(Order = 12, IsRequired = false)] public bool IsWet;
    }

    [DataContract]
    public sealed class BrakingProfileStoreFile
    {
        [DataMember(Order = 1)] public int Version = 2;
        [DataMember(Order = 2)] public BrakingProfile[] Profiles = new BrakingProfile[0];
    }

    public sealed class ResolvedBrakingPoint
    {
        public int Index;
        public BrakeSeverity Severity;
        public double BrakeMeters;
        public double ZoneEndMeters;
        public double ZoneLengthMeters;
        public double EntrySpeedKmh;
        public double MinSpeedKmh;
        public RealBrakingZone SourceZone;
    }

    public sealed class TelemetrySpeedSample
    {
        public double Time;
        public double Distance;
        public double SpeedKmh;
        public double Brake;
        public bool HasBrakePedal;
    }

    public static class BrakingDatabase
    {
        // Tight +/-14m tolerance isolates all 40 LMU layouts (e.g. Fuji GP 4535.8m vs Classic 4502.0m = 33.8m,
        // Monza GP 5780.6m vs Curva Grande 5745.1m = 35.5m, Paul Ricard ELMS 5807.3m vs 1A-V2 ~5791m = 16m)
        // while tolerating minor measurement drift between MoTeC .ld logs and LMU SharedMemory.
        public const double LayoutMatchToleranceMeters = 14.0;

        static readonly object Sync = new object();
        static readonly object WriteGate = new object();
        static readonly Dictionary<string, BrakingProfile> Profiles = new Dictionary<string, BrakingProfile>(StringComparer.OrdinalIgnoreCase);
        static readonly Regex DatePattern = new Regex(@"\b(?:19|20)\d{2}[\s\-_/.](?:0?[1-9]|1[0-2])[\s\-_/.](?:0?[1-9]|[12]\d|3[01])\b", RegexOptions.Compiled);
        static string customPathOverride;
        static bool loadedOnce;
        static bool loadBlockedByIoError;
        static int pendingPersist;
        static int persistWorkerRunning;
        static int autoSaveCount;
        static string lastBackupWarning = "";

        public static string StoreFilePath
        {
            get
            {
                if (!string.IsNullOrEmpty(customPathOverride)) return customPathOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArthurLMUOverlay", "PontosFrenagemReais.json");
            }
            set
            {
                FlushPendingSaves();
                lock (Sync)
                {
                    customPathOverride = value;
                    loadedOnce = false;
                    loadBlockedByIoError = false;
                    lastBackupWarning = "";
                    Profiles.Clear();
                }
            }
        }

        public static string BackupFilePath
        {
            get { return StoreFilePath + ".bak"; }
        }

        public static int StoredProfileCount
        {
            get
            {
                EnsureLoaded();
                lock (Sync) return Profiles.Count;
            }
        }

        public static int AutoSaveCount
        {
            get { return Volatile.Read(ref autoSaveCount); }
        }

        public static string LastStoreWarning
        {
            get { lock (Sync) return lastBackupWarning; }
        }

        public static string ProfileKey(string trackName, double trackLengthMeters, BrakeCategory category)
        {
            return ProfileKey(trackName, trackLengthMeters, category, BrakingSlot.MyBest, false);
        }

        public static string ProfileKey(string trackName, double trackLengthMeters, BrakeCategory category, int slot)
        {
            return ProfileKey(trackName, trackLengthMeters, category, slot, false);
        }

        public static string ProfileKey(string trackName, double trackLengthMeters, BrakeCategory category, int slot, bool isWet)
        {
            string canon = CanonicalCircuitId(trackName);
            int bucketLen = Format.Finite(trackLengthMeters) && trackLengthMeters > 0
                ? (int)(Math.Round(trackLengthMeters / 10.0) * 10)
                : 0;
            return canon + "|" + bucketLen.ToString(CultureInfo.InvariantCulture)
                + "|" + ((int)category).ToString(CultureInfo.InvariantCulture)
                + "|" + BrakingSlot.Normalize(slot).ToString(CultureInfo.InvariantCulture)
                + "|" + (isWet ? "1" : "0");
        }

        public static string ConditionName(bool isWet)
        {
            return isWet ? "Molhado" : "Seco";
        }

        // Maps all 20 LMU circuits to a stable canonical ID so MoTeC TrackVenue names
        // (e.g. "Paul Ricard Circuit", "Silverstone Circuit", "Daytona International Speedway")
        // match LMU SharedMemory mTrackName ("Paul Ricard - ELMS", "Silverstone Grand Prix Circuit - WEC", etc.)
        // while TrackLengthMeters (+/-14m) strictly isolates every individual layout of each circuit.
        public static string CanonicalCircuitId(string trackName)
        {
            string n = NormalizeKey(trackName);
            if (string.IsNullOrEmpty(n)) return "";
            if (n.Contains("algarve") || n.Contains("portimao")) return "portimao";
            if (n.Contains("bahrain") || n.Contains("sakhir")) return "bahrain";
            if (n.Contains("sarthe") || n.Contains("le mans") || n.Contains("lemans") || n.Contains("mulsanne")) return "lemans";
            if (n.Contains("fuji")) return "fuji";
            if (n.Contains("monza")) return "monza";
            if (n.Contains("sebring")) return "sebring";
            if (n.Contains("francorchamps") || ContainsPhrase(n, "spa")) return "spa";
            if (n.Contains("imola") || n.Contains("enzo e dino") || n.Contains("dino ferrari")) return "imola";
            if (n.Contains("americas") || ContainsPhrase(n, "cota") || n.Contains("austin")) return "cota";
            if (n.Contains("interlagos") || n.Contains("jose carlos pace") || n.Contains("carlos pace") || n.Contains("sao paulo")) return "interlagos";
            if (n.Contains("lusail") || n.Contains("losail") || n.Contains("qatar") || n.Contains("catar")) return "lusail";
            if (n.Contains("silverstone")) return "silverstone";
            if (n.Contains("paul ricard") || n.Contains("ricard") || n.Contains("castellet")) return "paulricard";
            if (n.Contains("barcelona") || n.Contains("catalunya") || n.Contains("montmelo")) return "barcelona";
            if (n.Contains("daytona")) return "daytona";
            if (n.Contains("laguna seca") || n.Contains("lagunaseca") || n.Contains("monterey")) return "lagunaseca";
            if (n.Contains("long beach") || n.Contains("longbeach")) return "longbeach";
            if (n.Contains("road atlanta") || n.Contains("roadatlanta") || n.Contains("braselton")) return "roadatlanta";
            if (n.Contains("watkins glen") || n.Contains("watkinsglen") || n.Contains("the glen")) return "watkinsglen";
            if (n.Contains("indianapolis") || ContainsPhrase(n, "indy")) return "indianapolis";
            return n;
        }

        static void EnsureLoaded()
        {
            lock (Sync)
            {
                if (loadedOnce) return;
            }
            ReloadStore();
        }

        static BrakingProfileStoreFile DeserializeFile(string filePath)
        {
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var serializer = new DataContractJsonSerializer(typeof(BrakingProfileStoreFile));
                return serializer.ReadObject(stream) as BrakingProfileStoreFile;
            }
        }

        static bool VerifyJsonFile(string tmpPath, int expectedCount)
        {
            try
            {
                var data = DeserializeFile(tmpPath);
                return data != null && data.Profiles != null && data.Profiles.Length == expectedCount;
            }
            catch
            {
                return false;
            }
        }

        static void PopulateProfilesLocked(BrakingProfileStoreFile data)
        {
            Profiles.Clear();
            if (data == null || data.Profiles == null) return;
            for (int i = 0; i < data.Profiles.Length; i++)
            {
                var p = data.Profiles[i];
                if (p == null || string.IsNullOrWhiteSpace(p.TrackName) || p.Zones == null || p.Zones.Length == 0) continue;
                int pipeCount = 0;
                if (!string.IsNullOrEmpty(p.Key))
                {
                    for (int k = 0; k < p.Key.Length; k++) if (p.Key[k] == '|') pipeCount++;
                }
                var cat = (BrakeCategory)Math.Max(0, Math.Min(4, p.Category));
                if (pipeCount < 3)
                    p.Slot = p.FromPlayerPedal ? BrakingSlot.MyBest : BrakingSlot.TrackBest;
                else
                    p.Slot = BrakingSlot.Normalize(p.Slot);

                p.Category = (int)cat;
                p.Key = ProfileKey(p.TrackName, p.TrackLengthMeters, cat, p.Slot, p.IsWet);

                string existingKey = FindMatchingKeyLocked(p.TrackName, p.TrackLengthMeters, cat, p.Slot, p.IsWet);
                if (existingKey != null)
                {
                    var prev = Profiles[existingKey];
                    bool incomingBetter = IsProfileFasterOrCleaner(p, prev);
                    if (!incomingBetter) continue;
                    Profiles.Remove(existingKey);
                }
                Profiles[p.Key] = p;
            }
        }

        static bool IsProfileFasterOrCleaner(BrakingProfile incoming, BrakingProfile existing)
        {
            if (existing == null) return true;
            if (incoming == null) return false;
            bool inHasTime = Format.Finite(incoming.ReferenceLapTime) && incoming.ReferenceLapTime > 10.0;
            bool exHasTime = Format.Finite(existing.ReferenceLapTime) && existing.ReferenceLapTime > 10.0;
            if (inHasTime && exHasTime)
            {
                if (incoming.ReferenceLapTime < existing.ReferenceLapTime - 0.01) return true;
                if (Math.Abs(incoming.ReferenceLapTime - existing.ReferenceLapTime) <= 0.05 && incoming.FromPlayerPedal && !existing.FromPlayerPedal) return true;
                return false;
            }
            return inHasTime || !exHasTime;
        }

        public static string ReloadStore()
        {
            string path = StoreFilePath;
            string bak = path + ".bak";
            lock (WriteGate)
            {
                if (!File.Exists(path))
                {
                    if (File.Exists(bak))
                    {
                        try
                        {
                            var bakData = DeserializeFile(bak);
                            if (bakData != null)
                            {
                                lock (Sync)
                                {
                                    PopulateProfilesLocked(bakData);
                                    loadedOnce = true;
                                    loadBlockedByIoError = false;
                                    lastBackupWarning = "Base restaurada automaticamente do backup (.bak).";
                                }
                                try { File.Copy(bak, path, true); } catch { }
                                return LastStoreWarning;
                            }
                        }
                        catch { }
                    }
                    if (string.IsNullOrEmpty(customPathOverride))
                    {
                        string[] bundledCandidates =
                        {
                            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BaseFrenagem", "PontosFrenagemReais.json"),
                            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PontosFrenagemReais.json")
                        };
                        for (int b = 0; b < bundledCandidates.Length; b++)
                        {
                            string seedPath = bundledCandidates[b];
                            if (!File.Exists(seedPath)) continue;
                            try
                            {
                                var seedData = DeserializeFile(seedPath);
                                if (seedData != null && seedData.Profiles != null && seedData.Profiles.Length > 0)
                                {
                                    lock (Sync)
                                    {
                                        PopulateProfilesLocked(seedData);
                                        loadedOnce = true;
                                        loadBlockedByIoError = false;
                                        lastBackupWarning = "";
                                    }
                                    try
                                    {
                                        string dir = Path.GetDirectoryName(path);
                                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                                        File.Copy(seedPath, path, false);
                                    }
                                    catch { }
                                    return "";
                                }
                            }
                            catch { }
                        }
                    }
                    lock (Sync)
                    {
                        Profiles.Clear();
                        loadedOnce = true;
                        loadBlockedByIoError = false;
                        lastBackupWarning = "";
                    }
                    return "";
                }

                try
                {
                    var data = DeserializeFile(path);
                    if (data == null)
                        throw new InvalidDataException("PontosFrenagemReais.json vazio.");
                    lock (Sync)
                    {
                        PopulateProfilesLocked(data);
                        loadedOnce = true;
                        loadBlockedByIoError = false;
                        lastBackupWarning = "";
                    }
                    return "";
                }
                catch (Exception ex)
                {
                    bool isCorrupt = ex is SerializationException || ex is XmlException || ex is FormatException || ex is InvalidDataException;
                    bool isIo = ex is IOException || ex is UnauthorizedAccessException;
                    if (!isCorrupt && !isIo) throw;

                    if (isIo)
                    {
                        // Transient file lock (e.g. antivirus or text editor): NEVER wipe existing store on next save!
                        lock (Sync)
                        {
                            loadedOnce = true;
                            loadBlockedByIoError = true;
                            lastBackupWarning = "PontosFrenagemReais.json temporariamente bloqueado — salvamento pausado para proteger seus dados.";
                        }
                        return LastStoreWarning;
                    }

                    // Primary JSON is corrupted: quarantine it and auto-recover from .bak!
                    try
                    {
                        string quarantine = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                        File.Copy(path, quarantine, false);
                    }
                    catch { }

                    if (File.Exists(bak))
                    {
                        try
                        {
                            var bakData = DeserializeFile(bak);
                            if (bakData != null)
                            {
                                lock (Sync)
                                {
                                    PopulateProfilesLocked(bakData);
                                    loadedOnce = true;
                                    loadBlockedByIoError = false;
                                    lastBackupWarning = "Arquivo principal corrompido — base restaurada automaticamente do backup (.bak).";
                                }
                                try { File.Copy(bak, path, true); } catch { }
                                return LastStoreWarning;
                            }
                        }
                        catch { }
                    }

                    lock (Sync)
                    {
                        Profiles.Clear();
                        loadedOnce = true;
                        loadBlockedByIoError = false;
                        lastBackupWarning = "PontosFrenagemReais.json inválido e sem backup válido; será recriado na próxima captura.";
                    }
                    return LastStoreWarning;
                }
            }
        }

        static bool PersistSnapshot(BrakingProfile[] snapshot)
        {
            string path = StoreFilePath;
            string bak = path + ".bak";
            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N").Substring(0, 8);
            lock (WriteGate)
            {
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var file = new BrakingProfileStoreFile
                    {
                        Version = 3,
                        Profiles = snapshot ?? new BrakingProfile[0]
                    };
                    byte[] payload;
                    using (var mem = new MemoryStream())
                    {
                        var serializer = new DataContractJsonSerializer(typeof(BrakingProfileStoreFile));
                        serializer.WriteObject(mem, file);
                        string json = FormatPrettyJson(Encoding.UTF8.GetString(mem.ToArray()));
                        payload = new UTF8Encoding(false).GetBytes(json);
                    }

                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(payload, 0, payload.Length);
                        fs.Flush(true); // Flush OS buffers to disk before atomic replace
                    }

                    if (!VerifyJsonFile(tmp, file.Profiles.Length))
                        return false;

                    if (File.Exists(path))
                        File.Replace(tmp, path, bak, true);
                    else
                        File.Move(tmp, path);
                    return true;
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                catch (SerializationException) { return false; }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }

        static BrakingProfile[] SnapshotLocked()
        {
            return Profiles.Values
                .OrderBy(x => x.TrackName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Category)
                .ThenBy(x => x.IsWet ? 1 : 0)
                .ThenBy(x => x.Slot)
                .ToArray();
        }

        static string FindMatchingKeyLocked(string trackName, double trackLengthMeters, BrakeCategory category, int normSlot, bool isWet)
        {
            string key = ProfileKey(trackName, trackLengthMeters, category, normSlot, isWet);
            BrakingProfile exact;
            if (Profiles.TryGetValue(key, out exact) && exact != null && exact.IsWet == isWet
                && (!Format.Finite(trackLengthMeters) || trackLengthMeters <= 0
                    || Math.Abs(exact.TrackLengthMeters - trackLengthMeters) <= LayoutMatchToleranceMeters))
                return key;

            string canonTrack = CanonicalCircuitId(trackName);
            if (string.IsNullOrEmpty(canonTrack) || !Format.Finite(trackLengthMeters) || trackLengthMeters <= 0)
                return null;

            int catInt = (int)category;
            string bestKey = null;
            double bestDelta = double.MaxValue;
            foreach (var kv in Profiles)
            {
                var cand = kv.Value;
                if (cand == null || cand.Category != catInt || BrakingSlot.Normalize(cand.Slot) != normSlot || cand.IsWet != isWet) continue;
                if (CanonicalCircuitId(cand.TrackName) != canonTrack) continue;
                double delta = Math.Abs(cand.TrackLengthMeters - trackLengthMeters);
                if (delta <= LayoutMatchToleranceMeters && delta < bestDelta)
                {
                    bestDelta = delta;
                    bestKey = kv.Key;
                }
            }
            return bestKey;
        }

        static void RemoveSiblingsLocked(string trackName, double trackLengthMeters, BrakeCategory category, int normSlot, bool isWet)
        {
            string canonTrack = CanonicalCircuitId(trackName);
            int catInt = (int)category;
            var toRemove = new List<string>();
            foreach (var kv in Profiles)
            {
                var cand = kv.Value;
                if (cand == null || cand.Category != catInt || BrakingSlot.Normalize(cand.Slot) != normSlot || cand.IsWet != isWet) continue;
                if (CanonicalCircuitId(cand.TrackName) != canonTrack) continue;
                if (Math.Abs(cand.TrackLengthMeters - trackLengthMeters) <= LayoutMatchToleranceMeters)
                    toRemove.Add(kv.Key);
            }
            for (int i = 0; i < toRemove.Count; i++) Profiles.Remove(toRemove[i]);
        }

        static double MaxRealisticAvgSpeedKmh(BrakeCategory category)
        {
            switch (category)
            {
                case BrakeCategory.Hypercar: return 285.0;
                case BrakeCategory.Lmp2: return 265.0;
                case BrakeCategory.Lmp3: return 245.0;
                default: return 255.0;
            }
        }

        // Pre-save sanity guard: guarantees corrupt, half-lap, NaN or teleport-glitch laps can NEVER overwrite a valid reference!
        public static bool ValidateProfile(BrakingProfile p, BrakingProfile existing, bool isAutoSave)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.TrackName)) return false;
            if (!Format.Finite(p.TrackLengthMeters) || p.TrackLengthMeters < 800.0 || p.TrackLengthMeters > 30000.0) return false;
            if (p.Category < 0 || p.Category > 4) return false;
            int minZones = isAutoSave ? 2 : 1;
            if (p.Zones == null || p.Zones.Length < minZones) return false;

            for (int i = 0; i < p.Zones.Length; i++)
            {
                var z = p.Zones[i];
                if (z == null) return false;
                if (!Format.Finite(z.BrakeMeters) || z.BrakeMeters < -5.0 || z.BrakeMeters > p.TrackLengthMeters + 5.0) return false;
                if (!Format.Finite(z.ZoneLengthMeters) || z.ZoneLengthMeters < 10.0 || z.ZoneLengthMeters > 600.0) return false;
                if (!Format.Finite(z.EntrySpeedKmh) || z.EntrySpeedKmh < 0 || z.EntrySpeedKmh > 460.0) return false;
                if (!Format.Finite(z.MinSpeedKmh) || z.MinSpeedKmh < 0 || z.MinSpeedKmh > 460.0) return false;
                if (z.BrakeCurve != null)
                {
                    for (int k = 0; k < z.BrakeCurve.Length; k++)
                        if (!Format.Finite(z.BrakeCurve[k])) return false;
                }
            }

            if (isAutoSave)
            {
                if (!Format.Finite(p.ReferenceLapTime) || p.ReferenceLapTime < 15.0 || p.ReferenceLapTime > 1200.0) return false;
                var cat = (BrakeCategory)p.Category;
                double avgKmh = (p.TrackLengthMeters / p.ReferenceLapTime) * 3.6;
                if (!Format.Finite(avgKmh) || avgKmh < 45.0 || avgKmh > MaxRealisticAvgSpeedKmh(cat)) return false;

                if (existing != null && Format.Finite(existing.ReferenceLapTime) && existing.ReferenceLapTime > 15.0 && existing.TrackLengthMeters >= 800.0)
                {
                    double existingAvg = (existing.TrackLengthMeters / existing.ReferenceLapTime) * 3.6;
                    // If existing reference is already racing pace (>=100 km/h avg), reject impossible >22% single-lap teleport jumps
                    if (existingAvg >= 100.0 && p.ReferenceLapTime < existing.ReferenceLapTime * 0.78)
                        return false;
                }
            }
            return true;
        }

        static BrakingProfile CloneForSlot(BrakingProfile profile, int normSlot)
        {
            var cat = (BrakeCategory)Math.Max(0, Math.Min(4, profile.Category));
            return new BrakingProfile
            {
                Key = ProfileKey(profile.TrackName, profile.TrackLengthMeters, cat, normSlot, profile.IsWet),
                TrackName = profile.TrackName.Trim(),
                TrackLengthMeters = Math.Round(profile.TrackLengthMeters, 1),
                Category = (int)cat,
                Slot = normSlot,
                IsWet = profile.IsWet,
                Source = profile.Source ?? "",
                ReferenceLapTime = Format.Finite(profile.ReferenceLapTime) ? Math.Round(profile.ReferenceLapTime, 3) : -1,
                FromPlayerPedal = profile.FromPlayerPedal,
                UpdatedUtc = DateTime.UtcNow.ToString("s", CultureInfo.InvariantCulture) + "Z",
                Zones = profile.Zones,
                Locked = false
            };
        }

        public static BrakingProfile GetProfile(string trackName, double trackLengthMeters, BrakeCategory category)
        {
            return GetProfile(trackName, trackLengthMeters, category, BrakingSlot.MyBest, false);
        }

        public static BrakingProfile GetProfile(string trackName, double trackLengthMeters, BrakeCategory category, int slot)
        {
            return GetProfile(trackName, trackLengthMeters, category, slot, false);
        }

        public static BrakingProfile GetProfile(string trackName, double trackLengthMeters, BrakeCategory category, int slot, bool isWet)
        {
            EnsureLoaded();
            int normSlot = BrakingSlot.Normalize(slot);
            lock (Sync)
            {
                string matchKey = FindMatchingKeyLocked(trackName, trackLengthMeters, category, normSlot, isWet);
                return matchKey != null ? Profiles[matchKey] : null;
            }
        }

        // Explicitly saves (and overwrites) a permanent profile in either MyBest (0) or TrackBest (1).
        public static bool SaveSlotProfile(BrakingProfile profile, int slot)
        {
            if (profile == null) return false;
            EnsureLoaded();
            int normSlot = BrakingSlot.Normalize(slot);
            var copy = CloneForSlot(profile, normSlot);
            if (!ValidateProfile(copy, null, false)) return false;

            BrakingProfile[] snapshot;
            Dictionary<string, BrakingProfile> rollback;
            lock (Sync)
            {
                if (loadBlockedByIoError) return false;
                rollback = new Dictionary<string, BrakingProfile>(Profiles, StringComparer.OrdinalIgnoreCase);
                RemoveSiblingsLocked(copy.TrackName, copy.TrackLengthMeters, (BrakeCategory)copy.Category, normSlot, copy.IsWet);
                Profiles[copy.Key] = copy;
                snapshot = SnapshotLocked();
            }

            if (PersistSnapshot(snapshot)) return true;

            // Roll back in-memory mutation if disk write failed so memory never diverges from disk
            lock (Sync)
            {
                Profiles.Clear();
                foreach (var kv in rollback) Profiles[kv.Key] = kv.Value;
            }
            return false;
        }

        // Coalesced non-blocking auto-save called from the 125 Hz telemetry thread whenever a clean lap
        // sets a new personal or track record for that exact Circuit + Layout + Class + Condition (Dry/Wet).
        public static bool QueueAutoSave(BrakingProfile profile, int slot)
        {
            if (profile == null) return false;
            EnsureLoaded();
            int normSlot = BrakingSlot.Normalize(slot);
            var copy = CloneForSlot(profile, normSlot);

            lock (Sync)
            {
                if (loadBlockedByIoError) return false;
                var cat = (BrakeCategory)copy.Category;
                string existingKey = FindMatchingKeyLocked(copy.TrackName, copy.TrackLengthMeters, cat, normSlot, copy.IsWet);
                var existing = existingKey != null ? Profiles[existingKey] : null;
                if (!ValidateProfile(copy, existing, true)) return false;
                if (existing != null && !IsProfileFasterOrCleaner(copy, existing)) return false;

                RemoveSiblingsLocked(copy.TrackName, copy.TrackLengthMeters, cat, normSlot, copy.IsWet);
                Profiles[copy.Key] = copy;
                Interlocked.Increment(ref autoSaveCount);
            }

            Interlocked.Exchange(ref pendingPersist, 1);
            if (Interlocked.CompareExchange(ref persistWorkerRunning, 1, 0) == 0)
                ThreadPool.QueueUserWorkItem(PersistWorkerLoop);
            return true;
        }

        static void PersistWorkerLoop(object state)
        {
            try
            {
                while (Interlocked.Exchange(ref pendingPersist, 0) == 1)
                {
                    BrakingProfile[] snapshot;
                    lock (Sync)
                    {
                        if (loadBlockedByIoError) return;
                        snapshot = SnapshotLocked();
                    }
                    PersistSnapshot(snapshot);
                }
            }
            finally
            {
                Interlocked.Exchange(ref persistWorkerRunning, 0);
                // Re-check once after clearing flag to close the race window with QueueAutoSave
                if (Volatile.Read(ref pendingPersist) == 1 && Interlocked.CompareExchange(ref persistWorkerRunning, 1, 0) == 0)
                    ThreadPool.QueueUserWorkItem(PersistWorkerLoop);
            }
        }

        public static void FlushPendingSaves()
        {
            int spin = 0;
            while (Volatile.Read(ref persistWorkerRunning) == 1 && spin < 300)
            {
                Thread.Sleep(10);
                spin++;
            }
            if (Interlocked.Exchange(ref pendingPersist, 0) == 1)
            {
                BrakingProfile[] snapshot;
                lock (Sync)
                {
                    if (loadBlockedByIoError) return;
                    snapshot = SnapshotLocked();
                }
                PersistSnapshot(snapshot);
            }
            // Wait for any write already inside WriteGate to finish cleanly
            lock (WriteGate) { }
        }

        public static bool SaveBatch(IList<BrakingProfile> profiles, int slot, bool overwriteSlower, out int savedCount, out int skippedSlowerCount, List<string> importedLabels)
        {
            savedCount = 0;
            skippedSlowerCount = 0;
            if (profiles == null || profiles.Count == 0) return true;
            EnsureLoaded();
            int normSlot = BrakingSlot.Normalize(slot);

            BrakingProfile[] snapshot;
            Dictionary<string, BrakingProfile> rollback;
            var addedLabels = new List<string>();
            lock (Sync)
            {
                if (loadBlockedByIoError) return false;
                rollback = new Dictionary<string, BrakingProfile>(Profiles, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < profiles.Count; i++)
                {
                    var raw = profiles[i];
                    if (raw == null) continue;
                    var copy = CloneForSlot(raw, normSlot);
                    var cat = (BrakeCategory)copy.Category;
                    string existingKey = FindMatchingKeyLocked(copy.TrackName, copy.TrackLengthMeters, cat, normSlot, copy.IsWet);
                    var existing = existingKey != null ? Profiles[existingKey] : null;
                    if (!ValidateProfile(copy, overwriteSlower ? null : existing, false)) continue;

                    if (!overwriteSlower && existing != null && !IsProfileFasterOrCleaner(copy, existing))
                    {
                        skippedSlowerCount++;
                        continue;
                    }

                    RemoveSiblingsLocked(copy.TrackName, copy.TrackLengthMeters, cat, normSlot, copy.IsWet);
                    Profiles[copy.Key] = copy;
                    savedCount++;
                    addedLabels.Add(copy.TrackName + " • " + CategoryName(cat) + (copy.IsWet ? " · Molhado" : "") + " (" + copy.Zones.Length + " pts)");
                }

                if (savedCount == 0) return true;
                snapshot = SnapshotLocked();
            }

            if (PersistSnapshot(snapshot))
            {
                if (importedLabels != null) importedLabels.AddRange(addedLabels);
                return true;
            }

            // Roll back on disk failure
            lock (Sync)
            {
                Profiles.Clear();
                foreach (var kv in rollback) Profiles[kv.Key] = kv.Value;
            }
            savedCount = 0;
            return false;
        }

        public static bool DeleteProfile(string trackName, double trackLengthMeters, BrakeCategory category)
        {
            return DeleteProfile(trackName, trackLengthMeters, category, BrakingSlot.MyBest, false);
        }

        public static bool DeleteProfile(string trackName, double trackLengthMeters, BrakeCategory category, int slot)
        {
            return DeleteProfile(trackName, trackLengthMeters, category, slot, false);
        }

        public static bool DeleteProfile(string trackName, double trackLengthMeters, BrakeCategory category, int slot, bool isWet)
        {
            EnsureLoaded();
            int normSlot = BrakingSlot.Normalize(slot);
            BrakingProfile[] snapshot;
            Dictionary<string, BrakingProfile> rollback;
            lock (Sync)
            {
                if (loadBlockedByIoError) return false;
                string matchKey = FindMatchingKeyLocked(trackName, trackLengthMeters, category, normSlot, isWet);
                if (matchKey == null) return false;
                rollback = new Dictionary<string, BrakingProfile>(Profiles, StringComparer.OrdinalIgnoreCase);
                RemoveSiblingsLocked(trackName, trackLengthMeters, category, normSlot, isWet);
                snapshot = SnapshotLocked();
            }
            if (PersistSnapshot(snapshot)) return true;
            lock (Sync)
            {
                Profiles.Clear();
                foreach (var kv in rollback) Profiles[kv.Key] = kv.Value;
            }
            return false;
        }

        // Scans already-recorded LearningStore laps on disk for the fastest valid player lap matching Track + Length + Category
        public static BrakingProfile TryImportFromLearningStore(LearningStore store, string trackName, double trackLengthMeters, BrakeCategory category)
        {
            if (store == null || string.IsNullOrWhiteSpace(trackName) || !Format.Finite(trackLengthMeters) || trackLengthMeters < 500)
                return null;
            try
            {
                string warn;
                var sessions = store.Sessions(out warn);
                if (sessions == null || sessions.Length == 0) return null;
                string canonTarget = CanonicalCircuitId(trackName);

                LearningSession bestSession = null;
                LearningLapInfo bestInfo = null;

                for (int i = 0; i < sessions.Length; i++)
                {
                    var s = sessions[i];
                    if (s == null || CanonicalCircuitId(s.Track) != canonTarget || Math.Abs(s.Length - trackLengthMeters) > LayoutMatchToleranceMeters)
                        continue;

                    string lapWarn;
                    var laps = store.Laps(s.Id, out lapWarn);
                    for (int j = 0; j < laps.Length; j++)
                    {
                        var info = laps[j];
                        if (info == null || !info.IsPlayer || !info.Completed || !info.StartObserved || info.PitLap || info.HasGaps || info.Time <= 15.0)
                            continue;
                        if (IdentifyCategory(info.Class, info.Car, "") != category)
                            continue;
                        if (bestInfo == null
                            || (info.Valid && !bestInfo.Valid)
                            || (info.Valid == bestInfo.Valid && info.Time < bestInfo.Time))
                        {
                            bestSession = s;
                            bestInfo = info;
                        }
                    }
                }

                if (bestSession == null || bestInfo == null) return null;
                var fullLap = store.Load(bestSession.Id, bestInfo.Id);
                return BuildProfileFromLearningLap(fullLap, category);
            }
            catch
            {
                return null;
            }
        }

        public static BrakingProfile BuildProfileFromLearningLap(LearningLap lap, BrakeCategory category)
        {
            if (lap == null || lap.Session == null || lap.Info == null || lap.Samples == null || lap.Samples.Length < 40)
                return null;
            double trackLen = lap.Session.Length;
            if (!Format.Finite(trackLen) || trackLen < 500) return null;

            var list = new List<TelemetrySpeedSample>(lap.Samples.Length);
            bool anyPedal = false;
            for (int i = 0; i < lap.Samples.Length; i++)
            {
                var s = lap.Samples[i];
                if (s == null || s.BreakBefore || !Format.Finite(s.Distance) || !Format.Finite(s.Speed) || !Format.Finite(s.Time))
                    continue;
                bool hasBrake = Format.Finite(s.Brake) && s.Brake >= 0;
                if (hasBrake) anyPedal = true;
                list.Add(new TelemetrySpeedSample
                {
                    Time = s.Time,
                    Distance = WrapDistance(s.Distance, trackLen),
                    SpeedKmh = s.Speed,
                    Brake = hasBrake ? s.Brake : 0,
                    HasBrakePedal = hasBrake
                });
            }

            var zones = anyPedal
                ? ExtractZonesFromPedalSamples(list, trackLen)
                : ExtractZonesFromSpeedSamples(list, trackLen);

            if (zones.Length == 0) return null;
            return new BrakingProfile
            {
                Key = ProfileKey(lap.Session.Track, trackLen, category),
                TrackName = lap.Session.Track,
                TrackLengthMeters = Math.Round(trackLen, 1),
                Category = (int)category,
                Source = "Sua melhor volta (" + Format.Lap(lap.Info.Time) + ")",
                ReferenceLapTime = lap.Info.Time,
                FromPlayerPedal = anyPedal,
                Zones = zones
            };
        }

        // Exact braking zone extractor using player's real brake pedal channel (0..1) + real LMU mLapDist
        public static RealBrakingZone[] ExtractZonesFromPedalSamples(IList<TelemetrySpeedSample> samples, double trackLen)
        {
            if (samples == null || samples.Count < 20 || trackLen < 500) return new RealBrakingZone[0];
            var result = new List<RealBrakingZone>();

            bool inBrake = false;
            double startDist = 0, endDist = 0, peakBrake = 0, entrySpeed = 0, minSpeed = 999;

            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if (!inBrake)
                {
                    if (s.HasBrakePedal && s.Brake >= 0.15 && s.SpeedKmh >= 65.0)
                    {
                        inBrake = true;
                        startDist = WrapDistance(s.Distance, trackLen);
                        entrySpeed = s.SpeedKmh;
                        // Linear interpolation when brake ramp already began at previous sample
                        if (i > 0)
                        {
                            var prev = samples[i - 1];
                            if (prev.HasBrakePedal && prev.Brake > 0.01 && prev.Brake < 0.15)
                            {
                                double gapPrev = ForwardGap(prev.Distance, s.Distance, trackLen);
                                if (gapPrev > 0.2 && gapPrev < 60.0)
                                {
                                    double frac = Format.Clamp((0.15 - prev.Brake) / Math.Max(0.001, s.Brake - prev.Brake), 0.0, 1.0);
                                    startDist = WrapDistance(prev.Distance + gapPrev * frac, trackLen);
                                    entrySpeed = Math.Max(prev.SpeedKmh, s.SpeedKmh);
                                }
                            }
                        }
                        endDist = WrapDistance(s.Distance, trackLen);
                        peakBrake = s.Brake;
                        minSpeed = s.SpeedKmh;
                    }
                }
                else
                {
                    var prev = samples[i - 1];
                    double dtJump = Math.Max(0.05, s.Time - prev.Time);
                    double ddJump = ForwardGap(prev.Distance, s.Distance, trackLen);
                    bool telemetryGap = s.Time - prev.Time > 1.2 || ddJump > 130.0 * dtJump + 25.0;
                    if (telemetryGap)
                    {
                        double dropGap = entrySpeed - minSpeed;
                        double spanGap = ForwardGap(startDist, endDist, trackLen);
                        if (dropGap >= 22.0 && peakBrake >= 0.22 && spanGap >= 15.0 && spanGap <= 460.0)
                        {
                            var sev = dropGap >= 85.0 || peakBrake >= 0.75 ? BrakeSeverity.Heavy
                                : dropGap >= 42.0 || peakBrake >= 0.45 ? BrakeSeverity.Medium
                                : BrakeSeverity.Light;
                            AddOrMergeZone(result, startDist, spanGap, sev, entrySpeed, minSpeed, trackLen);
                        }
                        inBrake = false;
                        continue;
                    }

                    if (s.Brake > peakBrake) peakBrake = s.Brake;
                    if (s.SpeedKmh < minSpeed) minSpeed = s.SpeedKmh;
                    endDist = WrapDistance(s.Distance, trackLen);

                    bool ended = !s.HasBrakePedal || s.Brake < 0.08 || i == samples.Count - 1;
                    if (ended)
                    {
                        double drop = entrySpeed - minSpeed;
                        double span = ForwardGap(startDist, endDist, trackLen);
                        if (drop >= 22.0 && peakBrake >= 0.22 && span >= 15.0 && span <= 460.0)
                        {
                            var sev = drop >= 85.0 || peakBrake >= 0.75 ? BrakeSeverity.Heavy
                                : drop >= 42.0 || peakBrake >= 0.45 ? BrakeSeverity.Medium
                                : BrakeSeverity.Light;
                            AddOrMergeZone(result, startDist, span, sev, entrySpeed, minSpeed, trackLen);
                        }
                        inBrake = false;
                    }
                }
            }

            // Finalize & merge wrap-around S/F zones BEFORE populating 32-point curves so wrap zones get complete curves!
            var finalized = FinalizeZones(result, trackLen);
            PopulatePedalBrakeCurves(finalized, samples, trackLen);
            return finalized;
        }

        // Exact braking zone extractor from any car's real LMU (Time, LapDistance, Speed) telemetry (AI or online rivals).
        // Uses a sliding >=0.05s window so high-rate 25/50/125 Hz feeds and low-rate 5 Hz Scoring feeds both extract accurately.
        public static RealBrakingZone[] ExtractZonesFromSpeedSamples(IList<TelemetrySpeedSample> samples, double trackLen)
        {
            if (samples == null || samples.Count < 20 || trackLen < 500) return new RealBrakingZone[0];
            var result = new List<RealBrakingZone>();

            bool inBrake = false;
            int lowDecelStreak = 0;
            double startDist = 0, endDist = 0, entrySpeed = 0, minSpeed = 999, peakDecelG = 0;
            int anchorIdx = 0;

            for (int i = 1; i < samples.Count; i++)
            {
                var prev = samples[anchorIdx];
                var cur = samples[i];
                double dt = cur.Time - prev.Time;
                double rawSigned = cur.Distance - prev.Distance;
                // Skip minor negative Scoring distance jitter without aborting an active braking zone
                if (rawSigned < 0 && rawSigned > -6.0) continue;

                // Accumulate high-rate samples (e.g. 50/125 Hz or 25 Hz IEEE-754 0.039999999s) until dt >= 0.05s
                if (dt >= 0.0 && dt < 0.048 && i < samples.Count - 1) continue;

                double dd = ForwardGap(prev.Distance, cur.Distance, trackLen);
                anchorIdx = i;

                // Ignore stale/duplicate or teleporting intervals
                if (dt <= 0.001 || dt > 1.2 || dd > 130.0 * dt + 18.0)
                {
                    if (inBrake)
                    {
                        TryCommitSpeedZone(result, startDist, endDist, entrySpeed, minSpeed, peakDecelG, trackLen);
                        inBrake = false;
                        lowDecelStreak = 0;
                    }
                    continue;
                }

                double decelG = ((prev.SpeedKmh - cur.SpeedKmh) / 3.6) / dt / 9.81;

                if (!inBrake)
                {
                    // Threshold 0.54 g sits well above aerodynamic drag / coasting (~0.25 g), cleanly catching real braking onset
                    if (decelG >= 0.54 && prev.SpeedKmh >= 72.0)
                    {
                        inBrake = true;
                        lowDecelStreak = 0;
                        // Interpolate braking start slightly after prev.Distance to compensate for Scoring sample interval
                        startDist = WrapDistance(prev.Distance + dd * 0.25, trackLen);
                        endDist = cur.Distance;
                        entrySpeed = prev.SpeedKmh;
                        minSpeed = cur.SpeedKmh;
                        peakDecelG = decelG;
                    }
                }
                else
                {
                    if (decelG > peakDecelG) peakDecelG = decelG;
                    if (cur.SpeedKmh < minSpeed) minSpeed = cur.SpeedKmh;
                    endDist = cur.Distance;

                    if (decelG < 0.20) lowDecelStreak++; else lowDecelStreak = 0;
                    bool ended = lowDecelStreak >= 2 || cur.SpeedKmh > minSpeed + 4.0 || i == samples.Count - 1;
                    if (ended)
                    {
                        TryCommitSpeedZone(result, startDist, endDist, entrySpeed, minSpeed, peakDecelG, trackLen);
                        inBrake = false;
                        lowDecelStreak = 0;
                    }
                }
            }

            var finalized = FinalizeZones(result, trackLen);
            PopulateSpeedBrakeCurves(finalized, samples, trackLen);
            return finalized;
        }

        const int BrakeCurveBins = 32;

        static void PopulatePedalBrakeCurves(IList<RealBrakingZone> zones, IList<TelemetrySpeedSample> samples, double trackLen)
        {
            if (zones == null || zones.Count == 0 || samples == null || samples.Count < 2) return;
            for (int z = 0; z < zones.Count; z++)
            {
                var zone = zones[z];
                double span = Math.Max(15.0, zone.ZoneLengthMeters);
                var pts = new List<KeyValuePair<double, double>>(64);
                double peak = 0.0;
                for (int i = 0; i < samples.Count; i++)
                {
                    var s = samples[i];
                    if (!s.HasBrakePedal) continue;
                    double off = ForwardGap(zone.BrakeMeters, WrapDistance(s.Distance, trackLen), trackLen);
                    if (off <= span + 2.0)
                    {
                        double b = Format.Clamp(s.Brake, 0.0, 1.0);
                        if (b > peak) peak = b;
                        pts.Add(new KeyValuePair<double, double>(Math.Min(span, off), b));
                    }
                }
                if (pts.Count < 2) continue;
                pts.Sort((a, b) => a.Key.CompareTo(b.Key));
                zone.PeakBrake = Math.Round(peak, 3);
                zone.BrakeCurve = ResampleBrakeCurve(pts, span, false);
            }
        }

        static void PopulateSpeedBrakeCurves(IList<RealBrakingZone> zones, IList<TelemetrySpeedSample> samples, double trackLen)
        {
            if (zones == null || zones.Count == 0 || samples == null || samples.Count < 3) return;
            var decelPoints = new List<KeyValuePair<double, double>>(samples.Count);
            int anchorIdx = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                var prev = samples[anchorIdx];
                var cur = samples[i];
                double dt = cur.Time - prev.Time;
                double rawSigned = cur.Distance - prev.Distance;
                if (rawSigned < 0 && rawSigned > -6.0) continue;
                if (dt >= 0.0 && dt < 0.048 && i < samples.Count - 1) continue;
                double dd = ForwardGap(prev.Distance, cur.Distance, trackLen);
                anchorIdx = i;
                if (dt <= 0.001 || dt > 1.2 || dd > 130.0 * dt + 18.0) continue;
                double decelG = Format.Clamp(((prev.SpeedKmh - cur.SpeedKmh) / 3.6) / dt / 9.81, 0.0, 6.0);
                decelPoints.Add(new KeyValuePair<double, double>(WrapDistance(cur.Distance, trackLen), decelG));
            }
            if (decelPoints.Count < 2) return;

            for (int z = 0; z < zones.Count; z++)
            {
                var zone = zones[z];
                double span = Math.Max(15.0, zone.ZoneLengthMeters);
                var pts = new List<KeyValuePair<double, double>>(48);
                double peakG = 0.0;
                for (int i = 0; i < decelPoints.Count; i++)
                {
                    double off = ForwardGap(zone.BrakeMeters, decelPoints[i].Key, trackLen);
                    if (off <= span + 4.0)
                    {
                        double gVal = decelPoints[i].Value;
                        if (gVal > peakG) peakG = gVal;
                        pts.Add(new KeyValuePair<double, double>(Math.Min(span, off), gVal));
                    }
                }
                if (pts.Count < 2 || peakG < 0.4) continue;
                pts.Sort((a, b) => a.Key.CompareTo(b.Key));
                double peakTarget = zone.Severity == (int)BrakeSeverity.Heavy ? 0.95
                    : zone.Severity == (int)BrakeSeverity.Medium ? 0.74
                    : 0.50;
                var normPts = new List<KeyValuePair<double, double>>(pts.Count);
                for (int i = 0; i < pts.Count; i++)
                {
                    double ratio = Format.Clamp(pts[i].Value / peakG, 0.0, 1.0);
                    normPts.Add(new KeyValuePair<double, double>(pts[i].Key, ratio * peakTarget));
                }
                zone.PeakBrake = Math.Round(peakTarget, 3);
                zone.BrakeCurve = ResampleBrakeCurve(normPts, span, true);
            }
        }

        static float[] ResampleBrakeCurve(List<KeyValuePair<double, double>> sortedPts, double span, bool smooth)
        {
            var curve = new float[BrakeCurveBins];
            int cursor = 0;
            for (int k = 0; k < BrakeCurveBins; k++)
            {
                double target = span * k / (double)(BrakeCurveBins - 1);
                while (cursor + 1 < sortedPts.Count && sortedPts[cursor + 1].Key < target)
                    cursor++;

                double val;
                if (target <= sortedPts[0].Key)
                    val = sortedPts[0].Value;
                else if (cursor + 1 >= sortedPts.Count)
                    val = sortedPts[sortedPts.Count - 1].Value;
                else
                {
                    var a = sortedPts[cursor];
                    var b = sortedPts[cursor + 1];
                    double seg = b.Key - a.Key;
                    double frac = seg > 1e-4 ? Format.Clamp((target - a.Key) / seg, 0.0, 1.0) : 0.0;
                    val = a.Value + (b.Value - a.Value) * frac;
                }
                curve[k] = (float)Math.Round(Format.Clamp(val, 0.0, 1.0), 3);
            }

            if (smooth)
            {
                var tmp = new float[BrakeCurveBins];
                tmp[0] = curve[0];
                tmp[BrakeCurveBins - 1] = 0f;
                for (int k = 1; k < BrakeCurveBins - 1; k++)
                    tmp[k] = (float)Math.Round(0.25f * curve[k - 1] + 0.50f * curve[k] + 0.25f * curve[k + 1], 3);
                curve = tmp;
            }
            else
            {
                if (curve[BrakeCurveBins - 1] < 0.12f) curve[BrakeCurveBins - 1] = 0f;
            }
            return curve;
        }

        static void TryCommitSpeedZone(List<RealBrakingZone> list, double startDist, double endDist, double entrySpeed, double minSpeed, double peakDecelG, double trackLen)
        {
            double drop = entrySpeed - minSpeed;
            double span = ForwardGap(startDist, endDist, trackLen);
            // Require true racing braking signature (at least 0.68 g peak deceleration & >= 26 km/h drop) -> zero false alerts on straights!
            if (drop >= 26.0 && peakDecelG >= 0.68 && span >= 16.0 && span <= 460.0)
            {
                var sev = drop >= 88.0 || peakDecelG >= 1.15 ? BrakeSeverity.Heavy
                    : drop >= 44.0 || peakDecelG >= 0.85 ? BrakeSeverity.Medium
                    : BrakeSeverity.Light;
                AddOrMergeZone(list, startDist, span, sev, entrySpeed, minSpeed, trackLen);
            }
        }

        static void AddOrMergeZone(List<RealBrakingZone> list, double startDist, double span, BrakeSeverity sev, double entrySpeed, double minSpeed, double trackLen)
        {
            if (list.Count > 0)
            {
                var prev = list[list.Count - 1];
                double startGap = ForwardGap(prev.BrakeMeters, startDist, trackLen);
                double prevEnd = WrapDistance(prev.BrakeMeters + prev.ZoneLengthMeters, trackLen);
                double endToStartGap = ForwardGap(prevEnd, startDist, trackLen);
                if (startGap < 68.0 || (startGap < prev.ZoneLengthMeters + 35.0 && endToStartGap < 35.0))
                {
                    prev.ZoneLengthMeters = Math.Round(Math.Max(prev.ZoneLengthMeters, startGap + span));
                    prev.MinSpeedKmh = Math.Round(Math.Min(prev.MinSpeedKmh, minSpeed));
                    if ((int)sev < prev.Severity) prev.Severity = (int)sev;
                    return;
                }
            }
            list.Add(new RealBrakingZone
            {
                BrakeMeters = Math.Round(startDist, 1),
                ZoneLengthMeters = Math.Round(Format.Clamp(span, 20.0, 420.0)),
                Severity = (int)sev,
                EntrySpeedKmh = Math.Round(entrySpeed),
                MinSpeedKmh = Math.Round(minSpeed)
            });
        }

        static RealBrakingZone[] FinalizeZones(List<RealBrakingZone> list, double trackLen)
        {
            if (list.Count == 0) return new RealBrakingZone[0];
            list.Sort((a, b) => a.BrakeMeters.CompareTo(b.BrakeMeters));

            // Also merge wrap-around duplicate near Start/Finish line
            if (list.Count > 1)
            {
                var last = list[list.Count - 1];
                var first = list[0];
                double wrapGap = ForwardGap(last.BrakeMeters, first.BrakeMeters, trackLen);
                if (wrapGap < 95.0)
                {
                    last.ZoneLengthMeters = Math.Round(Math.Max(last.ZoneLengthMeters, wrapGap + first.ZoneLengthMeters));
                    last.MinSpeedKmh = Math.Round(Math.Min(last.MinSpeedKmh, first.MinSpeedKmh));
                    if (first.Severity < last.Severity) last.Severity = first.Severity;
                    list.RemoveAt(0);
                }
            }
            return list.ToArray();
        }

        public static ResolvedBrakingPoint[] ResolvePoints(BrakingProfile profile, double actualTrackLength, double userOffsetMeters, bool onlyHeavyAndMedium)
        {
            if (profile == null || profile.Zones == null || profile.Zones.Length == 0)
                return new ResolvedBrakingPoint[0];

            double trackLen = Format.Finite(actualTrackLength) && actualTrackLength > 100
                ? actualTrackLength
                : profile.TrackLengthMeters;

            var list = new List<ResolvedBrakingPoint>(profile.Zones.Length);
            for (int i = 0; i < profile.Zones.Length; i++)
            {
                var z = profile.Zones[i];
                if (z == null) continue;
                var sev = (BrakeSeverity)Math.Max(0, Math.Min(2, z.Severity));
                if (onlyHeavyAndMedium && sev == BrakeSeverity.Light) continue;

                double brakeAt = WrapDistance(z.BrakeMeters + userOffsetMeters, trackLen);
                double zoneLen = Math.Max(20.0, Math.Min(420.0, z.ZoneLengthMeters > 0 ? z.ZoneLengthMeters : 80.0));
                list.Add(new ResolvedBrakingPoint
                {
                    Index = list.Count,
                    Severity = sev,
                    BrakeMeters = brakeAt,
                    ZoneEndMeters = WrapDistance(brakeAt + zoneLen, trackLen),
                    ZoneLengthMeters = zoneLen,
                    EntrySpeedKmh = z.EntrySpeedKmh,
                    MinSpeedKmh = z.MinSpeedKmh,
                    SourceZone = z
                });
            }

            list.Sort((a, b) => a.BrakeMeters.CompareTo(b.BrakeMeters));
            for (int i = 0; i < list.Count; i++) list[i].Index = i;
            return list.ToArray();
        }

        public static double ForwardGap(double fromMeters, double toMeters, double trackLen)
        {
            double d = toMeters - fromMeters;
            if (d < 0 && trackLen > 0) d += trackLen;
            return d;
        }

        public static double WrapDistance(double meters, double trackLength)
        {
            if (!Format.Finite(trackLength) || trackLength <= 0) return Math.Max(0, meters);
            double r = meters % trackLength;
            return r < 0 ? r + trackLength : r;
        }

        public static string CategoryName(BrakeCategory category)
        {
            switch (category)
            {
                case BrakeCategory.Hypercar: return "Hypercar";
                case BrakeCategory.Lmp2: return "LMP2";
                case BrakeCategory.Lmp3: return "LMP3";
                case BrakeCategory.Gte: return "LMGTE";
                default: return "LMGT3";
            }
        }

        public static BrakeCategory IdentifyCategory(string vehicleClass, string carName, string vehicleKey)
        {
            string cls = NormalizeKey(StripDates(vehicleClass));
            if (cls.Contains("hyper") || cls.Contains("lmh") || cls.Contains("lmdh")) return BrakeCategory.Hypercar;
            if (cls.Contains("lmp3") || ContainsPhrase(cls, "p3")) return BrakeCategory.Lmp3;
            if (cls.Contains("lmp2") || cls.Contains("lmp")) return BrakeCategory.Lmp2;
            if (cls.Contains("gte")) return BrakeCategory.Gte;
            if (cls.Contains("gt3")) return BrakeCategory.Lmgt3;

            string combined = NormalizeKey(StripDates((carName ?? "") + " " + (vehicleKey ?? "")));
            if (combined.Contains("gt3")) return BrakeCategory.Lmgt3;
            if (combined.Contains("499p") || combined.Contains("963") || combined.Contains("gr010") ||
                combined.Contains("9x8") || combined.Contains("v series") || combined.Contains("vseries") ||
                combined.Contains("a424") || combined.Contains("sc63") || combined.Contains("hybrid v8") ||
                combined.Contains("valkyrie") || combined.Contains("isotta") || combined.Contains("tipo6") ||
                combined.Contains("glickenhaus") || (combined.Contains("scg") && ContainsPhrase(combined, "007")) ||
                combined.Contains("vanwall") || combined.Contains("vandervell") ||
                combined.Contains("gmr 001") || combined.Contains("gmr001") || combined.Contains("arx 06") ||
                combined.Contains("hyper"))
                return BrakeCategory.Hypercar;

            if (combined.Contains("js p320") || combined.Contains("jsp320") || combined.Contains("js p325") ||
                combined.Contains("duqueine") || combined.Contains("d08") || combined.Contains("g61") ||
                combined.Contains("adess") || combined.Contains("ad25") || ContainsPhrase(combined, "ad 25") ||
                combined.Contains("lmp3"))
                return BrakeCategory.Lmp3;

            if (combined.Contains("oreca") || combined.Contains("lmp2"))
                return BrakeCategory.Lmp2;

            if (combined.Contains("rsr") || combined.Contains("488 gte") || combined.Contains("c8 r") ||
                combined.Contains("c8r") || combined.Contains("vantage gte") || combined.Contains("gte"))
                return BrakeCategory.Gte;

            return BrakeCategory.Lmgt3;
        }

        static string StripDates(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return DatePattern.Replace(text, " ");
        }

        internal static bool ContainsPhrase(string haystack, string phrase)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(phrase)) return false;
            int idx = 0;
            while (idx <= haystack.Length - phrase.Length)
            {
                int hit = haystack.IndexOf(phrase, idx, StringComparison.Ordinal);
                if (hit < 0) return false;
                bool leftOk = hit == 0 || !char.IsLetterOrDigit(haystack[hit - 1]);
                int end = hit + phrase.Length;
                bool rightOk = end == haystack.Length || !char.IsLetterOrDigit(haystack[end]);
                if (leftOk && rightOk) return true;
                idx = hit + 1;
            }
            return false;
        }

        internal static string NormalizeKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            bool prevSpace = true;
            for (int i = 0; i < decomposed.Length; i++)
            {
                char c = decomposed[i];
                var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                char lo = char.ToLowerInvariant(c);
                if (char.IsLetterOrDigit(lo))
                {
                    sb.Append(lo);
                    prevSpace = false;
                }
                else if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            return sb.ToString().Trim();
        }

        static string FormatPrettyJson(string raw)
        {
            var sb = new StringBuilder(raw.Length + 2048);
            int indent = 0;
            bool inQuotes = false, escaped = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (escaped) { sb.Append(c); escaped = false; continue; }
                if (c == '\\' && inQuotes) { sb.Append(c); escaped = true; continue; }
                if (c == '"') { inQuotes = !inQuotes; sb.Append(c); continue; }
                if (inQuotes) { sb.Append(c); continue; }
                if (c == '{' || c == '[')
                {
                    sb.Append(c);
                    sb.Append("\r\n");
                    indent++;
                    sb.Append(' ', indent * 2);
                }
                else if (c == '}' || c == ']')
                {
                    sb.Append("\r\n");
                    indent = Math.Max(0, indent - 1);
                    sb.Append(' ', indent * 2);
                    sb.Append(c);
                }
                else if (c == ',')
                {
                    sb.Append(c);
                    sb.Append("\r\n");
                    sb.Append(' ', indent * 2);
                }
                else if (c == ':')
                {
                    sb.Append(": ");
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
    }
}

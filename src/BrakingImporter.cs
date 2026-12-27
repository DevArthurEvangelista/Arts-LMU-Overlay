using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace Arthur.LmuOverlay
{
    public sealed class BrakingBatchImportReport
    {
        public int FilesScanned;
        public int ProfilesImported;
        public int ProfilesSkippedSlower;
        public int FilesUnsupported;
        public int DuckDbSkipped;
        public readonly List<string> ImportedLabels = new List<string>();
        public readonly List<string> Notes = new List<string>();

        public string Summary()
        {
            if (FilesScanned == 0)
                return "Nenhum arquivo de telemetria (.ld, .zip, .csv ou .duckdb) encontrado.";
            var sb = new StringBuilder();
            sb.Append("Importação concluída: ");
            sb.Append(ProfilesImported);
            sb.Append(" perfil(is) salvo(s)");
            if (ProfilesSkippedSlower > 0)
                sb.Append(" • " + ProfilesSkippedSlower + " mantido(s) (salvo já era mais rápido)");
            if (FilesUnsupported > 0)
                sb.Append(" • " + FilesUnsupported + " arquivo(s) ignorado(s)");
            if (DuckDbSkipped > 0)
                sb.Append(" • " + DuckDbSkipped + " .duckdb precisa(m) de duckdb/Python ou formato .ld");
            return sb.ToString();
        }
    }

    // Native pure-C# MoTeC .ld binary parser (little-endian ldHead / ldEvent / ldVenue / ldVehicle / ldChan format used by LMU DAMPlugin & MoTeC i2)
    public static class MotecLdReader
    {
        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        static readonly Encoding Win1252 = Encoding.GetEncoding(1252);

        sealed class LdChannel
        {
            public string Name = "", ShortName = "", Unit = "";
            public uint DataPtr, SampleCount;
            public ushort DataTypeA, DataTypeSize, Frequency;
            public short Shift, Mul, Scale, DecPlaces;
        }

        static string ReadCString(byte[] buf, int offset, int maxLen)
        {
            if (buf == null || offset < 0 || offset >= buf.Length) return "";
            int limit = Math.Min(buf.Length, offset + maxLen);
            int end = offset;
            while (end < limit && buf[end] != 0) end++;
            if (end <= offset) return "";
            try { return StrictUtf8.GetString(buf, offset, end - offset).Trim(); }
            catch (DecoderFallbackException) { return Win1252.GetString(buf, offset, end - offset).Trim(); }
        }

        static uint ReadU32(byte[] buf, int offset)
        {
            if (offset < 0 || offset + 4 > buf.Length) return 0;
            return BitConverter.ToUInt32(buf, offset);
        }

        static ushort ReadU16(byte[] buf, int offset)
        {
            if (offset < 0 || offset + 2 > buf.Length) return 0;
            return BitConverter.ToUInt16(buf, offset);
        }

        static short ReadI16(byte[] buf, int offset)
        {
            if (offset < 0 || offset + 2 > buf.Length) return 0;
            return BitConverter.ToInt16(buf, offset);
        }

        static float HalfToFloat(ushort h)
        {
            int sign = (h >> 15) & 1;
            int exp = (h >> 10) & 0x1F;
            int mant = h & 0x3FF;
            double val;
            if (exp == 0)
            {
                if (mant == 0) val = 0.0;
                else val = Math.Pow(2.0, -14.0) * (mant / 1024.0);
            }
            else if (exp == 31)
            {
                return float.NaN;
            }
            else
            {
                val = Math.Pow(2.0, exp - 15) * (1.0 + mant / 1024.0);
            }
            return (float)(sign == 1 ? -val : val);
        }

        static double[] DecodeChannel(byte[] buf, LdChannel ch)
        {
            if (ch == null || ch.SampleCount == 0 || ch.DataTypeSize == 0) return null;
            if (ch.SampleCount > 4000000) return null;
            long byteLen = (long)ch.SampleCount * ch.DataTypeSize;
            if (ch.DataPtr >= (uint)buf.Length || ch.DataPtr + byteLen > buf.Length) return null;

            double scale = ch.Scale == 0 ? 1.0 : ch.Scale;
            double mul = ch.Mul == 0 ? 1.0 : ch.Mul;
            double decPow = Math.Pow(10.0, -ch.DecPlaces);
            double shift = ch.Shift;
            bool isFloat = ch.DataTypeA == 0x07 || ch.DataTypeA == 0x08;

            var values = new double[ch.SampleCount];
            int pos = (int)ch.DataPtr;
            for (int i = 0; i < values.Length; i++)
            {
                double raw;
                if (isFloat && ch.DataTypeSize == 8)
                    raw = BitConverter.ToDouble(buf, pos);
                else if (isFloat && ch.DataTypeSize == 4)
                    raw = BitConverter.ToSingle(buf, pos);
                else if (isFloat && ch.DataTypeSize == 2)
                    raw = HalfToFloat(BitConverter.ToUInt16(buf, pos));
                else if (!isFloat && ch.DataTypeSize == 4)
                    raw = BitConverter.ToInt32(buf, pos);
                else if (!isFloat && ch.DataTypeSize == 2)
                    raw = BitConverter.ToInt16(buf, pos);
                else
                    raw = buf[pos];

                pos += ch.DataTypeSize;
                values[i] = Format.Finite(raw) ? ((raw / scale) * decPow + shift) * mul : double.NaN;
            }
            return values;
        }

        static bool HasExcludedToken(string lowerName, string[] excluded)
        {
            if (excluded == null || string.IsNullOrEmpty(lowerName)) return false;
            for (int i = 0; i < excluded.Length; i++)
                if (lowerName.Contains(excluded[i])) return true;
            return false;
        }

        static LdChannel FindChannel(List<LdChannel> channels, string[] candidates, string[] excluded)
        {
            for (int c = 0; c < candidates.Length; c++)
            {
                string want = candidates[c];
                for (int i = 0; i < channels.Count; i++)
                {
                    if (string.Equals(channels[i].Name, want, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(channels[i].ShortName, want, StringComparison.OrdinalIgnoreCase))
                        return channels[i];
                }
            }
            for (int c = 0; c < candidates.Length; c++)
            {
                string want = candidates[c].ToLowerInvariant();
                if (want.Length < 4) continue;
                for (int i = 0; i < channels.Count; i++)
                {
                    string n = (channels[i].Name ?? "").ToLowerInvariant();
                    if (n.Contains(want) && !HasExcludedToken(n, excluded)) return channels[i];
                }
            }
            return null;
        }

        static double SampleAt(double[] data, ushort freq, double timeSec)
        {
            if (data == null || data.Length == 0 || freq == 0) return double.NaN;
            double idx = timeSec * freq;
            if (idx <= 0) return data[0];
            if (idx >= data.Length - 1) return data[data.Length - 1];
            int lo = (int)Math.Floor(idx);
            int hi = Math.Min(data.Length - 1, lo + 1);
            double frac = idx - lo;
            double a = data[lo], b = data[hi];
            if (!Format.Finite(a)) return b;
            if (!Format.Finite(b)) return a;
            return a + (b - a) * frac;
        }

        static double SampleStep(double[] data, ushort freq, double timeSec)
        {
            if (data == null || data.Length == 0 || freq == 0) return double.NaN;
            int idx = (int)Math.Floor(timeSec * freq);
            if (idx < 0) idx = 0;
            if (idx >= data.Length) idx = data.Length - 1;
            return data[idx];
        }

        // Circular wrap-aware interpolation for Lap Dist: never generates fake 0.8L/0.6L/0.4L/0.2L backward points
        // when resampling a 10 Hz Lap Dist channel onto a 50 Hz Brake timeline across the Start/Finish line!
        static double SampleDistanceCircular(double[] data, ushort freq, double distScale, double trackLen, double timeSec)
        {
            if (data == null || data.Length == 0 || freq == 0) return double.NaN;
            double idx = timeSec * freq;
            if (idx <= 0) return data[0] * distScale;
            if (idx >= data.Length - 1) return data[data.Length - 1] * distScale;
            int lo = (int)Math.Floor(idx);
            int hi = Math.Min(data.Length - 1, lo + 1);
            double frac = idx - lo;
            double a = data[lo] * distScale;
            double b = data[hi] * distScale;
            if (!Format.Finite(a)) return b;
            if (!Format.Finite(b)) return a;

            if (trackLen >= 800.0 && a > trackLen * 0.5 && b >= 0.0 && b < trackLen * 0.5)
            {
                double delta = (b + trackLen) - a;
                if (delta > 0.0 && delta < 400.0)
                {
                    double interp = a + delta * frac;
                    return interp >= trackLen ? interp - trackLen : interp;
                }
                return frac < 0.5 ? a : b;
            }
            return a + (b - a) * frac;
        }

        // Compute exact official track length from raw S/F wraps BEFORE resampling using speed * dt compensation:
        // L = d_prev - d_cur + v_mps * (1 / distFreq), matching LMU mTrackLength within +/-1 m even at 10 Hz!
        static double EstimateExactTrackLengthFromRawWraps(double[] distData, ushort distFreq, double distScale, double[] speedData, ushort speedFreq, double speedScale)
        {
            if (distData == null || distData.Length < 20 || distFreq == 0) return 0.0;
            double dtDist = 1.0 / distFreq;
            var estimates = new List<double>(16);

            for (int i = 1; i < distData.Length; i++)
            {
                double dPrev = distData[i - 1] * distScale;
                double dCur = distData[i] * distScale;
                if (!Format.Finite(dPrev) || !Format.Finite(dCur)) continue;
                if (dPrev > 800.0 && dCur >= 0.0 && dCur < dPrev * 0.35 && dCur < 260.0)
                {
                    double midTime = (i - 0.5) * dtDist;
                    double vKmh = speedData != null && speedFreq > 0 ? SampleAt(speedData, speedFreq, midTime) * speedScale : double.NaN;
                    double vMps = Format.Finite(vKmh) && vKmh >= 36.0 && vKmh <= 420.0 ? vKmh / 3.6 : 0.0;
                    if (vMps < 10.0) continue; // Ignore pit-reset or stationary teleport wraps
                    double est = dPrev - dCur + vMps * dtDist;
                    if (est >= 1000.0 && est <= 30000.0)
                        estimates.Add(est);
                }
            }

            if (estimates.Count == 0) return 0.0;
            estimates.Sort();
            return estimates[estimates.Count / 2];
        }

        public static double[] ParseLdxBeacons(string xmlText)
        {
            if (string.IsNullOrWhiteSpace(xmlText)) return null;
            try
            {
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.LoadXml(xmlText);
                var nodes = doc.SelectNodes("//Marker[@Time]");
                if (nodes == null || nodes.Count < 2) return null;
                var times = new List<double>(nodes.Count);
                for (int i = 0; i < nodes.Count; i++)
                {
                    var attr = nodes[i].Attributes["Time"];
                    double raw;
                    if (attr != null && double.TryParse(attr.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out raw) && Format.Finite(raw) && raw >= 0)
                    {
                        // MoTeC .ldx Marker Time is in microseconds (e.g. 1.045e8 = 104.5s)
                        double sec = raw > 50000.0 ? raw / 1000000.0 : raw;
                        times.Add(sec);
                    }
                }
                if (times.Count < 2) return null;
                times.Sort();
                return times.ToArray();
            }
            catch
            {
                return null;
            }
        }

        public static BrakingProfile Parse(byte[] bytes, string fileNameHint)
        {
            return Parse(bytes, fileNameHint, null);
        }

        public static BrakingProfile Parse(byte[] bytes, string fileNameHint, double[] ldxBeaconTimes)
        {
            if (bytes == null || bytes.Length < 0x1A0) return null;

            uint marker = ReadU32(bytes, 0x0000);
            uint metaPtr = ReadU32(bytes, 0x0008);
            uint eventPtr = ReadU32(bytes, 0x0024);
            if (marker != 0x40 || metaPtr == 0 || metaPtr >= (uint)bytes.Length) return null;

            string driver = ReadCString(bytes, 0x009E, 64);
            string vehicle = ReadCString(bytes, 0x00DE, 64);
            string venue = ReadCString(bytes, 0x015E, 64);
            string shortComment = bytes.Length >= 0x0664 ? ReadCString(bytes, 0x0624, 64) : "";

            string eventName = "", vehicleType = "";
            if (eventPtr > 0 && eventPtr + 0x482 <= (uint)bytes.Length)
            {
                eventName = ReadCString(bytes, (int)eventPtr, 64);
                ushort venuePtr = ReadU16(bytes, (int)eventPtr + 0x480);
                if (venuePtr > 0 && venuePtr + 64 <= bytes.Length)
                {
                    if (string.IsNullOrWhiteSpace(venue))
                        venue = ReadCString(bytes, venuePtr, 64);
                    if (venuePtr + 0x44C <= bytes.Length)
                    {
                        ushort vehPtr = ReadU16(bytes, venuePtr + 0x44A);
                        if (vehPtr > 0 && vehPtr + 0xE4 <= bytes.Length)
                        {
                            string vehId = ReadCString(bytes, vehPtr, 64);
                            vehicleType = ReadCString(bytes, vehPtr + 0xC4, 32);
                            if (string.IsNullOrWhiteSpace(vehicle) && !string.IsNullOrWhiteSpace(vehId))
                                vehicle = vehId;
                        }
                    }
                }
            }

            var channels = new List<LdChannel>(64);
            var visited = new HashSet<uint>();
            uint ptr = metaPtr;
            int guard = 0;
            while (ptr > 0 && ptr + 0x54 <= (uint)bytes.Length && guard < 512)
            {
                if (!visited.Add(ptr)) break;
                guard++;
                int p = (int)ptr;
                uint nextPtr = ReadU32(bytes, p + 0x04);
                var ch = new LdChannel
                {
                    DataPtr = ReadU32(bytes, p + 0x08),
                    SampleCount = ReadU32(bytes, p + 0x0C),
                    DataTypeA = ReadU16(bytes, p + 0x12),
                    DataTypeSize = ReadU16(bytes, p + 0x14),
                    Frequency = ReadU16(bytes, p + 0x16),
                    Shift = ReadI16(bytes, p + 0x18),
                    Mul = ReadI16(bytes, p + 0x1A),
                    Scale = ReadI16(bytes, p + 0x1C),
                    DecPlaces = ReadI16(bytes, p + 0x1E),
                    Name = ReadCString(bytes, p + 0x20, 32),
                    ShortName = ReadCString(bytes, p + 0x40, 8),
                    Unit = ReadCString(bytes, p + 0x48, 12)
                };
                if (!string.IsNullOrEmpty(ch.Name) && ch.SampleCount > 0 && ch.Frequency > 0)
                    channels.Add(ch);
                ptr = nextPtr;
            }
            if (channels.Count < 2) return null;

            var distCh = FindChannel(channels,
                new[] { "Lap Dist", "Lap Distance", "Corr Dist", "mLapDist", "Distance" },
                new[] { "wheel", "susp", "ride", "brake", "pit", "delta", "gap" });
            var brakeCh = FindChannel(channels,
                new[] { "Brake Pos", "Unfiltered Brake", "Brake Pedal Pos", "Brake Pedal Position", "Brake Pedal", "Brake Raw", "Brake", "Brake Pressure" },
                new[] { "temp", "bias", "disc", "rotor", "wear", "duct", "mig", "bal", "fl", "fr", "rl", "rr", "front", "rear", "left", "right" });
            var speedCh = FindChannel(channels,
                new[] { "Ground Speed", "Corr Speed", "Vehicle Speed", "Car Speed", "Speed" },
                new[] { "engine", "wind", "wheel", "pit", "lim", "fl", "fr", "rl", "rr", "fan", "pump", "delta", "ref", "target" });
            var lapCh = FindChannel(channels,
                new[] { "Lap Number", "Lap", "Total Laps" },
                new[] { "dist", "time", "fuel", "gain", "best", "last", "sector", "delta" });
            var wetCh = FindChannel(channels,
                new[] { "Minimum Path Wetness", "Min Path Wetness", "Avg Path Wetness", "Path Wetness", "Track Wetness" },
                new[] { "offpath" });
            var rainCh = FindChannel(channels,
                new[] { "Rain", "Raining", "Rain Intensity" },
                new[] { "train", "drain", "grain", "strain" });
            if (distCh == null || speedCh == null) return null;

            double[] distData = DecodeChannel(bytes, distCh);
            double[] speedData = DecodeChannel(bytes, speedCh);
            double[] brakeData = brakeCh != null ? DecodeChannel(bytes, brakeCh) : null;
            double[] lapData = lapCh != null ? DecodeChannel(bytes, lapCh) : null;
            double[] wetData = wetCh != null ? DecodeChannel(bytes, wetCh) : null;
            double[] rainData = rainCh != null ? DecodeChannel(bytes, rainCh) : null;
            if (distData == null || speedData == null || distData.Length < 40) return null;

            bool isWet = DetectWetTrack(wetData, wetCh != null ? wetCh.Unit : "", rainData, rainCh != null ? rainCh.Unit : "", fileNameHint);

            // Detect units: Speed (m/s -> km/h), Brake (0..100% -> 0..1), Distance (km -> m)
            double speedScale = DetectSpeedToKmhScale(speedCh.Unit, speedData);
            double brakeScale = brakeData != null ? DetectBrakeToUnitScale(brakeCh.Unit, brakeData) : 1.0;
            double distScale = DetectDistToMetersScale(distCh.Unit, distData);

            // Compute exact track length BEFORE resampling so 10 Hz Lap Dist wraps stay circular and accurate to +/-1 m!
            double rawTrackLen = EstimateExactTrackLengthFromRawWraps(distData, distCh.Frequency, distScale, speedData, speedCh.Frequency, speedScale);

            ushort baseFreq = brakeCh != null && brakeCh.Frequency > 0 ? brakeCh.Frequency : speedCh.Frequency;
            if (baseFreq == 0) baseFreq = 20;
            double totalDuration = Math.Min(
                distData.Length / (double)Math.Max(1, (int)distCh.Frequency),
                speedData.Length / (double)Math.Max(1, (int)speedCh.Frequency));
            if (brakeData != null && brakeCh.Frequency > 0)
                totalDuration = Math.Min(totalDuration, brakeData.Length / (double)brakeCh.Frequency);
            if (!Format.Finite(totalDuration) || totalDuration < 15.0) return null;

            // Resample onto clean unified timeline (20..50 Hz) using circular wrap-aware distance & step lap numbers
            double sampleRate = Math.Min(50.0, Math.Max(20.0, (double)baseFreq));
            int totalSamples = (int)Math.Floor(totalDuration * sampleRate);
            if (totalSamples < 40 || totalSamples > 600000) return null;

            var timeline = new List<TelemetrySpeedSample>(totalSamples);
            var lapNums = lapData != null ? new int[totalSamples] : null;
            for (int i = 0; i < totalSamples; i++)
            {
                double t = i / sampleRate;
                double d = SampleDistanceCircular(distData, distCh.Frequency, distScale, rawTrackLen, t);
                double s = SampleAt(speedData, speedCh.Frequency, t) * speedScale;
                double b = brakeData != null ? Format.Clamp(SampleAt(brakeData, brakeCh.Frequency, t) * brakeScale, 0.0, 1.0) : 0.0;
                if (!Format.Finite(d) || !Format.Finite(s)) continue;
                timeline.Add(new TelemetrySpeedSample
                {
                    Time = t,
                    Distance = Math.Max(0.0, d),
                    SpeedKmh = Math.Max(0.0, s),
                    Brake = b,
                    HasBrakePedal = brakeData != null
                });
                if (lapNums != null)
                {
                    double lv = SampleStep(lapData, lapCh.Frequency, t);
                    lapNums[timeline.Count - 1] = Format.Finite(lv) ? (int)Math.Round(lv) : -1;
                }
            }

            string trackName = !string.IsNullOrWhiteSpace(venue) ? venue : (!string.IsNullOrWhiteSpace(eventName) ? eventName : GuessTrackFromFileName(fileNameHint));
            string fileStem = Path.GetFileNameWithoutExtension(fileNameHint ?? "");
            string clsHint = (vehicleType + " " + shortComment).Trim();
            string carHint = (vehicle + " " + vehicleType).Trim();
            var category = BrakingDatabase.IdentifyCategory(clsHint, carHint, fileStem);
            string sourcePrefix = !string.IsNullOrWhiteSpace(driver) ? driver + " · MoTeC" : Path.GetFileNameWithoutExtension(fileNameHint ?? "MoTeC");

            var prof = BrakingBatchImporter.BuildBestProfileFromTimeline(timeline, lapNums, trackName, category, sourcePrefix, brakeData != null, rawTrackLen, ldxBeaconTimes);
            if (prof != null) prof.IsWet = isWet;
            return prof;
        }

        // Extracts a full 25 Hz LearningLap (metric GPS X/Z track line, speed, brake, throttle, steering, gear & sectors)
        // from a MoTeC .ld file for side-by-side racing-line & animated ghost-car replay in Análise de Voltas!
        public static LearningLap ParseFullLearningLap(byte[] bytes, string fileNameHint, double[] ldxBeaconTimes, out BrakeCategory category, out bool isWet)
        {
            category = BrakeCategory.Lmgt3;
            isWet = false;
            if (bytes == null || bytes.Length < 0x1A0) return null;

            uint marker = ReadU32(bytes, 0x0000);
            uint metaPtr = ReadU32(bytes, 0x0008);
            uint eventPtr = ReadU32(bytes, 0x0024);
            if (marker != 0x40 || metaPtr == 0 || metaPtr >= (uint)bytes.Length) return null;

            string driver = ReadCString(bytes, 0x009E, 64);
            string vehicle = ReadCString(bytes, 0x00DE, 64);
            string venue = ReadCString(bytes, 0x015E, 64);
            string shortComment = bytes.Length >= 0x0664 ? ReadCString(bytes, 0x0624, 64) : "";

            string eventName = "", vehicleType = "";
            if (eventPtr > 0 && eventPtr + 0x482 <= (uint)bytes.Length)
            {
                eventName = ReadCString(bytes, (int)eventPtr, 64);
                ushort venuePtr = ReadU16(bytes, (int)eventPtr + 0x480);
                if (venuePtr > 0 && venuePtr + 64 <= bytes.Length)
                {
                    if (string.IsNullOrWhiteSpace(venue)) venue = ReadCString(bytes, venuePtr, 64);
                    if (venuePtr + 0x44C <= bytes.Length)
                    {
                        ushort vehPtr = ReadU16(bytes, venuePtr + 0x44A);
                        if (vehPtr > 0 && vehPtr + 0xE4 <= bytes.Length)
                        {
                            string vehId = ReadCString(bytes, vehPtr, 64);
                            vehicleType = ReadCString(bytes, vehPtr + 0xC4, 32);
                            if (string.IsNullOrWhiteSpace(vehicle) && !string.IsNullOrWhiteSpace(vehId)) vehicle = vehId;
                        }
                    }
                }
            }

            var channels = new List<LdChannel>(64);
            var visited = new HashSet<uint>();
            uint ptr = metaPtr;
            int guard = 0;
            while (ptr > 0 && ptr + 0x54 <= (uint)bytes.Length && guard < 512)
            {
                if (!visited.Add(ptr)) break;
                guard++;
                int p = (int)ptr;
                uint nextPtr = ReadU32(bytes, p + 0x04);
                var ch = new LdChannel
                {
                    DataPtr = ReadU32(bytes, p + 0x08),
                    SampleCount = ReadU32(bytes, p + 0x0C),
                    DataTypeA = ReadU16(bytes, p + 0x12),
                    DataTypeSize = ReadU16(bytes, p + 0x14),
                    Frequency = ReadU16(bytes, p + 0x16),
                    Shift = ReadI16(bytes, p + 0x18),
                    Mul = ReadI16(bytes, p + 0x1A),
                    Scale = ReadI16(bytes, p + 0x1C),
                    DecPlaces = ReadI16(bytes, p + 0x1E),
                    Name = ReadCString(bytes, p + 0x20, 32),
                    ShortName = ReadCString(bytes, p + 0x40, 8),
                    Unit = ReadCString(bytes, p + 0x48, 12)
                };
                if (!string.IsNullOrEmpty(ch.Name) && ch.SampleCount > 0 && ch.Frequency > 0)
                    channels.Add(ch);
                ptr = nextPtr;
            }
            if (channels.Count < 2) return null;

            var distCh = FindChannel(channels, new[] { "Lap Dist", "Lap Distance", "Corr Dist", "mLapDist", "Distance" }, new[] { "wheel", "susp", "ride", "brake", "pit", "delta", "gap" });
            var speedCh = FindChannel(channels, new[] { "Ground Speed", "Corr Speed", "Vehicle Speed", "Car Speed", "Speed" }, new[] { "engine", "wind", "wheel", "pit", "lim", "fl", "fr", "rl", "rr", "fan", "pump", "delta", "ref", "target" });
            var brakeCh = FindChannel(channels, new[] { "Brake Pos", "Unfiltered Brake", "Brake Pedal Pos", "Brake Pedal", "Brake Raw", "Brake" }, new[] { "temp", "bias", "disc", "rotor", "wear", "duct", "mig", "bal", "fl", "fr", "rl", "rr", "front", "rear", "left", "right" });
            var thrCh = FindChannel(channels, new[] { "Throttle Pos", "Throttle Pos Unfiltered", "Throttle Pedal", "Throttle" }, new[] { "blip", "map", "limit", "valve", "body" });
            var steerCh = FindChannel(channels, new[] { "Steering Pos", "Steering Pos Unfiltered", "Steering Wheel Angle", "Steering" }, new[] { "torque", "shaft", "force", "temp", "rack" });
            var gearCh = FindChannel(channels, new[] { "Gear" }, new[] { "ratio", "temp", "box", "oil", "max" });
            var latCh = FindChannel(channels, new[] { "GPS Latitude", "Latitude" }, new string[0]);
            var lonCh = FindChannel(channels, new[] { "GPS Longitude", "Longitude" }, new string[0]);
            var lapCh = FindChannel(channels, new[] { "Lap Number", "Lap", "Total Laps" }, new[] { "dist", "time", "fuel", "gain", "best", "last", "sector", "delta" });
            var s1Ch = FindChannel(channels, new[] { "Current Sector1", "Last Sector1" }, new string[0]);
            var s2Ch = FindChannel(channels, new[] { "Current Sector2", "Last Sector2" }, new string[0]);
            var wetCh = FindChannel(channels, new[] { "Minimum Path Wetness", "Min Path Wetness", "Avg Path Wetness", "Path Wetness" }, new[] { "offpath" });
            var rainCh = FindChannel(channels, new[] { "Rain", "Raining", "Rain Intensity" }, new[] { "train", "drain", "grain", "strain" });
            if (distCh == null || speedCh == null) return null;

            double[] distData = DecodeChannel(bytes, distCh);
            double[] speedData = DecodeChannel(bytes, speedCh);
            if (distData == null || speedData == null || distData.Length < 40) return null;

            double[] brakeData = brakeCh != null ? DecodeChannel(bytes, brakeCh) : null;
            double[] thrData = thrCh != null ? DecodeChannel(bytes, thrCh) : null;
            double[] steerData = steerCh != null ? DecodeChannel(bytes, steerCh) : null;
            double[] gearData = gearCh != null ? DecodeChannel(bytes, gearCh) : null;
            double[] latData = latCh != null ? DecodeChannel(bytes, latCh) : null;
            double[] lonData = lonCh != null ? DecodeChannel(bytes, lonCh) : null;
            double[] lapData = lapCh != null ? DecodeChannel(bytes, lapCh) : null;
            double[] s1Data = s1Ch != null ? DecodeChannel(bytes, s1Ch) : null;
            double[] s2Data = s2Ch != null ? DecodeChannel(bytes, s2Ch) : null;
            double[] wetData = wetCh != null ? DecodeChannel(bytes, wetCh) : null;
            double[] rainData = rainCh != null ? DecodeChannel(bytes, rainCh) : null;

            isWet = DetectWetTrack(wetData, wetCh != null ? wetCh.Unit : "", rainData, rainCh != null ? rainCh.Unit : "", fileNameHint);

            double speedScale = DetectSpeedToKmhScale(speedCh.Unit, speedData);
            double brakeScale = brakeData != null ? DetectBrakeToUnitScale(brakeCh.Unit, brakeData) : 1.0;
            double thrScale = thrData != null ? DetectBrakeToUnitScale(thrCh.Unit, thrData) : 1.0;
            double distScale = DetectDistToMetersScale(distCh.Unit, distData);
            double steerScale = 1.0;
            if (steerData != null)
            {
                double maxAbsS = 0;
                for (int i = 0; i < steerData.Length; i += Math.Max(1, steerData.Length / 200))
                    if (Format.Finite(steerData[i])) maxAbsS = Math.Max(maxAbsS, Math.Abs(steerData[i]));
                if ((steerCh.Unit ?? "").Contains("%") || (maxAbsS > 1.5 && maxAbsS <= 105.0)) steerScale = 0.01;
                else if (maxAbsS > 105.0) steerScale = 1.0 / maxAbsS;
            }

            double rawTrackLen = EstimateExactTrackLengthFromRawWraps(distData, distCh.Frequency, distScale, speedData, speedCh.Frequency, speedScale);
            double totalDuration = Math.Min(
                distData.Length / (double)Math.Max(1, (int)distCh.Frequency),
                speedData.Length / (double)Math.Max(1, (int)speedCh.Frequency));
            if (!Format.Finite(totalDuration) || totalDuration < 15.0) return null;

            const double sampleRate = 25.0; // Clean 25 Hz matches LearningPump resolution
            int totalSamples = (int)Math.Floor(totalDuration * sampleRate);
            if (totalSamples < 40 || totalSamples > 300000) return null;

            // Remove GPS (0,0) dropouts before resampling so 10->25 Hz linear interpolation never draws origin spikes
            bool hasGps = latData != null && lonData != null && latData.Length >= 20 && lonData.Length >= 20;
            double lat0 = 0, lon0 = 0;
            if (hasGps)
            {
                int gpsLen = Math.Min(latData.Length, lonData.Length);
                double sLat = 0, sLon = 0; int cnt = 0;
                for (int i = 0; i < gpsLen; i++)
                {
                    if (!Format.Finite(latData[i]) || !Format.Finite(lonData[i])
                        || (Math.Abs(latData[i]) < 1e-6 && Math.Abs(lonData[i]) < 1e-6))
                    {
                        latData[i] = double.NaN;
                        lonData[i] = double.NaN;
                        continue;
                    }
                    sLat += latData[i]; sLon += lonData[i]; cnt++;
                }
                if (cnt >= 20) { lat0 = sLat / cnt; lon0 = sLon / cnt; } else hasGps = false;
            }
            const double EarthR = 6371000.0;
            double cosLat = Math.Cos(lat0 * Math.PI / 180.0);

            var all = new List<LearningSample>(totalSamples);
            var lapNums = lapData != null ? new int[totalSamples] : null;
            for (int i = 0; i < totalSamples; i++)
            {
                double t = i / sampleRate;
                double d = SampleDistanceCircular(distData, distCh.Frequency, distScale, rawTrackLen, t);
                double spd = SampleAt(speedData, speedCh.Frequency, t) * speedScale;
                if (!Format.Finite(d) || !Format.Finite(spd)) continue;
                double brk = brakeData != null ? Format.Clamp(SampleAt(brakeData, brakeCh.Frequency, t) * brakeScale, 0.0, 1.0) : double.NaN;
                double thr = thrData != null ? Format.Clamp(SampleAt(thrData, thrCh.Frequency, t) * thrScale, 0.0, 1.0) : double.NaN;
                double str = steerData != null ? Format.Clamp(SampleAt(steerData, steerCh.Frequency, t) * steerScale, -1.0, 1.0) : double.NaN;
                int gr = -1;
                if (gearData != null)
                {
                    double gv = SampleStep(gearData, gearCh.Frequency, t);
                    if (Format.Finite(gv) && gv >= 0 && gv <= 10) gr = (int)Math.Round(gv);
                }
                double px = double.NaN, pz = double.NaN;
                if (hasGps)
                {
                    double la = SampleAt(latData, latCh.Frequency, t);
                    double lo = SampleAt(lonData, lonCh.Frequency, t);
                    if (Format.Finite(la) && Format.Finite(lo))
                    {
                        px = (lo - lon0) * (Math.PI / 180.0) * EarthR * cosLat;
                        pz = -(la - lat0) * (Math.PI / 180.0) * EarthR;
                    }
                }
                all.Add(new LearningSample
                {
                    Time = t,
                    Distance = Math.Max(0.0, d),
                    X = px,
                    Z = pz,
                    Speed = Math.Max(0.0, spd),
                    Throttle = thr,
                    Brake = brk,
                    Steering = str,
                    Gear = gr
                });
                if (lapNums != null)
                {
                    double lv = SampleStep(lapData, lapCh.Frequency, t);
                    lapNums[all.Count - 1] = Format.Finite(lv) ? (int)Math.Round(lv) : -1;
                }
            }
            if (all.Count < 40) return null;

            // Segment into individual laps (handles per-lap wraps, cumulative + Lap Number, cumulative + .ldx beacons, or single-lap)
            var segs = new List<List<LearningSample>>();
            bool hasWraps = false;
            double maxSeen = 0;
            for (int i = 1; i < all.Count; i++)
            {
                if (all[i].Distance > maxSeen) maxSeen = all[i].Distance;
                if (all[i - 1].Distance > 800.0 && all[i].Distance < all[i - 1].Distance * 0.35) { hasWraps = true; break; }
            }
            if (hasWraps)
            {
                var cur = new List<LearningSample>(2048);
                cur.Add(all[0]);
                for (int i = 1; i < all.Count; i++)
                {
                    bool wrapped = all[i - 1].Distance > 800.0 && all[i].Distance < all[i - 1].Distance * 0.35;
                    bool lapChg = lapNums != null && i < lapNums.Length && lapNums[i] >= 0 && lapNums[i - 1] >= 0 && lapNums[i] > lapNums[i - 1];
                    if (wrapped || (lapChg && cur.Count >= 40 && all[i].Distance < 350.0))
                    {
                        if (cur.Count >= 40) segs.Add(cur);
                        cur = new List<LearningSample>(2048);
                    }
                    cur.Add(all[i]);
                }
                if (cur.Count >= 40) segs.Add(cur);
            }
            else if (lapNums != null)
            {
                var cur = new List<LearningSample>(2048);
                int curLap = lapNums[0];
                double lapOrigin = all[0].Distance;
                for (int i = 0; i < all.Count; i++)
                {
                    if (lapNums[i] != curLap)
                    {
                        if (cur.Count >= 40) segs.Add(cur);
                        cur = new List<LearningSample>(2048);
                        curLap = lapNums[i];
                        lapOrigin = all[i].Distance;
                    }
                    var s = all[i];
                    cur.Add(new LearningSample
                    {
                        Time = s.Time, Distance = Math.Max(0.0, s.Distance - lapOrigin),
                        X = s.X, Z = s.Z, Speed = s.Speed, Throttle = s.Throttle, Brake = s.Brake, Steering = s.Steering, Gear = s.Gear
                    });
                }
                if (cur.Count >= 40) segs.Add(cur);
            }
            else if (ldxBeaconTimes != null && ldxBeaconTimes.Length >= 2)
            {
                var cur = new List<LearningSample>(2048);
                int nextBeacon = 0;
                while (nextBeacon < ldxBeaconTimes.Length && ldxBeaconTimes[nextBeacon] <= all[0].Time) nextBeacon++;
                double lapOrigin = all[0].Distance;
                for (int i = 0; i < all.Count; i++)
                {
                    var s = all[i];
                    while (nextBeacon < ldxBeaconTimes.Length && s.Time >= ldxBeaconTimes[nextBeacon])
                    {
                        if (cur.Count >= 40) segs.Add(cur);
                        cur = new List<LearningSample>(2048);
                        nextBeacon++;
                        lapOrigin = s.Distance;
                    }
                    cur.Add(new LearningSample
                    {
                        Time = s.Time, Distance = Math.Max(0.0, s.Distance - lapOrigin),
                        X = s.X, Z = s.Z, Speed = s.Speed, Throttle = s.Throttle, Brake = s.Brake, Steering = s.Steering, Gear = s.Gear
                    });
                }
                if (cur.Count >= 40) segs.Add(cur);
            }
            else if (maxSeen >= 1000.0 && maxSeen <= 30000.0)
            {
                segs.Add(all);
            }
            if (segs.Count == 0) return null;

            double sessionLen = Format.Finite(rawTrackLen) && rawTrackLen >= 1000.0 && rawTrackLen <= 30000.0 ? rawTrackLen : 0.0;
            if (sessionLen <= 0.0)
            {
                var lens = new List<double>();
                for (int l = 0; l < segs.Count; l++)
                {
                    double mn = segs[l].Min(x => x.Distance), mx = segs[l].Max(x => x.Distance);
                    if (mn <= 250.0 && mx >= 1000.0 && mx <= 30000.0) lens.Add(mx);
                }
                if (lens.Count == 0) return null;
                lens.Sort();
                sessionLen = lens[Math.Min(lens.Count - 1, (int)Math.Floor((lens.Count - 1) * 0.75))];
            }
            // Round sessionLen BEFORE clamping/extrapolating endpoints so clean.Last().Distance == Session.Length exactly!
            sessionLen = Math.Round(sessionLen, 1);

            double edgeMargin = Math.Min(220.0, sessionLen * 0.06);
            double minCompleteMax = sessionLen - Math.Max(120.0, sessionLen * 0.04);
            List<LearningSample> bestSeg = null;
            double bestCompDur = double.MaxValue;
            bool bestTightCoverage = false;
            double bestEndSessionTime = 0;

            for (int l = 0; l < segs.Count; l++)
            {
                var ls = segs[l];
                if (ls.Count < 40) continue;
                double mn = double.MaxValue, mx = 0;
                bool stopped = false;
                for (int i = 0; i < ls.Count; i++)
                {
                    if (ls[i].Distance < mn) mn = ls[i].Distance;
                    if (ls[i].Distance > mx) mx = ls[i].Distance;
                    if (i > 5 && i < ls.Count - 5 && ls[i].Speed < 20.0) stopped = true;
                }
                if (stopped || mn > edgeMargin || mx < minCompleteMax || mx > sessionLen + 350.0) continue;
                double dur = ls[ls.Count - 1].Time - ls[0].Time;
                double preEst = ls[0].Distance > 0.1 ? ls[0].Distance / Math.Max(15.0, ls[0].Speed / 3.6) : 0.0;
                double postEst = ls[ls.Count - 1].Distance < sessionLen - 0.1 ? (sessionLen - ls[ls.Count - 1].Distance) / Math.Max(15.0, ls[ls.Count - 1].Speed / 3.6) : 0.0;
                double compDur = dur + preEst + postEst;
                if (!Format.Finite(compDur) || compDur < 25.0 || compDur > 900.0) continue;
                double avgKmh = (sessionLen / compDur) * 3.6;
                if (avgKmh < 45.0 || avgKmh > 315.0) continue;
                bool tight = mn <= 35.0 && mx >= sessionLen - 35.0;
                bool better = bestSeg == null
                    || (tight && !bestTightCoverage)
                    || (tight == bestTightCoverage && compDur < bestCompDur);
                if (better)
                {
                    bestCompDur = compDur;
                    bestTightCoverage = tight;
                    bestSeg = ls;
                    bestEndSessionTime = ls[ls.Count - 1].Time;
                }
            }
            if (bestSeg == null) return null;

            // Build strictly monotonic 0..sessionLen samples starting at (Distance=0, Time=0) with ZERO dt==0 duplicates!
            double t0 = bestSeg[0].Time;
            var clean = new List<LearningSample>(bestSeg.Count + 2);
            var firstPt = bestSeg[0];
            double preT = 0.0;
            double lastDist = -1.0, lastT = -1.0;
            if (firstPt.Distance > 1e-4)
            {
                preT = Math.Max(1e-3, firstPt.Distance / Math.Max(15.0, firstPt.Speed / 3.6));
                clean.Add(new LearningSample
                {
                    Distance = 0.0, Time = 0.0, X = firstPt.X, Z = firstPt.Z,
                    Speed = firstPt.Speed, Throttle = firstPt.Throttle, Brake = firstPt.Brake, Steering = firstPt.Steering, Gear = firstPt.Gear
                });
                lastDist = 0.0;
                lastT = 0.0;
            }
            for (int i = 0; i < bestSeg.Count; i++)
            {
                var s = bestSeg[i];
                double relT = preT + (s.Time - t0);
                double dist = Format.Clamp(s.Distance, 0.0, sessionLen);
                if (clean.Count == 0) { relT = 0.0; dist = 0.0; }
                else if (relT <= lastT + 1e-4 || dist < lastDist) continue;
                clean.Add(new LearningSample
                {
                    Distance = dist, Time = relT, X = s.X, Z = s.Z,
                    Speed = s.Speed, Throttle = s.Throttle, Brake = s.Brake, Steering = s.Steering, Gear = s.Gear
                });
                lastDist = dist;
                lastT = relT;
            }
            if (clean.Count < 30) return null;
            var lastPt = clean[clean.Count - 1];
            if (lastPt.Distance < sessionLen - 1e-4)
            {
                double extraT = Math.Max(1e-3, (sessionLen - lastPt.Distance) / Math.Max(15.0, lastPt.Speed / 3.6));
                clean.Add(new LearningSample
                {
                    Distance = sessionLen, Time = lastPt.Time + extraT, X = clean[0].X, Z = clean[0].Z,
                    Speed = lastPt.Speed, Throttle = lastPt.Throttle, Brake = lastPt.Brake, Steering = lastPt.Steering, Gear = lastPt.Gear
                });
            }
            else
            {
                lastPt.Distance = sessionLen;
            }
            double lapDuration = clean[clean.Count - 1].Time;

            // Read official sectors if present in .ld ("Last Sector*" lives AFTER the finish line; "Current Sector*" before it!)
            double sec1 = -1, sec2 = -1, sec3 = -1;
            if (s1Data != null && s1Ch != null)
            {
                bool isLast = (s1Ch.Name ?? "").IndexOf("Last", StringComparison.OrdinalIgnoreCase) >= 0;
                double sampleT = isLast && bestEndSessionTime + 0.5 < totalDuration
                    ? Math.Min(totalDuration - 0.1, bestEndSessionTime + 1.0)
                    : Math.Max(0.0, bestEndSessionTime - 1.0);
                double v1 = SampleStep(s1Data, s1Ch.Frequency, sampleT);
                if (Format.Finite(v1) && v1 > 5.0 && v1 < lapDuration) sec1 = Math.Round(v1, 3);
            }
            if (s2Data != null && s2Ch != null && sec1 > 0)
            {
                bool isLast = (s2Ch.Name ?? "").IndexOf("Last", StringComparison.OrdinalIgnoreCase) >= 0;
                double sampleT = isLast && bestEndSessionTime + 0.5 < totalDuration
                    ? Math.Min(totalDuration - 0.1, bestEndSessionTime + 1.0)
                    : Math.Max(0.0, bestEndSessionTime - 1.0);
                double v2 = SampleStep(s2Data, s2Ch.Frequency, sampleT);
                if (Format.Finite(v2) && v2 > sec1 + 5.0 && v2 < lapDuration)
                {
                    sec2 = Math.Round(v2 - sec1, 3);
                    sec3 = Math.Round(lapDuration - v2, 3);
                }
            }

            string trackName = !string.IsNullOrWhiteSpace(venue) ? venue : (!string.IsNullOrWhiteSpace(eventName) ? eventName : GuessTrackFromFileName(fileNameHint));
            string fileStem = Path.GetFileNameWithoutExtension(fileNameHint ?? "");
            category = BrakingDatabase.IdentifyCategory((vehicleType + " " + shortComment).Trim(), (vehicle + " " + vehicleType).Trim(), fileStem);
            string sid = Guid.NewGuid().ToString("N");
            string lid = Guid.NewGuid().ToString("N");

            return new LearningLap
            {
                Session = new LearningSession
                {
                    Version = 1,
                    Id = sid,
                    Track = trackName.Trim(),
                    Length = Math.Round(sessionLen, 1),
                    Mode = 1,
                    Player = driver ?? "",
                    StartedUtc = DateTime.UtcNow
                },
                Info = new LearningLapInfo
                {
                    Id = lid,
                    SessionId = sid,
                    DriverKey = "ref|" + BrakingDatabase.CanonicalCircuitId(trackName) + "|" + ((int)category),
                    Driver = string.IsNullOrWhiteSpace(driver) ? fileStem : driver.Trim(),
                    Car = string.IsNullOrWhiteSpace(vehicle) ? BrakingDatabase.CategoryName(category) : vehicle.Trim(),
                    Class = BrakingDatabase.CategoryName(category),
                    Number = 1,
                    GameLap = 1,
                    IsPlayer = false,
                    Completed = true,
                    StartObserved = true,
                    OfficialTime = true,
                    Time = Math.Round(lapDuration, 3),
                    Sector1 = sec1,
                    Sector2 = sec2,
                    Sector3 = sec3,
                    RecordedUtc = DateTime.UtcNow
                },
                Samples = clean.ToArray()
            };
        }

        internal static bool DetectWetTrack(double[] wetData, string wetUnit, double[] rainData, string rainUnit, string fileNameHint)
        {
            if (wetData != null && wetData.Length > 0)
            {
                bool pct = (wetUnit ?? "").Contains("%");
                double sum = 0; int cnt = 0;
                int step = Math.Max(1, wetData.Length / 200);
                for (int i = 0; i < wetData.Length; i += step)
                {
                    if (Format.Finite(wetData[i]) && wetData[i] >= 0) { sum += wetData[i]; cnt++; }
                }
                if (cnt > 0)
                {
                    double avg = sum / cnt;
                    double norm = (pct || avg > 1.05) ? avg / 100.0 : avg;
                    if (norm >= 0.08) return true;
                }
            }
            if (rainData != null && rainData.Length > 0)
            {
                bool pct = (rainUnit ?? "").Contains("%");
                double sum = 0; int cnt = 0;
                int step = Math.Max(1, rainData.Length / 200);
                for (int i = 0; i < rainData.Length; i += step)
                {
                    if (Format.Finite(rainData[i]) && rainData[i] >= 0) { sum += rainData[i]; cnt++; }
                }
                if (cnt > 0)
                {
                    double avg = sum / cnt;
                    double norm = (pct || avg > 1.05) ? avg / 100.0 : avg;
                    if (norm >= 0.04) return true;
                }
            }
            string stem = BrakingDatabase.NormalizeKey(Path.GetFileNameWithoutExtension(fileNameHint ?? ""));
            return BrakingDatabase.ContainsPhrase(stem, "wet") || BrakingDatabase.ContainsPhrase(stem, "rain") || BrakingDatabase.ContainsPhrase(stem, "chuva");
        }

        internal static double DetectSpeedToKmhScale(string unit, double[] data)
        {
            string u = (unit ?? "").Trim().ToLowerInvariant();
            if (u.Contains("m/s") || u == "mps") return 3.6;
            if (u.Contains("mph")) return 1.609344;
            if (u.Contains("km")) return 1.0;
            double maxV = 0;
            for (int i = 0; i < data.Length; i += Math.Max(1, data.Length / 200))
                if (Format.Finite(data[i]) && data[i] > maxV) maxV = data[i];
            return maxV > 10.0 && maxV <= 115.0 ? 3.6 : 1.0;
        }

        internal static double DetectBrakeToUnitScale(string unit, double[] data)
        {
            string u = (unit ?? "").Trim().ToLowerInvariant();
            if (u.Contains("%")) return 0.01;
            double maxB = 0;
            for (int i = 0; i < data.Length; i += Math.Max(1, data.Length / 400))
                if (Format.Finite(data[i]) && data[i] > maxB) maxB = data[i];
            if (maxB > 1.5 && maxB <= 105.0) return 0.01;
            if (maxB > 105.0) return 1.0 / maxB;
            return 1.0;
        }

        internal static double DetectDistToMetersScale(string unit, double[] data)
        {
            string u = (unit ?? "").Trim().ToLowerInvariant();
            if (u == "km") return 1000.0;
            double maxD = 0;
            for (int i = 0; i < data.Length; i += Math.Max(1, data.Length / 200))
                if (Format.Finite(data[i]) && data[i] > maxD) maxD = data[i];
            return maxD > 0.5 && maxD < 30.0 ? 1000.0 : 1.0;
        }

        internal static string GuessTrackFromFileName(string fileName)
        {
            string stem = Path.GetFileNameWithoutExtension(fileName ?? "").Replace('_', ' ').Replace('-', ' ').Trim();
            return string.IsNullOrWhiteSpace(stem) ? "Pista Importada" : stem;
        }
    }

    public static class BrakingBatchImporter
    {
        public static BrakingProfile BuildBestProfileFromTimeline(
            List<TelemetrySpeedSample> timeline,
            int[] lapNumbers,
            string trackName,
            BrakeCategory category,
            string sourcePrefix,
            bool hasPedal)
        {
            return BuildBestProfileFromTimeline(timeline, lapNumbers, trackName, category, sourcePrefix, hasPedal, 0.0, null);
        }

        public static BrakingProfile BuildBestProfileFromTimeline(
            List<TelemetrySpeedSample> timeline,
            int[] lapNumbers,
            string trackName,
            BrakeCategory category,
            string sourcePrefix,
            bool hasPedal,
            double knownTrackLength,
            double[] ldxBeaconTimes)
        {
            if (timeline == null || timeline.Count < 40) return null;

            // Detect whether Distance is per-lap (resets at Start/Finish) or cumulative across session
            var laps = SegmentLaps(timeline, lapNumbers, ldxBeaconTimes);
            if (laps.Count == 0) return null;

            // Determine canonical track length across the session BEFORE picking the fastest lap
            // so aborted 2200m half-laps can NEVER masquerade as a shorter faster full lap!
            double sessionTrackLen = Format.Finite(knownTrackLength) && knownTrackLength >= 1000.0 && knownTrackLength <= 30000.0
                ? knownTrackLength
                : 0.0;
            if (sessionTrackLen <= 0.0)
            {
                var candLens = new List<double>(laps.Count);
                for (int l = 0; l < laps.Count; l++)
                {
                    var ls = laps[l];
                    if (ls.Count < 40) continue;
                    double minD = double.MaxValue, maxD = 0.0;
                    for (int i = 0; i < ls.Count; i++)
                    {
                        if (ls[i].Distance < minD) minD = ls[i].Distance;
                        if (ls[i].Distance > maxD) maxD = ls[i].Distance;
                    }
                    if (minD <= 250.0 && maxD >= 1000.0 && maxD <= 30000.0)
                        candLens.Add(maxD);
                }
                if (candLens.Count == 0) return null;
                candLens.Sort();
                // Use 75th-percentile max distance so partial out/in laps never pull down the true full lap length
                sessionTrackLen = candLens[Math.Min(candLens.Count - 1, (int)Math.Floor((candLens.Count - 1) * 0.75))];
            }

            double edgeMargin = Math.Min(220.0, sessionTrackLen * 0.06);
            double minCompleteMaxD = sessionTrackLen - Math.Max(120.0, sessionTrackLen * 0.04);

            BrakingProfile best = null;
            for (int l = 0; l < laps.Count; l++)
            {
                var lapSamples = laps[l];
                if (lapSamples.Count < 40) continue;

                double minD = double.MaxValue, maxD = 0.0;
                bool stopped = false;
                for (int i = 0; i < lapSamples.Count; i++)
                {
                    if (lapSamples[i].Distance < minD) minD = lapSamples[i].Distance;
                    if (lapSamples[i].Distance > maxD) maxD = lapSamples[i].Distance;
                    if (i > 5 && i < lapSamples.Count - 5 && lapSamples[i].SpeedKmh < 20.0) stopped = true;
                }
                if (stopped || minD > edgeMargin || maxD < minCompleteMaxD || maxD > sessionTrackLen + 350.0) continue;

                double duration = lapSamples[lapSamples.Count - 1].Time - lapSamples[0].Time;
                if (!Format.Finite(duration) || duration < 25.0 || duration > 900.0) continue;
                double avgKmh = (sessionTrackLen / duration) * 3.6;
                if (!Format.Finite(avgKmh) || avgKmh < 45.0 || avgKmh > 315.0) continue;

                var zones = hasPedal
                    ? BrakingDatabase.ExtractZonesFromPedalSamples(lapSamples, sessionTrackLen)
                    : BrakingDatabase.ExtractZonesFromSpeedSamples(lapSamples, sessionTrackLen);
                if (zones.Length < 2) continue;

                if (best == null || duration < best.ReferenceLapTime)
                {
                    string cleanTrack = string.IsNullOrWhiteSpace(trackName) ? "Pista Importada" : trackName.Trim();
                    best = new BrakingProfile
                    {
                        TrackName = cleanTrack,
                        TrackLengthMeters = Math.Round(sessionTrackLen, 1),
                        Category = (int)category,
                        Source = (string.IsNullOrWhiteSpace(sourcePrefix) ? "Telemetria" : sourcePrefix) + " (" + Format.Lap(duration) + ")",
                        ReferenceLapTime = Math.Round(duration, 3),
                        FromPlayerPedal = hasPedal,
                        Zones = zones
                    };
                }
            }
            return best;
        }

        static List<List<TelemetrySpeedSample>> SegmentLaps(List<TelemetrySpeedSample> timeline, int[] lapNumbers, double[] ldxBeaconTimes)
        {
            var segments = new List<List<TelemetrySpeedSample>>();
            var cur = new List<TelemetrySpeedSample>(2048);

            // Check if distance wraps naturally (Lap Dist resets back near 0)
            bool hasWraps = false;
            double maxSeen = 0;
            for (int i = 1; i < timeline.Count; i++)
            {
                if (timeline[i].Distance > maxSeen) maxSeen = timeline[i].Distance;
                if (timeline[i - 1].Distance > 800.0 && timeline[i].Distance < timeline[i - 1].Distance * 0.35)
                {
                    hasWraps = true;
                    break;
                }
            }

            if (hasWraps)
            {
                cur.Add(timeline[0]);
                for (int i = 1; i < timeline.Count; i++)
                {
                    bool wrapped = timeline[i - 1].Distance > 800.0 && timeline[i].Distance < timeline[i - 1].Distance * 0.35;
                    bool lapChanged = lapNumbers != null && i < lapNumbers.Length && lapNumbers[i] >= 0 && lapNumbers[i - 1] >= 0 && lapNumbers[i] > lapNumbers[i - 1];
                    // Guard against double-splitting when Lap Number increments 1-3 frames after a Distance wrap
                    if (wrapped || (lapChanged && cur.Count >= 40 && timeline[i].Distance < 350.0))
                    {
                        if (cur.Count >= 40) segments.Add(cur);
                        cur = new List<TelemetrySpeedSample>(2048);
                    }
                    cur.Add(timeline[i]);
                }
                if (cur.Count >= 40) segments.Add(cur);
                return segments;
            }

            // Cumulative distance + Lap Number channel -> convert each lap to 0-based lap distance
            if (lapNumbers != null)
            {
                int curLap = lapNumbers[0];
                double lapOrigin = timeline[0].Distance;
                for (int i = 0; i < timeline.Count; i++)
                {
                    if (lapNumbers[i] != curLap)
                    {
                        if (cur.Count >= 40) segments.Add(cur);
                        cur = new List<TelemetrySpeedSample>(2048);
                        curLap = lapNumbers[i];
                        lapOrigin = timeline[i].Distance;
                    }
                    var s = timeline[i];
                    cur.Add(new TelemetrySpeedSample
                    {
                        Time = s.Time,
                        Distance = Math.Max(0.0, s.Distance - lapOrigin),
                        SpeedKmh = s.SpeedKmh,
                        Brake = s.Brake,
                        HasBrakePedal = s.HasBrakePedal
                    });
                }
                if (cur.Count >= 40) segments.Add(cur);
                return segments;
            }

            // Cumulative distance + .ldx XML beacon timestamps -> convert each beacon interval to 0-based lap distance
            if (ldxBeaconTimes != null && ldxBeaconTimes.Length >= 2)
            {
                int nextBeacon = 0;
                while (nextBeacon < ldxBeaconTimes.Length && ldxBeaconTimes[nextBeacon] <= timeline[0].Time) nextBeacon++;
                double lapOrigin = timeline[0].Distance;
                for (int i = 0; i < timeline.Count; i++)
                {
                    var s = timeline[i];
                    while (nextBeacon < ldxBeaconTimes.Length && s.Time >= ldxBeaconTimes[nextBeacon])
                    {
                        if (cur.Count >= 40) segments.Add(cur);
                        cur = new List<TelemetrySpeedSample>(2048);
                        nextBeacon++;
                        lapOrigin = s.Distance;
                    }
                    cur.Add(new TelemetrySpeedSample
                    {
                        Time = s.Time,
                        Distance = Math.Max(0.0, s.Distance - lapOrigin),
                        SpeedKmh = s.SpeedKmh,
                        Brake = s.Brake,
                        HasBrakePedal = s.HasBrakePedal
                    });
                }
                if (cur.Count >= 40) segments.Add(cur);
                return segments;
            }

            // Single-lap file without wrap (starts near 0, ends at track length)
            if (maxSeen >= 1000.0 && maxSeen <= 30000.0)
                segments.Add(timeline);
            return segments;
        }

        public static BrakingProfile ParseCsv(string csvText, string fileNameHint)
        {
            if (string.IsNullOrWhiteSpace(csvText)) return null;
            using (var reader = new StringReader(csvText))
                return ParseCsvReader(reader, fileNameHint);
        }

        public static BrakingProfile ParseCsvFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
            using (var reader = new StreamReader(filePath, Encoding.UTF8, true))
                return ParseCsvReader(reader, Path.GetFileName(filePath));
        }

        static BrakingProfile ParseCsvReader(TextReader reader, string fileNameHint)
        {
            if (reader == null) return null;
            string venue = "", vehicle = "", driver = "";
            string[] headers = null;
            string[] units = null;
            string pendingFirstDataLine = null;
            char sep = ',';
            string line;
            int headerLinesRead = 0;
            while ((line = reader.ReadLine()) != null && headerLinesRead < 40)
            {
                headerLinesRead++;
                string trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                char metaSep = trimmed.Count(c => c == ';') > trimmed.Count(c => c == ',') ? ';' : ',';
                if (trimmed.StartsWith("\"Venue\"", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("Venue", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = SplitCsvLine(trimmed, metaSep);
                    if (parts.Length >= 2) venue = parts[1];
                    continue;
                }
                if (trimmed.StartsWith("\"Vehicle\"", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("Vehicle", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = SplitCsvLine(trimmed, metaSep);
                    if (parts.Length >= 2) vehicle = parts[1];
                    continue;
                }
                if (trimmed.StartsWith("\"Driver\"", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("Driver", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = SplitCsvLine(trimmed, metaSep);
                    if (parts.Length >= 2) driver = parts[1];
                    continue;
                }

                var cols = SplitCsvLine(trimmed, metaSep);
                if (cols.Length >= 3
                    && FindCol(cols, new[] { "Lap Dist", "Lap Distance", "Corr Dist", "Distance" }, new[] { "wheel", "susp", "ride", "brake", "pit", "delta" }) >= 0
                    && FindCol(cols, new[] { "Ground Speed", "Corr Speed", "Vehicle Speed", "Car Speed", "Speed" }, new[] { "engine", "wind", "wheel", "pit", "lim" }) >= 0)
                {
                    sep = metaSep;
                    headers = cols;
                    string nextLine = reader.ReadLine();
                    if (nextLine != null)
                    {
                        var maybeUnits = SplitCsvLine(nextLine.Trim(), sep);
                        double dummy;
                        if (maybeUnits.Length > 0 && !TryParseDouble(maybeUnits[0], out dummy))
                            units = maybeUnits;
                        else
                            pendingFirstDataLine = nextLine; // Preserve row 1 when CSV has no units row!
                    }
                    break;
                }
            }
            if (headers == null) return null;

            int iTime = FindCol(headers, new[] { "Time", "Elapsed", "Session Time" }, new[] { "lap", "sector", "delta" });
            int iDist = FindCol(headers, new[] { "Lap Dist", "Lap Distance", "Corr Dist", "Distance" }, new[] { "wheel", "susp", "ride", "brake", "pit", "delta" });
            int iSpeed = FindCol(headers, new[] { "Ground Speed", "Corr Speed", "Vehicle Speed", "Car Speed", "Speed" }, new[] { "engine", "wind", "wheel", "pit", "lim" });
            int iBrake = FindCol(headers, new[] { "Brake Pos", "Unfiltered Brake", "Brake Pedal Pos", "Brake Pedal", "Brake Raw", "Brake" }, new[] { "temp", "bias", "disc", "rotor", "wear", "duct", "bal" });
            int iLap = FindCol(headers, new[] { "Lap Number", "Lap" }, new[] { "dist", "time", "fuel", "gain", "best", "last", "sector", "delta" });
            if (iDist < 0 || iSpeed < 0) return null;

            var rawD = new List<double>(4096);
            var rawS = new List<double>(4096);
            var rawB = new List<double>(4096);
            var rawT = new List<double>(4096);
            var rawL = new List<int>(4096);
            int rowIdx = 0;

            while (rowIdx < 1500000)
            {
                if (pendingFirstDataLine != null)
                {
                    line = pendingFirstDataLine;
                    pendingFirstDataLine = null;
                }
                else
                {
                    line = reader.ReadLine();
                    if (line == null) break;
                }
                if (string.IsNullOrWhiteSpace(line)) continue;
                var cols = SplitCsvLine(line, sep);
                if (cols.Length <= Math.Max(iDist, iSpeed)) continue;
                double d, s;
                if (!TryParseDouble(cols[iDist], out d) || !TryParseDouble(cols[iSpeed], out s)) continue;
                double t = iTime >= 0 && iTime < cols.Length && TryParseDouble(cols[iTime], out t) ? t : rowIdx * 0.04;
                double b = 0;
                if (iBrake >= 0 && iBrake < cols.Length) TryParseDouble(cols[iBrake], out b);
                int lap = -1;
                if (iLap >= 0 && iLap < cols.Length)
                {
                    double lv;
                    if (TryParseDouble(cols[iLap], out lv)) lap = (int)Math.Round(lv);
                }
                rawT.Add(t);
                rawD.Add(d);
                rawS.Add(s);
                rawB.Add(b);
                rawL.Add(lap);
                rowIdx++;
            }
            if (rawD.Count < 40) return null;

            double[] arrD = rawD.ToArray();
            double[] arrS = rawS.ToArray();
            double[] arrB = rawB.ToArray();
            double speedScale = MotecLdReader.DetectSpeedToKmhScale(units != null && iSpeed < units.Length ? units[iSpeed] : "", arrS);
            double brakeScale = iBrake >= 0 ? MotecLdReader.DetectBrakeToUnitScale(units != null && iBrake < units.Length ? units[iBrake] : "", arrB) : 1.0;
            double distScale = MotecLdReader.DetectDistToMetersScale(units != null && iDist < units.Length ? units[iDist] : "", arrD);

            var timeline = new List<TelemetrySpeedSample>(arrD.Length);
            for (int i = 0; i < arrD.Length; i++)
            {
                timeline.Add(new TelemetrySpeedSample
                {
                    Time = rawT[i],
                    Distance = Math.Max(0.0, arrD[i] * distScale),
                    SpeedKmh = Math.Max(0.0, arrS[i] * speedScale),
                    Brake = iBrake >= 0 ? Format.Clamp(arrB[i] * brakeScale, 0.0, 1.0) : 0.0,
                    HasBrakePedal = iBrake >= 0
                });
            }

            string trackName = !string.IsNullOrWhiteSpace(venue) ? venue : MotecLdReader.GuessTrackFromFileName(fileNameHint);
            string fileStem = Path.GetFileNameWithoutExtension(fileNameHint ?? "");
            var category = BrakingDatabase.IdentifyCategory("", vehicle, fileStem);
            string srcPrefix = !string.IsNullOrWhiteSpace(driver) ? driver + " · CSV" : Path.GetFileNameWithoutExtension(fileNameHint ?? "CSV");
            return BuildBestProfileFromTimeline(timeline, iLap >= 0 ? rawL.ToArray() : null, trackName, category, srcPrefix, iBrake >= 0);
        }

        static string[] SplitCsvLine(string line, char sep)
        {
            var parts = new List<string>(16);
            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') { inQuotes = !inQuotes; continue; }
                if (c == sep && !inQuotes) { parts.Add(sb.ToString().Trim()); sb.Length = 0; continue; }
                sb.Append(c);
            }
            parts.Add(sb.ToString().Trim());
            return parts.ToArray();
        }

        static int FindCol(string[] cols, string[] names, string[] excluded)
        {
            for (int n = 0; n < names.Length; n++)
                for (int i = 0; i < cols.Length; i++)
                    if (string.Equals(cols[i], names[n], StringComparison.OrdinalIgnoreCase)) return i;
            for (int n = 0; n < names.Length; n++)
            {
                string want = names[n].ToLowerInvariant();
                if (want.Length < 4) continue;
                for (int i = 0; i < cols.Length; i++)
                {
                    string low = (cols[i] ?? "").ToLowerInvariant();
                    if (!low.Contains(want)) continue;
                    bool skip = false;
                    if (excluded != null)
                    {
                        for (int e = 0; e < excluded.Length; e++)
                            if (low.Contains(excluded[e])) { skip = true; break; }
                    }
                    if (!skip) return i;
                }
            }
            return -1;
        }

        static bool TryParseDouble(string text, out double val)
        {
            return double.TryParse((text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out val) && Format.Finite(val);
        }

        // Optional local bridge for LMU native .duckdb files when Python + duckdb package is installed on the machine.
        static BrakingProfile TryParseDuckDbViaPython(string path, out bool pythonDuckDbAvailable)
        {
            pythonDuckDbAvailable = false;
            try
            {
                string script =
                    "import sys, duckdb, csv, math\n" +
                    "con = duckdb.connect(sys.argv[1], read_only=True)\n" +
                    "tables = [r[0] for r in con.execute('SHOW TABLES').fetchall()]\n" +
                    "def find_tbl(cands):\n" +
                    "  for c in cands:\n" +
                    "    for t in tables:\n" +
                    "      if t.lower() == c.lower(): return t\n" +
                    "  for c in cands:\n" +
                    "    for t in tables:\n" +
                    "      if c.lower() in t.lower(): return t\n" +
                    "  return None\n" +
                    "dist_t = find_tbl(['Lap Dist', 'LapDist', 'Lap Distance'])\n" +
                    "spd_t = find_tbl(['Ground Speed', 'GroundSpeed', 'Vehicle Speed'])\n" +
                    "brk_t = find_tbl(['Brake', 'Brake Pos', 'Unfiltered Brake'])\n" +
                    "if not dist_t or not spd_t: sys.exit(2)\n" +
                    "freqs = {}\n" +
                    "ch_t = find_tbl(['channelsList', 'channels'])\n" +
                    "if ch_t:\n" +
                    "  try:\n" +
                    "    for r in con.execute('SELECT * FROM \"' + ch_t + '\"').fetchall():\n" +
                    "      if len(r) >= 2:\n" +
                    "        try: freqs[str(r[0]).lower()] = float(r[1])\n" +
                    "        except: pass\n" +
                    "  except: pass\n" +
                    "meta_t = find_tbl(['metadata', 'meta', 'session'])\n" +
                    "venue, car = '', ''\n" +
                    "if meta_t:\n" +
                    "  for r in con.execute('SELECT * FROM \"' + meta_t + '\"').fetchall():\n" +
                    "    if len(r) < 2: continue\n" +
                    "    ks = str(r[0]).lower()\n" +
                    "    if 'track' in ks or 'venue' in ks: venue = str(r[1])\n" +
                    "    elif 'car' in ks or 'vehicle' in ks: car = str(r[1])\n" +
                    "d_vals = [float(r[-1]) for r in con.execute('SELECT * FROM \"' + dist_t + '\"').fetchall()]\n" +
                    "s_vals = [float(r[-1]) for r in con.execute('SELECT * FROM \"' + spd_t + '\"').fetchall()]\n" +
                    "b_vals = [float(r[-1]) for r in con.execute('SELECT * FROM \"' + brk_t + '\"').fetchall()] if brk_t else []\n" +
                    "df = freqs.get(dist_t.lower(), 10.0) or 10.0\n" +
                    "sf = freqs.get(spd_t.lower(), 50.0) or 50.0\n" +
                    "bf = freqs.get(brk_t.lower(), 50.0) if brk_t else 50.0\n" +
                    "dur = min(len(d_vals)/df, len(s_vals)/sf, len(b_vals)/bf if b_vals else 1e9)\n" +
                    "rate = min(50.0, max(20.0, bf if b_vals else sf))\n" +
                    "n = int(dur * rate)\n" +
                    "def samp(arr, f, t):\n" +
                    "  idx = t * f\n" +
                    "  lo = max(0, min(len(arr)-1, int(idx)))\n" +
                    "  hi = min(len(arr)-1, lo+1)\n" +
                    "  return arr[lo] + (arr[hi]-arr[lo])*(idx-lo)\n" +
                    "w = csv.writer(sys.stdout)\n" +
                    "if venue: w.writerow(['Venue', venue])\n" +
                    "if car: w.writerow(['Vehicle', car])\n" +
                    "w.writerow(['Time', 'Lap Dist', 'Ground Speed', 'Brake'])\n" +
                    "for i in range(n):\n" +
                    "  t = i / rate\n" +
                    "  dv = d_vals[min(len(d_vals)-1, int(t*df))]\n" +
                    "  sv = samp(s_vals, sf, t)\n" +
                    "  bv = samp(b_vals, bf, t) if b_vals else 0.0\n" +
                    "  w.writerow([round(t, 4), dv, sv, bv])\n";

                var psi = new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = "-c \"" + script.Replace("\"", "\\\"") + "\" \"" + path.Replace("\"", "") + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return null;
                    var errSb = new StringBuilder();
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null && errSb.Length < 4096) errSb.AppendLine(e.Data);
                    };
                    p.BeginErrorReadLine();
                    string stdout = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return null; }
                    string stderr = errSb.ToString();
                    if (stderr.IndexOf("No module named", StringComparison.OrdinalIgnoreCase) >= 0)
                        return null;
                    pythonDuckDbAvailable = true;
                    if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout)) return null;
                    return ParseCsv(stdout, Path.GetFileName(path));
                }
            }
            catch
            {
                return null;
            }
        }

        sealed class PendingRefLap
        {
            public LearningLap Lap;
            public BrakeCategory Category;
            public bool IsWet;
        }

        public static LearningReferenceStore ReferenceLapStore = LearningReferenceStore.Default;

        static void AccumulateBestRefLap(List<PendingRefLap> list, byte[] ldBytes, string fileNameHint, double[] beacons)
        {
            if (ReferenceLapStore == null || ldBytes == null) return;
            try
            {
                BrakeCategory cat;
                bool wet;
                var lap = MotecLdReader.ParseFullLearningLap(ldBytes, fileNameHint, beacons, out cat, out wet);
                if (lap == null || lap.Session == null || lap.Info == null) return;
                string canon = BrakingDatabase.CanonicalCircuitId(lap.Session.Track);
                for (int i = 0; i < list.Count; i++)
                {
                    var cur = list[i];
                    if (cur.Category == cat && cur.IsWet == wet
                        && BrakingDatabase.CanonicalCircuitId(cur.Lap.Session.Track) == canon
                        && Math.Abs(cur.Lap.Session.Length - lap.Session.Length) <= BrakingDatabase.LayoutMatchToleranceMeters)
                    {
                        if (lap.Info.Time < cur.Lap.Info.Time)
                            list[i] = new PendingRefLap { Lap = lap, Category = cat, IsWet = wet };
                        return;
                    }
                }
                list.Add(new PendingRefLap { Lap = lap, Category = cat, IsWet = wet });
            }
            catch { }
        }

        public static BrakingBatchImportReport ImportPaths(IEnumerable<string> inputs, int targetSlot, bool overwriteSlower)
        {
            var report = new BrakingBatchImportReport();
            if (inputs == null) return report;

            var files = new List<string>();
            foreach (string raw in inputs)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                if (Directory.Exists(raw))
                {
                    try
                    {
                        foreach (string f in Directory.EnumerateFiles(raw, "*.*", SearchOption.AllDirectories))
                        {
                            string ext = Path.GetExtension(f).ToLowerInvariant();
                            if (ext == ".ld" || ext == ".zip" || ext == ".csv" || ext == ".duckdb")
                                files.Add(f);
                        }
                    }
                    catch { }
                }
                else if (File.Exists(raw))
                {
                    files.Add(raw);
                }
            }

            var bestList = new List<BrakingProfile>();
            var bestRefLaps = new List<PendingRefLap>();
            bool duckDbChecked = false;
            bool duckDbSupported = true;

            for (int i = 0; i < files.Count; i++)
            {
                string file = files[i];
                string ext = Path.GetExtension(file).ToLowerInvariant();
                report.FilesScanned++;

                try
                {
                    if (ext == ".ld")
                    {
                        double[] beacons = null;
                        string ldxPath = Path.ChangeExtension(file, ".ldx");
                        if (File.Exists(ldxPath))
                        {
                            try { beacons = MotecLdReader.ParseLdxBeacons(File.ReadAllText(ldxPath, Encoding.UTF8)); } catch { }
                        }
                        byte[] ldBytes = File.ReadAllBytes(file);
                        var prof = MotecLdReader.Parse(ldBytes, Path.GetFileName(file), beacons);
                        if (prof != null)
                        {
                            AccumulateBest(bestList, prof);
                            AccumulateBestRefLap(bestRefLaps, ldBytes, Path.GetFileName(file), beacons);
                        }
                        else report.FilesUnsupported++;
                    }
                    else if (ext == ".csv")
                    {
                        var prof = ParseCsvFile(file);
                        if (prof != null) AccumulateBest(bestList, prof);
                        else report.FilesUnsupported++;
                    }
                    else if (ext == ".zip")
                    {
                        bool anyInZip = false;
                        using (var fs = File.OpenRead(file))
                        using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                        {
                            // Pre-index .ldx XML beacon files inside the zip by stem
                            var zipLdx = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
                            foreach (var entry in zip.Entries)
                            {
                                if (string.IsNullOrEmpty(entry.Name) || entry.Length <= 0 || entry.Length > 4 * 1024 * 1024) continue;
                                if (!string.Equals(Path.GetExtension(entry.Name), ".ldx", StringComparison.OrdinalIgnoreCase)) continue;
                                try
                                {
                                    using (var sr = new StreamReader(entry.Open(), Encoding.UTF8, true))
                                    {
                                        var b = MotecLdReader.ParseLdxBeacons(sr.ReadToEnd());
                                        if (b != null) zipLdx[Path.GetFileNameWithoutExtension(entry.Name)] = b;
                                    }
                                }
                                catch { }
                            }

                            foreach (var entry in zip.Entries)
                            {
                                if (string.IsNullOrEmpty(entry.Name) || entry.Length <= 0 || entry.Length > 128L * 1024 * 1024) continue;
                                string eExt = Path.GetExtension(entry.Name).ToLowerInvariant();
                                if (eExt != ".ld" && eExt != ".csv" && eExt != ".duckdb") continue;

                                if (eExt == ".duckdb")
                                {
                                    if (!duckDbSupported) { report.DuckDbSkipped++; continue; }
                                    string tmpDuck = Path.Combine(Path.GetTempPath(), "arts-duck-" + Guid.NewGuid().ToString("N") + ".duckdb");
                                    try
                                    {
                                        using (var es = entry.Open())
                                        using (var dfs = File.Create(tmpDuck))
                                            es.CopyTo(dfs);
                                        bool avail;
                                        var dProf = TryParseDuckDbViaPython(tmpDuck, out avail);
                                        if (!duckDbChecked) { duckDbChecked = true; duckDbSupported = avail; }
                                        if (dProf != null) { AccumulateBest(bestList, dProf); anyInZip = true; }
                                        else if (!avail) report.DuckDbSkipped++;
                                    }
                                    finally
                                    {
                                        try { if (File.Exists(tmpDuck)) File.Delete(tmpDuck); } catch { }
                                    }
                                    continue;
                                }

                                using (var ms = new MemoryStream())
                                using (var es = entry.Open())
                                {
                                    es.CopyTo(ms);
                                    double[] beacons;
                                    zipLdx.TryGetValue(Path.GetFileNameWithoutExtension(entry.Name), out beacons);
                                    byte[] rawBytes = ms.ToArray();
                                    var prof = eExt == ".ld"
                                        ? MotecLdReader.Parse(rawBytes, entry.Name, beacons)
                                        : ParseCsv(Encoding.UTF8.GetString(rawBytes), entry.Name);
                                    if (prof != null)
                                    {
                                        AccumulateBest(bestList, prof);
                                        if (eExt == ".ld") AccumulateBestRefLap(bestRefLaps, rawBytes, entry.Name, beacons);
                                        anyInZip = true;
                                    }
                                }
                            }
                        }
                        if (!anyInZip) report.FilesUnsupported++;
                    }
                    else if (ext == ".duckdb")
                    {
                        if (!duckDbSupported)
                        {
                            report.DuckDbSkipped++;
                            continue;
                        }
                        bool avail;
                        var prof = TryParseDuckDbViaPython(file, out avail);
                        if (!duckDbChecked) { duckDbChecked = true; duckDbSupported = avail; }
                        if (prof != null) AccumulateBest(bestList, prof);
                        else if (!avail) report.DuckDbSkipped++;
                        else report.FilesUnsupported++;
                    }
                    else
                    {
                        report.FilesUnsupported++;
                    }
                }
                catch
                {
                    report.FilesUnsupported++;
                }
            }

            int slot = BrakingSlot.Normalize(targetSlot);
            int saved, skipped;
            if (BrakingDatabase.SaveBatch(bestList, slot, overwriteSlower, out saved, out skipped, report.ImportedLabels))
            {
                report.ProfilesImported = saved;
                report.ProfilesSkippedSlower = skipped;
            }
            var refStore = ReferenceLapStore;
            if (refStore != null && bestRefLaps.Count > 0)
            {
                for (int i = 0; i < bestRefLaps.Count; i++)
                    refStore.SaveReferenceLap(bestRefLaps[i].Lap, bestRefLaps[i].Category, bestRefLaps[i].IsWet, overwriteSlower);
            }
            return report;
        }

        static void AccumulateBest(List<BrakingProfile> list, BrakingProfile candidate)
        {
            if (candidate == null) return;
            string canon = BrakingDatabase.CanonicalCircuitId(candidate.TrackName);
            for (int i = 0; i < list.Count; i++)
            {
                var cur = list[i];
                if (cur.Category == candidate.Category
                    && cur.IsWet == candidate.IsWet
                    && BrakingDatabase.CanonicalCircuitId(cur.TrackName) == canon
                    && Math.Abs(cur.TrackLengthMeters - candidate.TrackLengthMeters) <= BrakingDatabase.LayoutMatchToleranceMeters)
                {
                    if (candidate.ReferenceLapTime < cur.ReferenceLapTime)
                        list[i] = candidate;
                    return;
                }
            }
            list.Add(candidate);
        }
    }
}

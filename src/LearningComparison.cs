using System;
using System.Collections.Generic;
using System.Linq;

namespace Arthur.LmuOverlay
{
    public sealed class LearningSegment
    {
        public int Index;
        public double Start,End,TimeA=double.NaN,TimeB=double.NaN,Delta=double.NaN;
        public bool Available { get { return Format.Finite(Delta); } }
    }

    public sealed class LearningLossZone
    {
        public int Rank;
        public double StartMeters;
        public double EndMeters;
        public double FocusMeters;
        public double TimeLostSec;
        public double SpeedDiffMinKmh = double.NaN;
        public double BrakeDiffMeters = double.NaN;
        public string Diagnosis = "";
    }

    public sealed class LearningCursorSnapshot
    {
        public double DistanceA = double.NaN;
        public double DistanceB = double.NaN;
        public double TimeA = double.NaN, TimeB = double.NaN, Delta = double.NaN;
        public double SpeedA = double.NaN, SpeedB = double.NaN;
        public double ThrottleA = double.NaN, ThrottleB = double.NaN;
        public double BrakeA = double.NaN, BrakeB = double.NaN;
        public double SteeringA = double.NaN, SteeringB = double.NaN;
        public int GearA = -1, GearB = -1;
        public double AX = double.NaN, AZ = double.NaN, BX = double.NaN, BZ = double.NaN;
        public double HeadingA = double.NaN, HeadingB = double.NaN;
        public bool ValidA, ValidB;
    }

    public sealed class LearningComparison
    {
        public LearningLap A,B;
        public LearningSample[] AlignedSamplesB = new LearningSample[0];
        public bool CoordinatesAligned;
        public LearningSegment[] Segments;
        public LearningLossZone[] TopLosses = new LearningLossZone[0];
        public double[] Distance,Delta,SpeedA,SpeedB;
        public double[] TimeA,TimeB,ThrottleA,ThrottleB,BrakeA,BrakeB,SteeringA,SteeringB;
        public int[] GearA,GearB;
        public bool HasPedalsA,HasPedalsB,HasSteeringA,HasSteeringB;
        public double LapDurationA = double.NaN, LapDurationB = double.NaN;
        public double FirstValidTimeA = 0.0;
        public int Available { get { return Segments.Count(s=>s.Available); } }
        public double Length { get { return A.Session.Length; } }

        public static LearningLapInfo Best(IEnumerable<LearningLapInfo> laps)
        { return laps.Where(l=>l.Valid && l.Time>0).OrderBy(l=>l.Time).ThenByDescending(l=>l.StartObserved && !l.HasGaps).FirstOrDefault(); }

        public static LearningComparison Build(LearningLap a,LearningLap b,int size)
        { return Build(a,b,size,false); }

        public static LearningComparison Build(LearningLap a,LearningLap b,int size,bool allowCrossSession)
        {
            if(a==null || b==null || a.Session==null || b.Session==null)
                throw new InvalidOperationException("Selecione duas voltas válidas para comparar.");
            if(!allowCrossSession)
            {
                if(a.Session.Id!=b.Session.Id || a.Session.Track!=b.Session.Track || !Format.Finite(b.Session.Length) || Math.Abs(a.Session.Length-b.Session.Length)>.5)
                    throw new InvalidOperationException("Selecione duas voltas da mesma sessão e traçado.");
            }
            else
            {
                string canonA = BrakingDatabase.CanonicalCircuitId(a.Session.Track);
                string canonB = BrakingDatabase.CanonicalCircuitId(b.Session.Track);
                if(string.IsNullOrEmpty(canonA) || canonA != canonB
                    || !Format.Finite(b.Session.Length) || b.Session.Length < 100
                    || Math.Abs(a.Session.Length - b.Session.Length) > BrakingDatabase.LayoutMatchToleranceMeters)
                    throw new InvalidOperationException("As duas voltas precisam ser do mesmo circuito e layout.");
            }
            double length=a.Session.Length;
            if(!Format.Finite(length) || length<100 || length>100000 || size<50 || size>1000)
                throw new InvalidOperationException("Distância de comparação inválida.");

            // Normalize B's distance whenever cross-session / MoTeC .ld length differs even slightly (e.g. 0.04m rounding)
            double bLen = b.Session.Length;
            LearningSample[] bForTiming = b.Samples ?? new LearningSample[0];
            if(allowCrossSession && Format.Finite(bLen) && bLen>100 && Math.Abs(bLen-length)>1e-6)
            {
                double ratio = length / bLen;
                var scaled = new LearningSample[bForTiming.Length];
                for(int i=0;i<bForTiming.Length;i++)
                {
                    var s = bForTiming[i];
                    double sd = s.Distance * ratio;
                    if(Math.Abs(sd - length) <= 1e-4) sd = length;
                    scaled[i] = new LearningSample
                    {
                        Distance = sd, Time = s.Time, X = s.X, Z = s.Z, Speed = s.Speed,
                        Throttle = s.Throttle, Brake = s.Brake, Steering = s.Steering, Gear = s.Gear, BreakBefore = s.BreakBefore
                    };
                }
                bForTiming = scaled;
            }

            var ta=new Passage(a.Samples,length);
            var tb=new Passage(bForTiming,length);
            int count=(int)Math.Ceiling(length/size);
            var result=new LearningComparison { A=a,B=b,Segments=new LearningSegment[count] };
            for(int i=0;i<count;i++)
            {
                var s=new LearningSegment { Index=i,Start=i*size,End=Math.Min((i+1)*size,length) };
                s.TimeA=ta.Duration(s.Start,s.End);s.TimeB=tb.Duration(s.Start,s.End);s.Delta=s.TimeA-s.TimeB;
                result.Segments[i]=s;
            }

            int points=Math.Min(4001,(int)(length/10)+2);
            result.Distance=new double[points];
            result.Delta=new double[points];
            result.TimeA=new double[points];
            result.TimeB=new double[points];
            result.SpeedA=new double[points];
            result.SpeedB=new double[points];
            result.ThrottleA=new double[points];
            result.ThrottleB=new double[points];
            result.BrakeA=new double[points];
            result.BrakeB=new double[points];
            result.SteeringA=new double[points];
            result.SteeringB=new double[points];
            result.GearA=new int[points];
            result.GearB=new int[points];

            for(int i=0;i<points;i++)
            {
                double d=length*i/(points-1);
                result.Distance[i]=d;
                double tA=ta.At(d,Channel.Time), tB=tb.At(d,Channel.Time);
                result.TimeA[i]=tA;
                result.TimeB[i]=tB;
                result.Delta[i]=tA-tB;
                result.SpeedA[i]=ta.At(d,Channel.Speed);
                result.SpeedB[i]=tb.At(d,Channel.Speed);
                double thrA=ta.At(d,Channel.Throttle), thrB=tb.At(d,Channel.Throttle);
                double brkA=ta.At(d,Channel.Brake), brkB=tb.At(d,Channel.Brake);
                double strA=ta.At(d,Channel.Steering), strB=tb.At(d,Channel.Steering);
                result.ThrottleA[i]=thrA; result.ThrottleB[i]=thrB;
                result.BrakeA[i]=brkA; result.BrakeB[i]=brkB;
                result.SteeringA[i]=strA; result.SteeringB[i]=strB;
                result.GearA[i]=ta.GearAt(d);
                result.GearB[i]=tb.GearAt(d);
                if(Format.Finite(thrA) || Format.Finite(brkA)) result.HasPedalsA=true;
                if(Format.Finite(thrB) || Format.Finite(brkB)) result.HasPedalsB=true;
                if(Format.Finite(strA)) result.HasSteeringA=true;
                if(Format.Finite(strB)) result.HasSteeringB=true;
            }

            result.LapDurationA = a.Info!=null && a.Info.Time>0 ? a.Info.Time : (a.Samples!=null && a.Samples.Length>0 ? a.Samples[a.Samples.Length-1].Time : double.NaN);
            result.LapDurationB = b.Info!=null && b.Info.Time>0 ? b.Info.Time : (bForTiming.Length>0 ? bForTiming[bForTiming.Length-1].Time : double.NaN);
            for(int i=0;i<result.TimeA.Length;i++) { if(Format.Finite(result.TimeA[i])) { result.FirstValidTimeA=result.TimeA[i]; break; } }

            if(allowCrossSession)
            {
                bool aligned;
                result.AlignedSamplesB = AlignTrackBToA(a.Samples, bForTiming, length, out aligned);
                result.CoordinatesAligned = aligned;
            }
            else
            {
                result.AlignedSamplesB = bForTiming;
                result.CoordinatesAligned = false;
            }
            result.TopLosses = DetectTopLossZones(result);
            return result;
        }

        static bool ValidCoord(LearningSample s)
        { return s!=null && Format.Finite(s.X) && Format.Finite(s.Z) && Math.Abs(s.X)<1e6 && Math.Abs(s.Z)<1e6 && (Math.Abs(s.X)>1e-6 || Math.Abs(s.Z)>1e-6); }

        static bool InterpolatePos(LearningSample[] samples, double dist, out double x, out double z, out double heading)
        {
            x = z = heading = double.NaN;
            if(samples==null || samples.Length<2) return false;
            // Never clamp out-of-range partial laps onto endpoint coordinates (prevents warping Procrustes & teleporting ghosts!)
            if(dist < samples[0].Distance - 1.0 || dist > samples[samples.Length - 1].Distance + 1.0) return false;
            int lo = 0, hi = samples.Length - 1;
            while(lo < hi - 1)
            {
                int mid = (lo + hi) >> 1;
                if(samples[mid].Distance <= dist) lo = mid; else hi = mid;
            }
            var a = samples[lo];
            var b = samples[hi];
            if(!ValidCoord(a) || !ValidCoord(b)) return false;
            if(a.Distance < dist - 0.5 && b.Distance > dist + 0.5 && !LearningContinuity.Link(a, b)) return false;
            double dd = b.Distance - a.Distance;
            double frac = dd > 1e-4 ? Format.Clamp((dist - a.Distance) / dd, 0.0, 1.0) : 0.0;
            x = a.X + (b.X - a.X) * frac;
            z = a.Z + (b.Z - a.Z) * frac;

            // Smooth heading over ~12m span so car miniature points steadily along the track
            int back = lo, fwd = hi;
            while(back > 0 && dist - samples[back].Distance < 6.0 && ValidCoord(samples[back - 1])) back--;
            while(fwd < samples.Length - 1 && samples[fwd].Distance - dist < 6.0 && ValidCoord(samples[fwd + 1])) fwd++;
            double dx = samples[fwd].X - samples[back].X;
            double dz = samples[fwd].Z - samples[back].Z;
            if(dx * dx + dz * dz > 1e-4) heading = Math.Atan2(dz, dx);
            else heading = 0.0;
            return true;
        }

        // 2D Procrustes orthogonal similarity alignment (checks both rotation & reflection!)
        // Maps GPS-projected MoTeC .ld (X,Z) onto LMU live WorldX/Z so both racing lines overlay to sub-meter precision!
        static LearningSample[] AlignTrackBToA(LearningSample[] aSamples, LearningSample[] bSamples, double length, out bool wasAligned)
        {
            wasAligned = false;
            if(bSamples==null || bSamples.Length==0) return new LearningSample[0];
            if(aSamples==null || aSamples.Length<20 || bSamples.Length<20) return bSamples;

            var ax = new List<double>(256);
            var az = new List<double>(256);
            var bx = new List<double>(256);
            var bz = new List<double>(256);
            double rawSqSum = 0;
            int steps = Math.Max(40, Math.Min(240, (int)(length / 25.0)));
            for(int i=0;i<=steps;i++)
            {
                double d = length * i / steps;
                double x1,z1,h1,x2,z2,h2;
                if(InterpolatePos(aSamples, d, out x1, out z1, out h1) && InterpolatePos(bSamples, d, out x2, out z2, out h2))
                {
                    ax.Add(x1); az.Add(z1); bx.Add(x2); bz.Add(z2);
                    double dx = x1 - x2, dz = z1 - z2;
                    rawSqSum += dx * dx + dz * dz;
                }
            }
            if(ax.Count < 15) return bSamples;

            double rawRms = Math.Sqrt(rawSqSum / ax.Count);
            if(rawRms <= 2.5) { wasAligned = true; return bSamples; } // Already aligned within 2.5m!

            int n = ax.Count;
            double meanAx = 0, meanAz = 0, meanBx = 0, meanBz = 0;
            for(int i=0;i<n;i++) { meanAx += ax[i]; meanAz += az[i]; meanBx += bx[i]; meanBz += bz[i]; }
            meanAx /= n; meanAz /= n; meanBx /= n; meanBz /= n;

            double denom = 0;
            for(int i=0;i<n;i++)
            {
                double qx = bx[i] - meanBx, qz = bz[i] - meanBz;
                denom += qx * qx + qz * qz;
            }
            if(denom < 10.0) return bSamples;

            double bestRms = rawRms;
            double bestScale = 1.0, bestCos = 1.0, bestSin = 0.0;
            bool bestFlip = false;

            for(int pass=0;pass<2;pass++)
            {
                bool flip = pass == 1;
                double dotC = 0, dotS = 0;
                for(int i=0;i<n;i++)
                {
                    double px = ax[i] - meanAx, pz = az[i] - meanAz;
                    double qx = flip ? -(bx[i] - meanBx) : (bx[i] - meanBx);
                    double qz = bz[i] - meanBz;
                    dotC += qx * px + qz * pz;
                    dotS += qx * pz - qz * px;
                }
                double mag = Math.Sqrt(dotC * dotC + dotS * dotS);
                if(mag < 1e-6) continue;
                double cosT = dotC / mag, sinT = dotS / mag;
                double scale = Format.Clamp(mag / denom, 0.85, 1.18);

                double errSum = 0;
                for(int i=0;i<n;i++)
                {
                    double qx = flip ? -(bx[i] - meanBx) : (bx[i] - meanBx);
                    double qz = bz[i] - meanBz;
                    double tx = meanAx + scale * (cosT * qx - sinT * qz);
                    double tz = meanAz + scale * (sinT * qx + cosT * qz);
                    double ex = ax[i] - tx, ez = az[i] - tz;
                    errSum += ex * ex + ez * ez;
                }
                double rms = Math.Sqrt(errSum / n);
                if(rms < bestRms)
                {
                    bestRms = rms;
                    bestScale = scale;
                    bestCos = cosT;
                    bestSin = sinT;
                    bestFlip = flip;
                }
            }

            if(bestRms >= rawRms * 0.85) return bSamples;

            wasAligned = true;
            var transformed = new LearningSample[bSamples.Length];
            for(int i=0;i<bSamples.Length;i++)
            {
                var s = bSamples[i];
                double nx = s.X, nz = s.Z;
                if(ValidCoord(s))
                {
                    double qx = bestFlip ? -(s.X - meanBx) : (s.X - meanBx);
                    double qz = s.Z - meanBz;
                    nx = meanAx + bestScale * (bestCos * qx - bestSin * qz);
                    nz = meanAz + bestScale * (bestSin * qx + bestCos * qz);
                }
                transformed[i] = new LearningSample
                {
                    Distance = s.Distance, Time = s.Time, X = nx, Z = nz, Speed = s.Speed,
                    Throttle = s.Throttle, Brake = s.Brake, Steering = s.Steering, Gear = s.Gear, BreakBefore = s.BreakBefore
                };
            }
            return transformed;
        }

        static LearningLossZone[] DetectTopLossZones(LearningComparison c)
        {
            if(c==null || c.Distance==null || c.Distance.Length<30 || c.Delta==null) return new LearningLossZone[0];
            int n = c.Distance.Length;
            double stepM = c.Length / Math.Max(1, n - 1);
            int winIdx = Math.Max(6, (int)Math.Round(180.0 / Math.Max(1.0, stepM)));
            int strideIdx = Math.Max(1, (int)Math.Round(30.0 / Math.Max(1.0, stepM)));

            var rawCandidates = new List<LearningLossZone>();
            for(int i=0;i+winIdx<n;i+=strideIdx)
            {
                double d0 = c.Delta[i], d1 = c.Delta[i + winIdx];
                if(!Format.Finite(d0) || !Format.Finite(d1)) continue;
                double loss = d1 - d0;
                if(loss < 0.06) continue;

                // Find minimum speed point (apex) and true rising-edge brake onsets before apex
                double minSpdA = double.MaxValue, minSpdB = double.MaxValue;
                int apexIdx = i + winIdx / 2;
                for(int k=i;k<=i+winIdx;k++)
                {
                    if(Format.Finite(c.SpeedA[k]) && c.SpeedA[k] < minSpdA) { minSpdA = c.SpeedA[k]; apexIdx = k; }
                    if(Format.Finite(c.SpeedB[k]) && c.SpeedB[k] < minSpdB) minSpdB = c.SpeedB[k];
                }
                int lookbackIdx = Math.Max(1, i - Math.Max(4, (int)Math.Round(100.0 / Math.Max(1.0, stepM))));
                double brakeOnA = double.NaN, brakeOnB = double.NaN;
                for(int k=lookbackIdx;k<=apexIdx;k++)
                {
                    if(Format.Finite(c.BrakeA[k - 1]) && Format.Finite(c.BrakeA[k]) && c.BrakeA[k - 1] < 0.12 && c.BrakeA[k] >= 0.15)
                        brakeOnA = c.Distance[k];
                    if(Format.Finite(c.BrakeB[k - 1]) && Format.Finite(c.BrakeB[k]) && c.BrakeB[k - 1] < 0.12 && c.BrakeB[k] >= 0.15)
                        brakeOnB = c.Distance[k];
                }
                double spdDiff = (minSpdA < 900 && minSpdB < 900) ? (minSpdA - minSpdB) : double.NaN;
                double brkDiff = Format.Finite(brakeOnA) && Format.Finite(brakeOnB) && Math.Abs(brakeOnA - brakeOnB) <= 90.0
                    ? (brakeOnA - brakeOnB)
                    : double.NaN;

                var parts = new List<string>(2);
                if(Format.Finite(brkDiff) && Math.Abs(brkDiff) >= 5.0)
                    parts.Add(brkDiff < 0 ? "Freou " + Math.Round(-brkDiff).ToString("0") + " m antes" : "Freou " + Math.Round(brkDiff).ToString("0") + " m tarde");
                if(Format.Finite(spdDiff) && spdDiff <= -3.0)
                    parts.Add(Math.Round(spdDiff).ToString("0") + " km/h no apex");
                else if(parts.Count == 0)
                    parts.Add("Perda na saída / traçado");

                rawCandidates.Add(new LearningLossZone
                {
                    StartMeters = Math.Round(c.Distance[i]),
                    EndMeters = Math.Round(c.Distance[i + winIdx]),
                    FocusMeters = Math.Round(c.Distance[apexIdx]),
                    TimeLostSec = Math.Round(loss, 3),
                    SpeedDiffMinKmh = spdDiff,
                    BrakeDiffMeters = brkDiff,
                    Diagnosis = string.Join(" • ", parts.ToArray())
                });
            }

            rawCandidates.Sort((x, y) => y.TimeLostSec.CompareTo(x.TimeLostSec));
            var picked = new List<LearningLossZone>(5);
            for(int i=0;i<rawCandidates.Count && picked.Count<5;i++)
            {
                var cand = rawCandidates[i];
                bool overlaps = false;
                for(int j=0;j<picked.Count;j++)
                {
                    if(Math.Abs(cand.FocusMeters - picked[j].FocusMeters) < 220.0) { overlaps = true; break; }
                }
                if(!overlaps)
                {
                    cand.Rank = picked.Count + 1;
                    picked.Add(cand);
                }
            }
            return picked.ToArray();
        }

        // Lookup exact telemetry + aligned world position + car heading at distance d (with ghost B optionally placed at real-time sync!)
        public LearningCursorSnapshot SampleAtDistance(double dist, bool realTimeGhostB)
        {
            var snap = new LearningCursorSnapshot();
            if(Distance==null || Distance.Length<2) return snap;
            double dA = Format.Clamp(dist, 0.0, Length);
            snap.DistanceA = dA;

            int idxA = GridIndex(dA);
            snap.TimeA = LerpGrid(TimeA, dA, idxA);
            snap.SpeedA = LerpGrid(SpeedA, dA, idxA);
            snap.ThrottleA = LerpGrid(ThrottleA, dA, idxA);
            snap.BrakeA = LerpGrid(BrakeA, dA, idxA);
            snap.SteeringA = LerpGrid(SteeringA, dA, idxA);
            snap.GearA = GearA[idxA];

            double dB = dA;
            if(realTimeGhostB && Format.Finite(snap.TimeA))
                dB = DistanceForTime(TimeB, snap.TimeA);
            snap.DistanceB = dB;

            snap.TimeB = LerpGrid(TimeB, dA, idxA); // Delta at Car A's exact track position!
            snap.Delta = LerpGrid(Delta, dA, idxA);
            if(Format.Finite(dB))
            {
                int idxB = GridIndex(dB);
                snap.SpeedB = LerpGrid(SpeedB, dB, idxB);
                snap.ThrottleB = LerpGrid(ThrottleB, dB, idxB);
                snap.BrakeB = LerpGrid(BrakeB, dB, idxB);
                snap.SteeringB = LerpGrid(SteeringB, dB, idxB);
                snap.GearB = GearB[idxB];
                snap.ValidB = InterpolatePos(AlignedSamplesB, dB, out snap.BX, out snap.BZ, out snap.HeadingB);
            }
            snap.ValidA = InterpolatePos(A.Samples, dA, out snap.AX, out snap.AZ, out snap.HeadingA);
            return snap;
        }

        // Lookup BOTH cars at exact race clock t seconds since Start/Finish (ghost B physically pulls ahead in real time!)
        public LearningCursorSnapshot SampleAtTime(double elapsedSec)
        {
            if(Distance==null || Distance.Length<2) return new LearningCursorSnapshot();
            double dA = DistanceForTime(TimeA, elapsedSec);
            if(!Format.Finite(dA)) return new LearningCursorSnapshot();
            return SampleAtDistance(dA, true);
        }

        public double DistanceForTime(double[] timeGrid, double targetSec)
        {
            if(timeGrid==null || timeGrid.Length<2 || !Format.Finite(targetSec)) return double.NaN;
            if(targetSec < 0) return double.NaN;
            int lastValid = -1;
            for(int i=0;i<timeGrid.Length;i++)
            {
                if(!Format.Finite(timeGrid[i])) continue;
                if(timeGrid[i] >= targetSec)
                {
                    if(lastValid < 0)
                        return targetSec >= timeGrid[i] - 0.05 ? Distance[i] : double.NaN;
                    double dt = timeGrid[i] - timeGrid[lastValid];
                    double frac = dt > 1e-5 ? Format.Clamp((targetSec - timeGrid[lastValid]) / dt, 0.0, 1.0) : 0.0;
                    return Distance[lastValid] + (Distance[i] - Distance[lastValid]) * frac;
                }
                lastValid = i;
            }
            return lastValid >= 0 ? Distance[lastValid] : double.NaN;
        }

        int GridIndex(double dist)
        {
            double pos = (dist / Math.Max(1.0, Length)) * (Distance.Length - 1);
            return Math.Max(0, Math.Min(Distance.Length - 2, (int)Math.Floor(pos)));
        }

        double LerpGrid(double[] values, double dist, int idx)
        {
            if(values==null || idx<0 || idx+1>=values.Length) return double.NaN;
            double a = values[idx], b = values[idx + 1];
            if(!Format.Finite(a)) return b;
            if(!Format.Finite(b)) return a;
            double span = Distance[idx + 1] - Distance[idx];
            double frac = span > 1e-5 ? Format.Clamp((dist - Distance[idx]) / span, 0.0, 1.0) : 0.0;
            return a + (b - a) * frac;
        }

        enum Channel { Time, Speed, Throttle, Brake, Steering }

        sealed class Passage
        {
            readonly LearningSample[] points;
            readonly List<Tuple<double,double>> bad=new List<Tuple<double,double>>();
            readonly bool monotonic;
            public Passage(LearningSample[] samples,double length)
            {
                points=samples??new LearningSample[0];
                if(points.Length==0) { bad.Add(Tuple.Create(0.0,length));return; }
                bool isMono=true;
                if(points[0].Distance>0) bad.Add(Tuple.Create(0.0,points[0].Distance));
                for(int i=1;i<points.Length;i++)
                {
                    var a=points[i-1];var b=points[i];
                    if(b.Distance<a.Distance) isMono=false;
                    if(!LearningContinuity.Link(a,b))
                    {
                        double lo=Math.Min(a.Distance,b.Distance),hi=Math.Max(a.Distance,b.Distance);
                        if(!Format.Finite(lo) || !Format.Finite(hi)) { lo=0;hi=length; }
                        bad.Add(Tuple.Create(lo,hi));
                    }
                }
                if(points[points.Length-1].Distance<length) bad.Add(Tuple.Create(points[points.Length-1].Distance,length));
                monotonic=isMono;
            }
            bool Unreliable(double start,double end)
            { return bad.Any(x=>x.Item1<end-1e-6 && x.Item2>start+1e-6 || x.Item1==x.Item2 && x.Item1>start && x.Item1<end); }
            public double Duration(double start,double end)
            {
                if(Unreliable(start,end)) return double.NaN;
                double value=At(end,Channel.Time)-At(start,Channel.Time);return value>0 ? value : double.NaN;
            }
            static double Pick(LearningSample s,Channel ch)
            {
                switch(ch)
                {
                    case Channel.Time: return s.Time;
                    case Channel.Speed: return s.Speed;
                    case Channel.Throttle: return s.Throttle;
                    case Channel.Brake: return s.Brake;
                    default: return s.Steering;
                }
            }
            public double At(double distance,Channel ch)
            {
                if(bad.Count>0 && bad.Any(x=>distance>x.Item1+1e-6 && distance<x.Item2-1e-6 || x.Item1==x.Item2 && Math.Abs(distance-x.Item1)<1e-6)) return double.NaN;
                if(monotonic && points.Length>=2)
                {
                    int lo=0,hi=points.Length-1;
                    while(lo<hi-1)
                    {
                        int mid=(lo+hi)>>1;
                        if(points[mid].Distance<=distance) lo=mid; else hi=mid;
                    }
                    if(Math.Abs(points[lo].Distance-distance)<1e-6)
                    {
                        while(lo>0 && Math.Abs(points[lo-1].Distance-distance)<1e-6) lo--;
                        double v=Pick(points[lo],ch);
                        return Format.Finite(v) ? v : double.NaN;
                    }
                    if(Math.Abs(points[hi].Distance-distance)<1e-6)
                    {
                        double v=Pick(points[hi],ch);
                        return Format.Finite(v) ? v : double.NaN;
                    }
                    if(points[lo].Distance<distance && points[hi].Distance>distance && LearningContinuity.Link(points[lo],points[hi]))
                    {
                        double ratio=(distance-points[lo].Distance)/(points[hi].Distance-points[lo].Distance);
                        double pa=Pick(points[lo],ch),pb=Pick(points[hi],ch);
                        double v=Format.Finite(pa) && Format.Finite(pb) ? pa+(pb-pa)*ratio : double.NaN;
                        return Format.Finite(v) ? v : double.NaN;
                    }
                    return double.NaN;
                }
                double result=double.NaN;bool found=false;
                for(int i=0;i<points.Length;i++)
                {
                    var p=points[i];
                    if(Math.Abs(p.Distance-distance)<1e-6)
                    {
                        double value=Pick(p,ch);
                        if(found && i>0 && Math.Abs(points[i-1].Distance-distance)<1e-6) continue;
                        if(found && ch==Channel.Time && Math.Abs(value-result)>.0001) return double.NaN;
                        result=value;found=true;continue;
                    }
                    if(i==0) continue;var previous=points[i-1];
                    if(previous.Distance>=distance || p.Distance<=distance || !LearningContinuity.Link(previous,p)) continue;
                    double ratio=(distance-previous.Distance)/(p.Distance-previous.Distance);
                    double pa=Pick(previous,ch), pb=Pick(p,ch);
                    double v = Format.Finite(pa) && Format.Finite(pb) ? pa+(pb-pa)*ratio : double.NaN;
                    if(found) return double.NaN;result=v;found=true;
                }
                return found && Format.Finite(result) ? result : double.NaN;
            }
            public int GearAt(double distance)
            {
                if(points.Length==0) return -1;
                if(distance<points[0].Distance-1.0 || distance>points[points.Length-1].Distance+1.0) return -1;
                if(bad.Count>0 && bad.Any(x=>distance>x.Item1+1e-6 && distance<x.Item2-1e-6)) return -1;
                if(monotonic && points.Length>=2)
                {
                    int lo=0,hi=points.Length-1;
                    while(lo<hi-1) { int mid=(lo+hi)>>1; if(points[mid].Distance<=distance) lo=mid; else hi=mid; }
                    if(Math.Abs(points[hi].Distance-distance)<Math.Abs(points[lo].Distance-distance)) return points[hi].Gear;
                    return points[lo].Gear;
                }
                double best=double.MaxValue; int bestGear=-1;
                for(int i=0;i<points.Length;i++)
                {
                    double dd=Math.Abs(points[i].Distance-distance);
                    if(dd<best) { best=dd; bestGear=points[i].Gear; }
                }
                return best<=30.0 ? bestGear : -1;
            }
        }
    }
}

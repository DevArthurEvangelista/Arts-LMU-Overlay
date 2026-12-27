using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Xml;

namespace Arthur.LmuOverlay
{
    public interface ILearningWriter
    {
        void SaveSession(LearningSession session);
        void SaveLap(LearningLap lap);
    }
    public sealed class LearningStore : ILearningWriter
    {
        public readonly string DirectoryPath;
        public LearningStore(string directory) { DirectoryPath=directory; }
        static string Id(string value)
        { Guid id;if(!Guid.TryParseExact(value,"N",out id)) throw new InvalidDataException("Identificador de gravação inválido.");return value; }
        string Folder(string id) { return Path.Combine(DirectoryPath,Id(id)); }
        static DataContractSerializer Serializer<T>()
        { return new DataContractSerializer(typeof(T),new DataContractSerializerSettings { MaxItemsInObjectGraph=1500000 }); }
        static void Write<T>(string path,T value,bool compress)
        {
            if(File.Exists(path)) return;
            string temporary=path+".tmp";
            try
            {
                using(var file=new FileStream(temporary,FileMode.Create,FileAccess.Write,FileShare.None))
                {
                    if(compress) using(var gzip=new GZipStream(file,CompressionMode.Compress,true)) Serializer<T>().WriteObject(gzip,value);
                    else Serializer<T>().WriteObject(file,value);
                    file.Flush(true);
                }
                // Each lap is immutable and has its own GUID. Publish its small
                // index only after the complete payload is safely on disk.
                if(File.Exists(path)) File.Delete(temporary);else File.Move(temporary,path);
            }
            finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        static T Read<T>(string path,bool compressed)
        {
            var info=new FileInfo(path);if(info.Length>(compressed ? 24*1024*1024 : 128*1024)) throw new InvalidDataException("Gravação excede o tamanho permitido.");
            using(var file=File.OpenRead(path))
            using(var stream=compressed ? (Stream)new GZipStream(file,CompressionMode.Decompress) : file)
            using(var xml=XmlReader.Create(stream,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=compressed ? 64*1024*1024 : 128*1024 }))
                return (T)Serializer<T>().ReadObject(xml);
        }
        public void SaveSession(LearningSession session)
        { string directory=Folder(session.Id);Directory.CreateDirectory(directory);Write(Path.Combine(directory,"session.xml"),session,false); }
        public void SaveLap(LearningLap lap)
        {
            if(lap.Info.SessionId!=lap.Session.Id) throw new InvalidDataException("Sessão inconsistente.");
            SaveSession(lap.Session);string stem=Path.Combine(Folder(lap.Session.Id),Id(lap.Info.Id));
            Write(stem+".lap.gz",lap,true);Write(stem+".xml",lap.Info,false);
        }
        internal static bool Recoverable(Exception e)
        { return e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is SerializationException || e is XmlException || e is ArgumentException; }
        public LearningSession[] Sessions(out string warning)
        {
            warning="";var result=new List<LearningSession>();if(!Directory.Exists(DirectoryPath)) return result.ToArray();int skipped=0;
            foreach(string directory in Directory.EnumerateDirectories(DirectoryPath))
            {
                Guid id;if(!Guid.TryParseExact(Path.GetFileName(directory),"N",out id)) continue;
                try
                {
                    var s=Read<LearningSession>(Path.Combine(directory,"session.xml"),false);
                    if(s==null || s.Version!=1 || s.Id!=Path.GetFileName(directory) || !Format.Finite(s.Length) || s.Length<100 || s.Length>100000 || string.IsNullOrWhiteSpace(s.Track))
                        throw new InvalidDataException("Sessão inválida ou versão incompatível.");
                    s.Server=s.Server??"";result.Add(s);
                }
                catch(Exception e) { if(!Recoverable(e)) throw;skipped++; }
            }
            if(skipped>0) warning=skipped+" sessão(ões) não puderam ser lidas. Os arquivos foram preservados.";
            return result.OrderByDescending(x=>x.StartedUtc).ToArray();
        }
        public LearningLapInfo[] Laps(string sessionId,out string warning)
        {
            warning="";var result=new List<LearningLapInfo>();string folder=Folder(sessionId);if(!Directory.Exists(folder)) return result.ToArray();int skipped=0;
            foreach(string path in Directory.EnumerateFiles(folder,"*.xml"))
            {
                if(Path.GetFileName(path)=="session.xml") continue;
                try
                {
                    var lap=Read<LearningLapInfo>(path,false);
                    if(lap==null || lap.SessionId!=sessionId || Id(lap.Id)!=Path.GetFileNameWithoutExtension(path) || !File.Exists(Path.Combine(folder,lap.Id+".lap.gz")))
                        throw new InvalidDataException("Índice de volta incompleto.");
                    result.Add(lap);
                }
                catch(Exception e) { if(!Recoverable(e)) throw;skipped++; }
            }
            if(skipped>0) warning=skipped+" volta(s) não puderam ser lidas. Os arquivos foram preservados.";
            return result.OrderBy(x=>x.RecordedUtc).ThenBy(x=>x.Number).ToArray();
        }
        public LearningLap Load(string sessionId,string lapId)
        {
            var lap=Read<LearningLap>(Path.Combine(Folder(sessionId),Id(lapId)+".lap.gz"),true);
            if(lap==null || lap.Info==null || lap.Session==null || lap.Session.Version!=1 || lap.Info.SessionId!=sessionId || lap.Session.Id!=sessionId || lap.Info.Id!=lapId || lap.Samples==null || lap.Samples.Length>100001)
                throw new InvalidDataException("A gravação está incompleta ou tem formato incompatível.");
            if(lap.Samples.Any(p=>p==null || !Format.Finite(p.Time) || p.Time<0 || !Format.Finite(p.Distance)))
                throw new InvalidDataException("A gravação contém amostras inválidas.");
            return lap;
        }
    }
    // The producer never waits for disk, and a busy writer cannot grow the
    // queue without a limit. Any lost interval explicitly breaks comparison.
    public sealed class LearningPump : IDisposable
    {
        readonly BlockingCollection<LearningFrame> queue=new BlockingCollection<LearningFrame>(128);
        readonly Queue<LearningLap> pending=new Queue<LearningLap>();
        readonly ILearningWriter store;
        readonly Action<string,Exception> log;
        readonly Thread worker;
        int stopping,revision,lost,unsaved;
        bool dropped,wasActive;
        string previousKey="";
        double previousTime=-1;
        double sampledAt=-1;
        volatile string status="Aguardando uma sessão do LMU.",failure="";
        public string Status { get { return status; } }
        public string Error { get { return failure; } }
        public int Revision { get { return Volatile.Read(ref revision); } }
        public int DroppedFrames { get { return Volatile.Read(ref lost); } }
        public int UnsavedLaps { get { return Volatile.Read(ref unsaved); } }
        public LearningPump(ILearningWriter writer,Action<string,Exception> onError)
        { store=writer;log=onError;worker=new Thread(Run) { IsBackground=true,Name="Arts learning recorder" };worker.Start(); }
        public void Accept(Frame frame)
        {
            if(Volatile.Read(ref stopping)!=0) return;
            bool active=frame.Connected && !frame.ScoringStale && frame.Phase!=9 && !frame.Demo && frame.TrackLength>=100;
            if(!frame.TrainingReset && active && wasActive && frame.SessionKey==previousKey && frame.Elapsed>=previousTime && frame.ReadAt>=sampledAt && frame.ReadAt-sampledAt<.04) return;
            if(!frame.TrainingReset && active==wasActive && frame.SessionKey==previousKey && frame.Elapsed==previousTime) return;
            wasActive=active;previousKey=frame.SessionKey;previousTime=frame.Elapsed;sampledAt=frame.ReadAt;
            Offer(LearningFrame.Capture(frame));
        }
        internal void Offer(LearningFrame frame)
        {
            if(Volatile.Read(ref stopping)!=0) return;
            frame.Dropped|=dropped;
            try
            {
                if(queue.TryAdd(frame)) dropped=false;
                else { dropped=true;Interlocked.Increment(ref lost); }
            }
            catch(InvalidOperationException) { } // Shutdown can race the last telemetry callback.
        }
        void Failed(Exception e)
        {
            failure="Falha ao salvar: "+e.Message;
            if(log!=null) log("Aprendizado: gravação local",e);
        }
        void Save(LearningLap lap)
        {
            try { store.SaveLap(lap);Interlocked.Increment(ref revision);if(pending.Count==0 && unsaved==0) failure=""; }
            catch(Exception e)
            {
                if(!LearningStore.Recoverable(e)) throw;
                if(pending.Count>=64) { pending.Dequeue();Interlocked.Increment(ref unsaved); }
                pending.Enqueue(lap);Failed(e);
            }
        }
        void Retry()
        {
            while(pending.Count>0)
            {
                try { store.SaveLap(pending.Peek());pending.Dequeue();Interlocked.Increment(ref revision); }
                catch(Exception e) { if(!LearningStore.Recoverable(e)) throw;Failed(e);return; }
            }
            if(unsaved==0) failure="";
        }
        void Run()
        {
            var recorder=new LearningRecorder(s=>
            {
                try { store.SaveSession(s);Interlocked.Increment(ref revision); }
                catch(Exception e) { if(!LearningStore.Recoverable(e)) throw;Failed(e); }
            },Save);
            DateTime retry=DateTime.UtcNow;
            try
            {
                foreach(var f in queue.GetConsumingEnumerable())
                {
                    recorder.Accept(f);
                    status=f.Active && f.Cars.Any(c=>c.CanRecord) ? "Gravando voltas • "+f.Track : "Aguardando carros na pista. Voltas concluídas ficam salvas.";
                    if(pending.Count>0 && DateTime.UtcNow>=retry) { Retry();retry=DateTime.UtcNow.AddSeconds(10); }
                }
                recorder.Flush();Retry();
                if(pending.Count>0) Interlocked.Add(ref unsaved,pending.Count);
            }
            catch(Exception e)
            {
                // Failure of this optional module must not terminate the game overlay.
                failure="Gravação interrompida: "+e.Message;if(log!=null) log("Aprendizado: erro no gravador",e);
            }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref stopping,1)!=0) return;
            queue.CompleteAdding();
            if(worker.Join(4000)) queue.Dispose();
            else if(log!=null) log("Aprendizado: disco não concluiu a gravação antes do encerramento",null);
        }
    }

    [DataContract]
    public sealed class LearningReferenceEntry
    {
        [DataMember] public string FileId="";
        [DataMember] public string TrackName="";
        [DataMember] public double TrackLengthMeters;
        [DataMember] public int Category;
        [DataMember] public bool IsWet;
        [DataMember] public string Driver="";
        [DataMember] public string Car="";
        [DataMember] public double LapTime=-1;
        [DataMember] public DateTime SavedUtc;
        public override string ToString()
        {
            string cat = BrakingDatabase.CategoryName((BrakeCategory)Math.Max(0, Math.Min(4, Category)));
            string cond = IsWet ? " · Molhado" : "";
            return "★ REF .LD • " + (string.IsNullOrWhiteSpace(Driver) ? "Referência" : Driver) + " (" + Format.Lap(LapTime) + ") • " + cat + cond;
        }
    }

    // Stores full imported MoTeC .ld reference laps (with GPS track line, pedals, steering, gear & sectors)
    // so Análise de Voltas can overlay and replay your lap against the imported Track Best on any session!
    public sealed class LearningReferenceStore
    {
        public static string DefaultDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArthurLMUOverlay", "ReferenciasVoltas"); }
        }

        public readonly string DirectoryPath;
        static readonly object WriteGate = new object();

        public LearningReferenceStore(string directory) { DirectoryPath = directory; }
        public static LearningReferenceStore Default { get { return new LearningReferenceStore(DefaultDirectory); } }

        static DataContractSerializer Serializer<T>()
        { return new DataContractSerializer(typeof(T), new DataContractSerializerSettings { MaxItemsInObjectGraph = 1500000 }); }

        static string ReferenceKey(string trackName, double trackLength, BrakeCategory category, bool isWet)
        {
            string canon = BrakingDatabase.CanonicalCircuitId(trackName);
            if (string.IsNullOrEmpty(canon)) canon = "track";
            int bucket = Format.Finite(trackLength) && trackLength > 0 ? (int)(Math.Round(trackLength / 10.0) * 10) : 0;
            return canon + "_" + bucket.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "_" + ((int)category).ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "_" + (isWet ? "wet" : "dry");
        }

        static void WriteAtomic<T>(string path, T value, bool compress)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    if (compress)
                        using (var gz = new GZipStream(fs, CompressionMode.Compress, true))
                            Serializer<T>().WriteObject(gz, value);
                    else
                        Serializer<T>().WriteObject(fs, value);
                    fs.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null, true);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        static bool IsValidFileId(string fileId)
        {
            if (string.IsNullOrWhiteSpace(fileId) || fileId.Length > 120) return false;
            if (fileId.Contains("..") || fileId.Contains("/") || fileId.Contains("\\") || fileId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            return true;
        }

        string ResolveSafePath(string fileId, string ext)
        {
            if (!IsValidFileId(fileId)) throw new InvalidDataException("Identificador de referência inválido.");
            string fullRoot = Path.GetFullPath(DirectoryPath);
            string fullPath = Path.GetFullPath(Path.Combine(fullRoot, fileId + ext));
            if (!fullPath.StartsWith(fullRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Caminho de referência inválido.");
            return fullPath;
        }

        static T ReadFile<T>(string path, bool compressed)
        {
            var info = new FileInfo(path);
            if (info.Length > (compressed ? 24 * 1024 * 1024 : 128 * 1024))
                throw new InvalidDataException("Referência excede tamanho permitido.");
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var stream = compressed ? (Stream)new GZipStream(fs, CompressionMode.Decompress) : fs)
            using (var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = compressed ? 64 * 1024 * 1024 : 128 * 1024 }))
                return (T)Serializer<T>().ReadObject(xml);
        }

        public bool SaveReferenceLap(LearningLap lap, BrakeCategory category, bool isWet, bool overwriteSlower)
        {
            if (lap == null || lap.Session == null || lap.Info == null || lap.Samples == null || lap.Samples.Length < 40 || lap.Samples.Length > 100001)
                return false;
            if (!Format.Finite(lap.Session.Length) || lap.Session.Length < 500 || !Format.Finite(lap.Info.Time) || lap.Info.Time <= 15.0)
                return false;

            string canon = BrakingDatabase.CanonicalCircuitId(lap.Session.Track);
            if (string.IsNullOrEmpty(canon)) return false;
            string fileId = ReferenceKey(lap.Session.Track, lap.Session.Length, category, isWet);
            lock (WriteGate)
            {
                try
                {
                    Directory.CreateDirectory(DirectoryPath);
                    // Clean sibling bucket duplicates within +/-LayoutMatchToleranceMeters and enforce overwriteSlower accurately!
                    var siblingXmls = new List<string>();
                    foreach (string otherXml in Directory.EnumerateFiles(DirectoryPath, "*.xml"))
                    {
                        try
                        {
                            var prev = ReadFile<LearningReferenceEntry>(otherXml, false);
                            if (prev == null || prev.Category != (int)category || prev.IsWet != isWet) continue;
                            if (BrakingDatabase.CanonicalCircuitId(prev.TrackName) != canon) continue;
                            if (!Format.Finite(prev.TrackLengthMeters) || Math.Abs(prev.TrackLengthMeters - lap.Session.Length) > BrakingDatabase.LayoutMatchToleranceMeters) continue;
                            if (!overwriteSlower && prev.LapTime > 10.0 && lap.Info.Time >= prev.LapTime - 0.01)
                                return false;
                            if (!string.Equals(Path.GetFileNameWithoutExtension(otherXml), fileId, StringComparison.OrdinalIgnoreCase))
                                siblingXmls.Add(otherXml);
                        }
                        catch { }
                    }

                    string xmlPath = ResolveSafePath(fileId, ".xml");
                    string lapPath = ResolveSafePath(fileId, ".lap.gz");
                    var entry = new LearningReferenceEntry
                    {
                        FileId = fileId,
                        TrackName = lap.Session.Track,
                        TrackLengthMeters = Math.Round(lap.Session.Length, 1),
                        Category = (int)category,
                        IsWet = isWet,
                        Driver = lap.Info.Driver ?? "",
                        Car = lap.Info.Car ?? "",
                        LapTime = Math.Round(lap.Info.Time, 3),
                        SavedUtc = DateTime.UtcNow
                    };
                    WriteAtomic(lapPath, lap, true);
                    WriteAtomic(xmlPath, entry, false);

                    for (int i = 0; i < siblingXmls.Count; i++)
                    {
                        try
                        {
                            string sx = siblingXmls[i];
                            string sl = Path.ChangeExtension(sx, ".lap.gz");
                            if (File.Exists(sx)) File.Delete(sx);
                            if (File.Exists(sl)) File.Delete(sl);
                        }
                        catch { }
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    if (!LearningStore.Recoverable(ex)) throw;
                    return false;
                }
            }
        }

        public LearningReferenceEntry[] ListForTrack(string trackName, double trackLengthMeters)
        {
            var result = new List<LearningReferenceEntry>();
            if (!Directory.Exists(DirectoryPath) || string.IsNullOrWhiteSpace(trackName)) return result.ToArray();
            string canon = BrakingDatabase.CanonicalCircuitId(trackName);
            if (string.IsNullOrEmpty(canon)) return result.ToArray();
            lock (WriteGate)
            {
                foreach (string xmlPath in Directory.EnumerateFiles(DirectoryPath, "*.xml"))
                {
                    try
                    {
                        string expectedId = Path.GetFileNameWithoutExtension(xmlPath);
                        if (!IsValidFileId(expectedId)) continue;
                        var entry = ReadFile<LearningReferenceEntry>(xmlPath, false);
                        if (entry == null || !string.Equals(entry.FileId, expectedId, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!File.Exists(ResolveSafePath(expectedId, ".lap.gz"))) continue;
                        if (BrakingDatabase.CanonicalCircuitId(entry.TrackName) != canon) continue;
                        if (!Format.Finite(entry.TrackLengthMeters) || entry.TrackLengthMeters <= 0) continue;
                        if (Format.Finite(trackLengthMeters) && trackLengthMeters > 0
                            && Math.Abs(entry.TrackLengthMeters - trackLengthMeters) > BrakingDatabase.LayoutMatchToleranceMeters)
                            continue;
                        result.Add(entry);
                    }
                    catch (Exception ex) { if (!LearningStore.Recoverable(ex)) throw; }
                }
            }
            return result.OrderBy(x => x.Category).ThenBy(x => x.IsWet ? 1 : 0).ThenBy(x => x.LapTime).ToArray();
        }

        public LearningReferenceEntry[] ListAll()
        {
            var result = new List<LearningReferenceEntry>();
            if (!Directory.Exists(DirectoryPath)) return result.ToArray();
            lock (WriteGate)
            {
                foreach (string xmlPath in Directory.EnumerateFiles(DirectoryPath, "*.xml"))
                {
                    try
                    {
                        string expectedId = Path.GetFileNameWithoutExtension(xmlPath);
                        if (!IsValidFileId(expectedId)) continue;
                        var entry = ReadFile<LearningReferenceEntry>(xmlPath, false);
                        if (entry == null || !string.Equals(entry.FileId, expectedId, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!File.Exists(ResolveSafePath(expectedId, ".lap.gz"))) continue;
                        result.Add(entry);
                    }
                    catch (Exception ex) { if (!LearningStore.Recoverable(ex)) throw; }
                }
            }
            return result.OrderBy(x => x.TrackName).ThenBy(x => x.Category).ThenBy(x => x.LapTime).ToArray();
        }

        public LearningLap LoadReference(string fileId)
        {
            string path = ResolveSafePath(fileId, ".lap.gz");
            LearningLap lap;
            lock (WriteGate)
            {
                if (!File.Exists(path)) throw new FileNotFoundException("Referência não encontrada.", path);
                lap = ReadFile<LearningLap>(path, true);
            }
            if (lap == null || lap.Session == null || lap.Info == null || lap.Samples == null || lap.Samples.Length < 20 || lap.Samples.Length > 100001)
                throw new InvalidDataException("Referência corrompida ou incompleta.");
            if (lap.Samples.Any(p => p == null || !Format.Finite(p.Time) || p.Time < 0 || !Format.Finite(p.Distance)))
                throw new InvalidDataException("Referência contém amostras inválidas.");
            return lap;
        }
    }
}

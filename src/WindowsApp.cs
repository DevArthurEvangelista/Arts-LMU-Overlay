using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Arthur.LmuOverlay
{
    [DataContract]
    public sealed class WidgetPlacement
    {
        [DataMember] public int X,Y,Width,Height;
        [DataMember] public bool Visible;
        public static WidgetPlacement[] Expand(WidgetPlacement[] old,Rectangle r)
        {
            var result=new WidgetPlacement[5];
            for(int i=0;i<5;i++) result[i]=old!=null&&i<old.Length&&old[i]!=null?old[i]:new WidgetPlacement { X=i==4?r.Left+(r.Width-460)/2:r.Right-(i<2?344:690),Y=i==4?r.Top+r.Height/3:r.Top+70+(i%2)*300,Visible=i==4 };
            return result;
        }

    }
    [DataContract]
    public sealed class AppSettings
    {
        [DataMember] public int SchemaVersion=14;
        [DataMember] public PanelAppearance[] Appearance;
        [DataMember] public int PedalsX=700,PedalsY=700,TableX=24,TableY=100;
        [DataMember] public int PedalsScale=100,TableScale=100,Seconds=PedalDesign.HistorySeconds;
        [DataMember] public int PedalsWidth,PedalsHeight,TableWidth,TableHeight;
        [DataMember] public bool OnlyMyClass=false,UsePhysicalWheel=true;
        [DataMember] public WidgetPlacement[] Widgets;
        [DataMember] public WheelCalibration WheelCalibration;
        [DataMember] public int PedalOpacity=92,TableOpacity=92;
        [DataMember] public int DeltaReference,DeltaOpacity,DeltaRange=2;
        [DataMember] public int DeltaThickness=16;
        [DataMember] public WidgetPlacement BrakingWidget;
        [DataMember] public PanelAppearance BrakingAppearance;
        [DataMember] public int BrakingOpacity=20,BrakingAudioMode=0,BrakingVolume=80,BrakingOffsetMeters=0,BrakingReferenceMode=0,BrakingActiveSlot=1;
        [DataMember] public bool BrakingOnlyHeavyMedium=false,BrakingAutoHideIdle=false,BrakingShowPlayerRing=false;
        [DataMember] public bool CoachEnabled=true,CoachUsePiperForBraking=false;
        [DataMember] public int CoachMode=0,CoachVolume=82;
        [DataMember] public string CoachVoiceId=PiperVoiceCatalog.VoiceFaber;
        [DataMember] public bool CoachTopicLockup=true,CoachTopicTrailAbs=true,CoachTopicExitCoast=true,CoachTopicTyres=true;
        [DataMember] public bool SpotterEnabled=true,SpotterLateral=true,SpotterAccidentsFlags=true,SpotterBlueFlag=true,SpotterTrackLimits=true;
        [DataMember] public bool PedalsSplitModules=false;
        [DataMember] public bool PedalsShowTelemetry=true,PedalsShowBars=true,PedalsShowWheel=true,PedalsShowGear=true;
        [DataMember] public bool PedalsShowAbsTrace=true,PedalsCleanExpanded=true;
        [DataMember(IsRequired=false)] public string GlobalFontFamily="Segoe UI";
        [DataMember] public WidgetPlacement PedalTelemetryWidget,PedalWheelWidget,PedalGearWidget;
        [DataMember] public PanelAppearance PedalTelemetryAppearance,PedalWheelAppearance,PedalGearAppearance;
        [DataMember] public TrainingWheelBinding TrainingSaveButton,TrainingRestoreButton,VoiceChatButton;
        [DataMember] public TrainingWheelBinding VoicePtButton,VoiceEnButton,VoicePtEnButton;
        [DataMember] public bool VoiceChatEnabled,VoiceChatPaste;
        [DataMember] public int VoiceChatKey,VoiceChatModifiers;
        [DataMember] public int VoicePtKey,VoicePtModifiers,VoiceEnKey,VoiceEnModifiers,VoicePtEnKey,VoicePtEnModifiers;
        [DataMember] public string VoiceWhisperExecutable="",VoiceWhisperModel="",VoiceLanguage="pt-en";
        [DataMember] public int VoiceMicrophone=-1;
        [DataMember] public string LmuExecutablePath="";
        [DataMember(EmitDefaultValue=false)] public int Opacity;
        [DataMember] public bool ShowPedals=true,ShowTable=true,PositionsSet,LinkOpacity,Flags=true,PulseShift=true,SmoothMotion=true,FollowGameMonitor=true;
        [DataMember] public int ShiftRpm,SteeringRange,WheelStyle;
        [DataMember] public int SteeringGain=100;
        // Zero on the physical field keeps the guided calibration's measured
        // scale. A value such as 900 lets a replacement wheel use its full
        // configured rotation without changing the overlay layout.
        [DataMember] public int WheelMaximumRotation,CarMaximumRotation;
        [DataMember] public int HotkeyKey=(int)Keys.F8,HotkeyModifiers=0;
        public static string DirectoryPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ArthurLMUOverlay"); } }
        public static string FilePath { get { return Path.Combine(DirectoryPath,"config.xml"); } }
        [OnDeserializing] void Defaults(StreamingContext c)
        {
            SchemaVersion=0;PedalsX=700;PedalsY=700;TableX=24;TableY=100;DeltaRange=2;DeltaThickness=16; PedalsScale=TableScale=100; Seconds=PedalDesign.HistorySeconds; PedalOpacity=92; TableOpacity=92;SteeringGain=100;WheelMaximumRotation=0;CarMaximumRotation=0;UsePhysicalWheel=true;
            BrakingOpacity=20;BrakingAudioMode=0;BrakingVolume=80;BrakingOffsetMeters=0;BrakingReferenceMode=0;BrakingActiveSlot=1;BrakingOnlyHeavyMedium=false;BrakingAutoHideIdle=false;BrakingShowPlayerRing=false;
            CoachEnabled=true;CoachUsePiperForBraking=false;CoachMode=0;CoachVolume=82;CoachVoiceId=PiperVoiceCatalog.VoiceFaber;CoachTopicLockup=CoachTopicTrailAbs=CoachTopicExitCoast=CoachTopicTyres=true;
            SpotterEnabled=SpotterLateral=SpotterAccidentsFlags=SpotterBlueFlag=SpotterTrackLimits=true;
            PedalsSplitModules=false;PedalsShowTelemetry=PedalsShowBars=PedalsShowWheel=PedalsShowGear=true;PedalsShowAbsTrace=PedalsCleanExpanded=true;
            GlobalFontFamily="Segoe UI";
            VoiceMicrophone=-1;VoiceLanguage=VoiceMode.PtToEn;VoiceWhisperExecutable="";VoiceWhisperModel="";LmuExecutablePath="";
            ShowPedals=ShowTable=Flags=PulseShift=SmoothMotion=FollowGameMonitor=true; HotkeyKey=(int)Keys.F8; HotkeyModifiers=0;
        }
        public static AppSettings Load(out string warning)
        {
            warning="";
            try
            {
                if(!File.Exists(FilePath)) return new AppSettings();
                using(var stream=File.OpenRead(FilePath))
                {
                    var s=(AppSettings)new DataContractSerializer(typeof(AppSettings)).ReadObject(stream);
                    if(s==null) throw new InvalidDataException("Configuração vazia.");
                    if(s.SchemaVersion<2)
                    {
                        if(s.Opacity>=20 && s.Opacity<=100 && s.Opacity!=94) s.PedalOpacity=s.TableOpacity=s.Opacity;
                        s.Flags=s.PulseShift=true; s.SchemaVersion=3; s.Opacity=0;
                    }
                    if(s.SchemaVersion<3) { s.SmoothMotion=true;s.SchemaVersion=3; }
                    if(s.SchemaVersion<4) { s.SteeringGain=50;s.SchemaVersion=4; }
                    if(s.SchemaVersion<5) { s.SteeringGain=100;s.UsePhysicalWheel=true;s.SchemaVersion=5; }
                    if(s.SchemaVersion<6) { s.WheelMaximumRotation=0;s.CarMaximumRotation=0;s.SchemaVersion=6; }
                    if(s.SchemaVersion<7)
                    { s.Seconds=PedalDesign.HistorySeconds;s.OnlyMyClass=true;s.TableHeight=0;s.PedalsHeight=0;s.PedalOpacity=Math.Max(88,s.PedalOpacity);s.TableOpacity=Math.Max(88,s.TableOpacity);s.SchemaVersion=7; }
                    // Move only the old default. Keep a shortcut the user chose.
                    if(s.SchemaVersion<9 && s.HotkeyKey==(int)Keys.H && s.HotkeyModifiers==3)
                    { s.HotkeyKey=(int)Keys.F8;s.HotkeyModifiers=0; }
                    s.VoiceLanguage=VoiceMode.Normalize(s.VoiceLanguage);
                    if(s.VoiceMicrophone<-1) s.VoiceMicrophone=-1;
                    if(s.VoiceChatKey<0 || s.VoiceChatKey>254 || s.VoiceChatKey==(int)Keys.F12) s.VoiceChatKey=0;
                    s.VoiceChatModifiers&=7;
                    if(s.VoicePtKey<0 || s.VoicePtKey>254 || s.VoicePtKey==(int)Keys.F12) s.VoicePtKey=0;
                    s.VoicePtModifiers&=7;
                    if(s.VoiceEnKey<0 || s.VoiceEnKey>254 || s.VoiceEnKey==(int)Keys.F12) s.VoiceEnKey=0;
                    s.VoiceEnModifiers&=7;
                    if(s.VoicePtEnKey<0 || s.VoicePtEnKey>254 || s.VoicePtEnKey==(int)Keys.F12) s.VoicePtEnKey=0;
                    s.VoicePtEnModifiers&=7;
                    if(!string.IsNullOrWhiteSpace(s.VoiceWhisperModel) && VoiceMode.IsEnglishOnlyModel(s.VoiceWhisperModel))
                    {
                        string multiCandidate=Path.Combine(Path.GetDirectoryName(s.VoiceWhisperModel) ?? "",VoiceMode.MultilingualModelFileName);
                        if(File.Exists(multiCandidate)) s.VoiceWhisperModel=multiCandidate;
                    }
                    if(s.SchemaVersion<12)
                    {
                        s.VoiceChatPaste=false;
                        if(s.Widgets!=null && s.Widgets.Length>4 && s.Widgets[4]!=null && s.Widgets[4].Height>0 && s.Widgets[4].Height<115)
                            s.Widgets[4].Height=(int)Math.Round(s.Widgets[4].Height*(154.0/90.0));
                    }
                    if(s.SchemaVersion<14)
                    {
                        s.BrakingAudioMode=Arthur.LmuOverlay.BrakingAudioMode.BpaFull;
                        s.BrakingOnlyHeavyMedium=false;
                        s.BrakingAutoHideIdle=false;
                        s.BrakingOpacity=20;
                        s.BrakingShowPlayerRing=false;
                        s.CoachUsePiperForBraking=false;
                        s.CoachMode=Arthur.LmuOverlay.CoachMode.Auto;
                        s.CoachTopicLockup=s.CoachTopicTrailAbs=s.CoachTopicExitCoast=s.CoachTopicTyres=true;
                        s.SpotterEnabled=s.CoachEnabled;
                        s.SpotterLateral=s.SpotterAccidentsFlags=s.SpotterBlueFlag=s.SpotterTrackLimits=true;
                    }
                    s.SchemaVersion=14;s.Appearance=PanelAppearance.NormalizeAll(s.Appearance);
                    if(Array.IndexOf(PanelAppearance.Families,s.GlobalFontFamily)<0)
                        s.GlobalFontFamily=s.Appearance!=null && s.Appearance.Length>0 && s.Appearance[0]!=null ? s.Appearance[0].FontFamily : "Segoe UI";
                    if(s.BrakingAppearance==null) s.BrakingAppearance=new PanelAppearance();
                    s.BrakingAppearance.Normalize();
                    if(s.PedalTelemetryAppearance==null) s.PedalTelemetryAppearance=new PanelAppearance();
                    s.PedalTelemetryAppearance.Normalize();
                    if(s.PedalWheelAppearance==null) s.PedalWheelAppearance=new PanelAppearance();
                    s.PedalWheelAppearance.Normalize();
                    if(s.PedalGearAppearance==null) s.PedalGearAppearance=new PanelAppearance();
                    s.PedalGearAppearance.Normalize();
                    s.BrakingOpacity=(int)Format.Clamp(s.BrakingOpacity,0,100);
                    s.BrakingAudioMode=Arthur.LmuOverlay.BrakingAudioMode.Normalize(s.BrakingAudioMode);
                    s.BrakingActiveSlot=Arthur.LmuOverlay.BrakingSlot.Normalize(s.BrakingActiveSlot);
                    s.BrakingVolume=(int)Format.Clamp(s.BrakingVolume<=0 ? 80 : s.BrakingVolume,10,100);
                    s.BrakingOffsetMeters=(int)Format.Clamp(s.BrakingOffsetMeters,-50,50);
                    s.CoachMode=Arthur.LmuOverlay.CoachMode.Normalize(s.CoachMode);
                    s.CoachVolume=(int)Format.Clamp(s.CoachVolume<=0 ? 82 : s.CoachVolume,10,100);
                    s.CoachVoiceId=PiperVoiceCatalog.NormalizeId(s.CoachVoiceId);
                    s.DeltaThickness=(int)Format.Clamp(s.DeltaThickness,6,28);s.DeltaReference=DeltaMode.Normalize(s.DeltaReference);s.DeltaOpacity=(int)Format.Clamp(s.DeltaOpacity,0,100);s.DeltaRange=(int)Format.Clamp(s.DeltaRange,1,10);
                    s.WheelStyle=Arthur.LmuOverlay.WheelStyle.Normalize(s.WheelStyle);
                    s.OnlyMyClass=false;s.Seconds=PedalDesign.HistorySeconds;
                    s.PedalsScale=(int)Format.Clamp(s.PedalsScale,40,200); s.TableScale=(int)Format.Clamp(s.TableScale,40,200);
                    s.PedalOpacity=(int)Format.Clamp(s.PedalOpacity,20,100); s.TableOpacity=(int)Format.Clamp(s.TableOpacity,20,100);
                    s.Seconds=(int)Format.Clamp(s.Seconds,3,10); s.ShiftRpm=(int)Format.Clamp(s.ShiftRpm,0,20000);
                    s.SteeringRange=(int)Format.Clamp(s.SteeringRange,0,2880);
                    s.SteeringGain=(int)Format.Clamp(s.SteeringGain,10,200);
                    s.WheelMaximumRotation=(int)Format.Clamp(s.WheelMaximumRotation,0,2880);
                    s.CarMaximumRotation=(int)Format.Clamp(s.CarMaximumRotation,0,2880);
                    if(s.HotkeyKey<8 || s.HotkeyKey>254 || s.HotkeyKey==(int)Keys.F12) { s.HotkeyKey=(int)Keys.F8;s.HotkeyModifiers=0; }
                    s.HotkeyModifiers&=7;
                    return s;
                }
            }
            catch(Exception ex)
            {
                if(!(ex is IOException) && !(ex is InvalidDataException) && !(ex is SerializationException) && !(ex is System.Xml.XmlException) && !(ex is UnauthorizedAccessException) && !(ex is ArgumentException)) throw;
                warning="Não foi possível ler a configuração salva. Foram usados os valores iniciais.";
                try { File.Copy(FilePath,FilePath+".recuperacao-"+DateTime.Now.ToString("yyyyMMddHHmmss"),false); } catch(IOException) { } catch(UnauthorizedAccessException) { }
                return new AppSettings();
            }
        }
        public string Save()
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath); string tmp=FilePath+".tmp";
                using(var stream=File.Create(tmp)) new DataContractSerializer(typeof(AppSettings)).WriteObject(stream,this);
                if(File.Exists(FilePath)) File.Replace(tmp,FilePath,FilePath+".bak"); else File.Move(tmp,FilePath);
                return "";
            }
            catch(Exception ex)
            { if(!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw; return "Não foi possível salvar as configurações na sua pasta de usuário."; }
        }
    }
    sealed class KeyCapture : Form
    {
        public int SelectedKey,SelectedModifiers;
        readonly Label prompt;
        public KeyCapture()
        {
            Text="Definir atalho"; FormBorderStyle=FormBorderStyle.FixedDialog; StartPosition=FormStartPosition.CenterParent;
            MaximizeBox=MinimizeBox=false; ShowInTaskbar=false; TopMost=true; ClientSize=new Size(445,148);
            Font=new Font(Theme.BodyFont,10.5f); BackColor=Theme.Background; ForeColor=Theme.Text;
            WindowChrome.ApplyDarkTitleBar(this);
            Controls.Add(new Panel { Dock=DockStyle.Top,Height=3,BackColor=Theme.Accent });
            prompt=new Label { Text="Pressione uma tecla ou combinação.\nVocê pode usar Ctrl, Alt e Shift.\nEsc cancela.",Dock=DockStyle.Fill,Padding=new Padding(20),TextAlign=ContentAlignment.MiddleLeft };
            Controls.Add(prompt);
            prompt.BringToFront();
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys data)
        {
            Keys key=data&Keys.KeyCode;
            if(key==Keys.Escape) { DialogResult=DialogResult.Cancel;Close();return true; }
            if(key==Keys.ControlKey || key==Keys.ShiftKey || key==Keys.Menu || key==Keys.LWin || key==Keys.RWin) return true;
            if(key==Keys.F12) { prompt.Text="F12 é reservada pelo Windows.\nEscolha outra tecla.\nEsc cancela.";return true; }
            SelectedKey=(int)key;SelectedModifiers=((data&Keys.Control)!=0 ? 2 : 0)|((data&Keys.Alt)!=0 ? 1 : 0)|((data&Keys.Shift)!=0 ? 4 : 0);
            DialogResult=DialogResult.OK;Close();return true;
        }
        public static string Display(int key,int mods)
        {
            return ((mods&2)!=0 ? "Ctrl + " : "")+((mods&1)!=0 ? "Alt + " : "")+((mods&4)!=0 ? "Shift + " : "")+new KeysConverter().ConvertToString((Keys)key);
        }
    }
    sealed class BrandHeader : Control
    {
        readonly Bitmap logo=BrandArtwork.LoadLogo();
        public BrandHeader()
        {
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
            Width=684;Height=84;AccessibleName=AppInfo.Name;TabStop=false;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var state=e.Graphics.Save();float scale=e.Graphics.DpiX/96f;e.Graphics.ScaleTransform(scale,scale);
            BrandArtwork.Header(e.Graphics,logo,Width/scale,Height/scale);e.Graphics.Restore(state);
        }
        protected override void Dispose(bool disposing) { if(disposing) logo.Dispose();base.Dispose(disposing); }
    }
    public sealed partial class Controller : Form
    {
        public Frame Current=new Frame();
        public InputHistory History { get { return pump.History; } }
        public Frame Display=new Frame();
        readonly InputMotion motion=new InputMotion();
        readonly DeltaMotion deltaMotion=new DeltaMotion();
        readonly DeltaRepository deltaRepository;
        readonly DeltaTracker delta;
        public readonly ViewOptions Options=new ViewOptions();
        public double Now { get { return clock.Elapsed.TotalSeconds; } }
        public bool WindowInteractionPaused { get { return capturing || popup.Blocks(Now); } }
        public bool FollowGameMonitorEnabled { get { return settings != null && settings.FollowGameMonitor; } }
        public bool IsEditingAppearance(PanelKind kind)
        {
            return appearancePanelIndex>=0 && panels!=null && appearancePanelIndex<panels.Length && panels[appearancePanelIndex].Kind==kind;
        }
        double lastAudioDeviceReset=-10;
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly TelemetryPump pump;
        readonly LearningStore learningStore;
        readonly LearningPump learning;
        readonly VehicleDamageService vehicleDamage;
        LearningWindow learningWindow;
        readonly SteeringSetup steeringSetup=new SteeringSetup();
        readonly StartPositions grid=new StartPositions();
        readonly CountryService countries=new CountryService(AppLog.Write);
        readonly PenaltyService penalties=new PenaltyService(AppLog.Write);
        readonly WheelPump wheel;
        System.Collections.Generic.List<WheelAxis> wheelAxes=new System.Collections.Generic.List<WheelAxis>();
        readonly AppSettings settings;
        readonly OverlayWindow pedals,table,pedalTelemetryPanel,pedalWheelPanel,pedalGearPanel;
        readonly OverlayWindow[] extras;
        readonly OverlayWindow[] panels;
        readonly VoiceStatusOverlay voiceOverlay=new VoiceStatusOverlay();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=16 };
        readonly System.Windows.Forms.Timer saveTimer=new System.Windows.Forms.Timer { Interval=600 };
        readonly NotifyIcon tray=new NotifyIcon();
        readonly ContextMenuStrip trayMenu=new ContextMenuStrip();
        readonly ToolStripMenuItem trayVisibility=new ToolStripMenuItem("Mostrar / ocultar na pista");
        readonly PopupInteraction popup=new PopupInteraction();
        readonly OverlayVisibility visibility=new OverlayVisibility();
        readonly Label status=new Label { UseMnemonic=false },saved=new Label { UseMnemonic=false },hotkey=new Label { UseMnemonic=false };
        readonly PitStatusPill headerPill=new PitStatusPill();
        readonly CheckBox positioning=new CheckBox();
        PitButton positioningBtn;
        CheckBox physicalWheelCheck;
        PanelGearDialog gearDialog;
        int appearancePanelIndex=-1;
        bool suppress,closing,capturing,exitRequested,notifiedClose;
        int visibilityHotkey,displayRefresh;
        double lastTable=-1,lastMaintenance=-1,lastDiagnostic=-30;
        int diagnosticBusy;
        double processChecked=-1;
        uint checkedProcess;
        IntPtr checkedWindow=IntPtr.Zero;
        bool checkedIsGame;
        double gameAliveChecked=-10;
        bool gameAlive;
        IntPtr cachedGameMainWindow=IntPtr.Zero;
        Rectangle lastGameViewport=Rectangle.Empty;
        string startupWarning="";
        readonly Label steeringStatus=new Label { UseMnemonic=false };
        public Controller()
        {
            settings=AppSettings.Load(out startupWarning);
            voiceOverlay.ShouldRemainVisible=()=>IsGameForeground(Win32.GetForegroundWindow(),Now) && OverlayVisibility.OnTrack(Current,Now);
            voiceOverlay.Expired+=VoiceOverlayExpired;
            ResolveBundledWhisperPaths();
            settings.Appearance=PanelAppearance.NormalizeAll(settings.Appearance);
            if(settings.BrakingAppearance==null) settings.BrakingAppearance=new PanelAppearance();
            settings.BrakingAppearance.Normalize();
            if(settings.PedalTelemetryAppearance==null) settings.PedalTelemetryAppearance=new PanelAppearance();
            settings.PedalTelemetryAppearance.Normalize();
            if(settings.PedalWheelAppearance==null) settings.PedalWheelAppearance=new PanelAppearance();
            settings.PedalWheelAppearance.Normalize();
            if(settings.PedalGearAppearance==null) settings.PedalGearAppearance=new PanelAppearance();
            settings.PedalGearAppearance.Normalize();
            InitializePanelOpacitiesAndFonts();
            BrakingDatabase.ReloadStore();
            learningStore=new LearningStore(Path.Combine(AppSettings.DirectoryPath,"Aprendizado"));
            PiperVoiceEngine.SelectedVoiceId=settings.CoachVoiceId;
            brakingAudio.PreferPiperVoice=false;
            if(settings.CoachEnabled && PiperVoiceEngine.IsInstalled)
                PiperVoiceEngine.PrewarmSpotterBankAsync();
            brakingTracker=new BrakingTracker(brakingAudio,learningStore);
            spotterTracker=new SpotterTracker(coachAudio);
            coachTracker=new CoachTracker(coachAudio);
            AppLog.Write("Configurações carregadas",null);
            deltaRepository=new DeltaRepository(new DeltaFiles(Path.Combine(AppSettings.DirectoryPath,"ReferenciasDelta")),AppLog.Write);delta=new DeltaTracker(deltaRepository);
            pump=new TelemetryPump(()=>Now,AppLog.Write) { Delta=delta,Braking=brakingTracker,Spotter=spotterTracker,Coach=coachTracker };
            sector=new SectorEngine(AppDomain.CurrentDomain.BaseDirectory,AppSettings.DirectoryPath,AppLog.Write);sector.Restored+=pump.BreakTraining;wheel=new WheelPump(()=>Now,AppLog.Write);
            learning=new LearningPump(learningStore,AppLog.Write);pump.LearningSample=learning.Accept;
            vehicleDamage=new VehicleDamageService(()=>Now,AppLog.Write);
            InitializeWidgets();
            AppLog.Write("Aplicativo iniciado",null);
            Text=AppInfo.Name+" • "+AppInfo.Version; AccessibleName="Configurações do "+AppInfo.Name;TopMost=false;
            Font=new Font(Theme.BodyFont,9.5f,FontStyle.Regular,GraphicsUnit.Point); BackColor=Theme.Background;ForeColor=Theme.Text;
            StartPosition=FormStartPosition.CenterScreen;AutoScaleMode=AutoScaleMode.Dpi;
            WindowChrome.ApplyDarkTitleBar(this);
            var workArea=Screen.FromPoint(Cursor.Position).WorkingArea;
            MinimumSize=new Size(Math.Min(920,workArea.Width-16),Math.Min(620,workArea.Height-16));
            ClientSize=new Size(Math.Min(1040,workArea.Width-48),Math.Min(820,workArea.Height-72));
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            pedals=new OverlayWindow(this,PanelKind.Pedals);table=new OverlayWindow(this,PanelKind.Standings);
            extras=new[]{new OverlayWindow(this,PanelKind.LapTimer),new OverlayWindow(this,PanelKind.Tyres),new OverlayWindow(this,PanelKind.Fuel),new OverlayWindow(this,PanelKind.TrackMap),new OverlayWindow(this,PanelKind.Delta)};
            brakingPanel=new OverlayWindow(this,PanelKind.Braking);
            pedalTelemetryPanel=new OverlayWindow(this,PanelKind.PedalTelemetry);
            pedalWheelPanel=new OverlayWindow(this,PanelKind.PedalWheel);
            pedalGearPanel=new OverlayWindow(this,PanelKind.PedalGear);
            panels=new[]{pedals,table}.Concat(extras).Concat(new[]{brakingPanel,pedalTelemetryPanel,pedalWheelPanel,pedalGearPanel}).ToArray();
            foreach(var panel in panels) panel.PositionCommitted+=PositionsChanged;
            AppLog.Write("Montando a configuração",null);
            BuildControls();if(!settings.PositionsSet) ResetPositions(false);ApplySettings();
            AppLog.Write("Configuração pronta",null);
            saveTimer.Tick+=delegate { saveTimer.Stop(); string error=settings.Save(); saved.Text=error.Length==0 ? "Alterações salvas." : error;if(gearDialog!=null && !gearDialog.IsDisposed && gearDialog.IsHandleCreated) gearDialog.SetSaveState(saved.Text); };
            timer.Tick+=Tick;
            trayMenu.Items.Add("Abrir configurações",null,delegate { ShowController(); });
            trayMenu.Items.Add("Análise de Voltas",null,delegate { OpenLearning(); });
            trayMenu.Items.Add("Posicionar painéis (Ctrl+Alt+L)",null,delegate { positioning.Checked=!positioning.Checked; });
            trayVisibility.Click+=delegate { ToggleVisible(); };trayMenu.Items.Add(trayVisibility);
            trayMenu.Items.Add(new ToolStripSeparator());trayMenu.Items.Add("Encerrar app",null,delegate { ExitApp(); });
            trayMenu.Opening+=delegate { popup.Open();ApplyVisibility(); };
            trayMenu.Closed+=delegate { popup.Close(Now); };
            tray.Text=AppInfo.Name;tray.Icon=Icon;tray.ContextMenuStrip=trayMenu;
            tray.MouseDoubleClick+=delegate(object sender,MouseEventArgs e) { if(e.Button==MouseButtons.Left) ShowController(); };tray.Visible=true;
            SystemEvents.DisplaySettingsChanged+=DisplaySettingsChanged;
            Shown+=delegate
            {
                ApplyVisibility();pump.Start();wheel.Start(Handle);timer.Start();ShowController();
                bool a=Win32.RegisterHotKey(Handle,1,0x4003,(uint)Keys.O),b=Win32.RegisterHotKey(Handle,2,0x4003,(uint)Keys.L);
                bool c=SetVisibilityKey(settings.HotkeyKey,settings.HotkeyModifiers);
                saved.Text=startupWarning.Length>0 ? startupWarning : "As alterações são salvas automaticamente.";
                if(!a || !b || !c) saved.Text="Um atalho está em uso. Defina outro ou use o ícone junto ao relógio do Windows.";
            };
        }
        Label Label(string text,int height=26)
        { return SettingsUi.Label(text,height); }
        PitButton Button(string text,Action action,PitButtonKind kind=PitButtonKind.Secondary)
        { return SettingsUi.Button(text,action,kind); }
        PitToggle Check(string text,bool value,Action<bool> action,bool switchOnRight=false)
        {
            var c=SettingsUi.Toggle(text,value,v=>{if(!suppress) action(v);},switchOnRight);
            return c;
        }
        NumericUpDown Number(int value,int min,int max,int step,Action<int> action,string accessible)
        { return SettingsUi.Number(value,min,max,step,v=>{if(!suppress) action(v);},accessible); }
        void Row(TableLayoutPanel p,string title,Control control)
        {
            int row=p.RowCount++;p.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var l=Label(title,30);l.Dock=DockStyle.Fill;l.Margin=new Padding(0,0,5,3);
            p.Controls.Add(l,0,row);control.Margin=new Padding(0,4,0,3);p.Controls.Add(control,1,row);
        }
        void OpenLearning()
        {
            if(learningWindow==null || learningWindow.IsDisposed)
            {
                learningWindow=new LearningWindow(learningStore,learning);learningWindow.Icon=Icon;
                learningWindow.PopupStateChanged=open=>{if(open) popup.Open();else popup.Close(Now);};
            }
            learningWindow.Show();learningWindow.WindowState=FormWindowState.Normal;learningWindow.Activate();
        }
        PanelAppearance AppearanceForIndex(int index)
        {
            if(index==7) return settings.BrakingAppearance;
            if(index==8) return settings.PedalTelemetryAppearance;
            if(index==9) return settings.PedalWheelAppearance;
            if(index==10) return settings.PedalGearAppearance;
            return settings.Appearance[index];
        }
        int DefaultOpacityForIndex(int index)
        {
            if(index==6) return 0;
            if(index==7) return 20;
            return 92;
        }
        void InitializePanelOpacitiesAndFonts()
        {
            if(Array.IndexOf(PanelAppearance.Families,settings.GlobalFontFamily)<0)
                settings.GlobalFontFamily=settings.Appearance[0].FontFamily;
            for(int i=0;i<=10;i++)
            {
                var a=AppearanceForIndex(i);
                a.FontFamily=settings.GlobalFontFamily;
                if(a.Opacity<0)
                {
                    if(i==0 || i>=8) a.Opacity=settings.PedalOpacity;
                    else if(i==6) a.Opacity=settings.DeltaOpacity;
                    else if(i==7) a.Opacity=settings.BrakingOpacity;
                    else a.Opacity=settings.TableOpacity;
                }
            }
        }
        void ApplyGlobalFontFamily(string family)
        {
            if(Array.IndexOf(PanelAppearance.Families,family)<0) family="Segoe UI";
            settings.GlobalFontFamily=family;
            for(int i=0;i<=10;i++) AppearanceForIndex(i).FontFamily=family;
            Changed();
        }
        int GetPanelOpacity(int index)
        {
            var a=AppearanceForIndex(index);
            if(a.Opacity>=0) return a.Opacity;
            if(index==0 || index>=8) return settings.PedalOpacity;
            if(index==6) return settings.DeltaOpacity;
            if(index==7) return settings.BrakingOpacity;
            return settings.TableOpacity;
        }
        void SetPanelOpacity(int index,int value)
        {
            int clamped=(int)Format.Clamp(value,0,100);
            if(settings.LinkOpacity)
            {
                int cardClamped=(int)Format.Clamp(clamped,20,100);
                settings.PedalOpacity=settings.TableOpacity=cardClamped;
                settings.DeltaOpacity=clamped;
                settings.BrakingOpacity=clamped;
                for(int i=0;i<=10;i++)
                {
                    int v=(i==6 || i==7) ? clamped : cardClamped;
                    AppearanceForIndex(i).Opacity=v;
                }
            }
            else
            {
                int v=(index==6 || index==7) ? clamped : (int)Format.Clamp(clamped,20,100);
                AppearanceForIndex(index).Opacity=v;
                if(index==0)
                {
                    settings.PedalOpacity=v;
                    settings.PedalTelemetryAppearance.Opacity=v;
                    settings.PedalWheelAppearance.Opacity=v;
                    settings.PedalGearAppearance.Opacity=v;
                }
                else if(index==1) settings.TableOpacity=v;
                else if(index==6) settings.DeltaOpacity=v;
                else if(index==7) settings.BrakingOpacity=v;
            }
            Changed();
        }
        void OpenPanelGear(int index)
        {
            var panel=panels[index];
            string[] names={"Pedais e Motor","Classificação","Lap Timer","Pneus e Danos","Combustível · VE","Mapa da Pista","Delta Central","Assistente de Frenagem (BPA)","Telemetria 10 s","Volante e RPM","Marcha e Limitador"};
            var targetAppearance=AppearanceForIndex(index);
            int minOp=(index==6 || index==7) ? 0 : 20;
            bool allowFont=index!=7;
            bool isDelta=index==6;
            Action onChanged=delegate
            {
                if(index==0)
                {
                    settings.PedalTelemetryAppearance.FontPercent=targetAppearance.FontPercent;
                    settings.PedalWheelAppearance.FontPercent=targetAppearance.FontPercent;
                    settings.PedalGearAppearance.FontPercent=targetAppearance.FontPercent;
                }
                Changed();
            };
            using(var dialog=new PanelGearDialog(
                names[index],
                targetAppearance,
                minOp,
                DefaultOpacityForIndex(index),
                ()=>GetPanelOpacity(index),
                v=>SetPanelOpacity(index,v),
                allowFont,
                settings.LinkOpacity,
                ()=>panel.ClientSize,
                ()=>panel.Kind==PanelKind.Standings && Current.Drivers.Count==0 ? new Size(Painter.TableWidth,118+8*Painter.StandingsRowHeight) : panel.DesignSize,
                size=>panel.SetDimensions(size),
                onChanged,
                isDelta,
                ()=>settings.DeltaReference,
                v=>{ settings.DeltaReference=DeltaMode.Normalize(v); Changed(); },
                ()=>{ delta.Retry(); saved.Text="Referência de delta recarregada."; }))
            {
                gearDialog=dialog;
                appearancePanelIndex=index;
                bool hadTop=TopMost;
                TopMost=false;
                try { ApplyVisibility();dialog.ShowDialog(this); }
                finally { gearDialog=null;appearancePanelIndex=-1;TopMost=hadTop;ApplyVisibility(); }
            }
        }
        void EditAppearance(int index)
        {
            OpenPanelGear(index);
        }
        void QueueSave()
        { saved.Text="Alterações aplicadas. Salvando…";if(gearDialog!=null && !gearDialog.IsDisposed && gearDialog.IsHandleCreated) gearDialog.SetSaveState(saved.Text);saveTimer.Stop();saveTimer.Start(); }
        void Changed() { settings.PositionsSet=true;ApplySettings();QueueSave(); }
        void ApplySettings()
        {
            Options.HistorySeconds=PedalDesign.HistorySeconds;Options.PedalOpacity=settings.PedalOpacity;Options.TableOpacity=settings.TableOpacity;
            Options.OnlyMyClass=false;Options.DeltaReference=settings.DeltaReference;Options.DeltaOpacity=settings.DeltaOpacity;Options.DeltaRange=2;Options.DeltaThickness=16;Options.WheelStyle=settings.WheelStyle;
            Options.BrakingOpacity=settings.BrakingOpacity;Options.BrakingAutoHideIdle=false;Options.BrakingShowPlayerRing=false;
            Options.PedalsShowTelemetry=settings.PedalsSplitModules ? settings.PedalsShowTelemetry : true;
            Options.PedalsShowBars=settings.PedalsSplitModules ? settings.PedalsShowBars : true;
            Options.PedalsShowWheel=settings.PedalsSplitModules ? settings.PedalsShowWheel : true;
            Options.PedalsShowGear=settings.PedalsSplitModules ? settings.PedalsShowGear : true;
            Options.PedalsShowAbsTrace=true;Options.PedalsCleanExpanded=true;
            Options.ShiftRpm=0;Options.SteeringRange=0;Options.WheelMaximumRotation=0;Options.CarMaximumRotation=0;Options.SteeringGain=settings.SteeringGain;Options.PulseShift=true;
            pedals.ScaleValue=settings.PedalsScale/100.0;table.ScaleValue=settings.TableScale/100.0;
            pedals.PreferredWidth=settings.PedalsWidth;pedals.PreferredHeight=settings.PedalsHeight;table.PreferredWidth=settings.TableWidth;table.PreferredHeight=settings.TableHeight;
            for(int i=0;i<extras.Length;i++)
            {
                var p=settings.Widgets[i];extras[i].PreferredWidth=p.Width;extras[i].PreferredHeight=p.Height;
            }
            brakingPanel.PreferredWidth=settings.BrakingWidget.Width;brakingPanel.PreferredHeight=settings.BrakingWidget.Height;
            pedalTelemetryPanel.PreferredWidth=settings.PedalTelemetryWidget.Width;pedalTelemetryPanel.PreferredHeight=settings.PedalTelemetryWidget.Height;
            pedalWheelPanel.PreferredWidth=settings.PedalWheelWidget.Width;pedalWheelPanel.PreferredHeight=settings.PedalWheelWidget.Height;
            pedalGearPanel.PreferredWidth=settings.PedalGearWidget.Width;pedalGearPanel.PreferredHeight=settings.PedalGearWidget.Height;
            Rectangle vp=settings.FollowGameMonitor ? ResolveGameViewport() : Rectangle.Empty;
            if(!vp.IsEmpty) lastGameViewport=vp;
            Rectangle? fitBounds=vp.IsEmpty ? (Rectangle?)null : vp;
            for(int i=0;i<panels.Length;i++)
            {
                panels[i].Appearance=i==7 ? settings.BrakingAppearance
                    : i==8 ? settings.PedalTelemetryAppearance
                    : i==9 ? settings.PedalWheelAppearance
                    : i==10 ? settings.PedalGearAppearance
                    : settings.Appearance[i];
                panels[i].FitSize(fitBounds);
            }
            ApplyPanelLocations(vp);
            PushBrakingRuntimeOptions(Now);
            PushCoachRuntimeOptions(Now);
            hotkey.Text=KeyCapture.Display(settings.HotkeyKey,settings.HotkeyModifiers);
            if(IsHandleCreated) ApplyVisibility();foreach(var panel in panels) panel.DrawFrame();
        }
        Rectangle ResolveGameViewport()
        {
            IntPtr gameHwnd=ResolveGameWindow();
            if(gameHwnd==IntPtr.Zero || Win32.IsIconic(gameHwnd) || !Win32.IsWindowVisible(gameHwnd))
                return Rectangle.Empty;
            Win32.Rect wr;
            if(!Win32.GetWindowRect(gameHwnd,out wr)) return Rectangle.Empty;
            int ww=wr.Right-wr.Left,wh=wr.Bottom-wr.Top;
            if(ww<320 || wh<240) return Rectangle.Empty;
            var center=new Point(wr.Left+ww/2,wr.Top+wh/2);
            var mon=Screen.FromPoint(center).Bounds;
            if(ww>=mon.Width*0.90 && wh>=mon.Height*0.90) return mon;
            Win32.Rect cr;
            if(Win32.GetClientRect(gameHwnd,out cr))
            {
                var origin=new Win32.Point(cr.Left,cr.Top);
                if(Win32.ClientToScreen(gameHwnd,ref origin))
                {
                    int cw=cr.Right-cr.Left,ch=cr.Bottom-cr.Top;
                    if(cw>=320 && ch>=240) return new Rectangle(origin.X,origin.Y,cw,ch);
                }
            }
            return new Rectangle(wr.Left,wr.Top,ww,wh);
        }
        Point ResolvePanelLocation(Point savedLocation,Size panelSize,Rectangle targetViewport)
        {
            if(!settings.FollowGameMonitor || targetViewport.IsEmpty) return savedLocation;
            var probe=new Point(savedLocation.X+Math.Max(0,panelSize.Width/2),savedLocation.Y+Math.Max(0,panelSize.Height/2));
            Rectangle savedMonitor=Screen.FromPoint(probe).Bounds;
            return OverlayMonitorMap.Map(savedLocation,panelSize,savedMonitor,targetViewport);
        }
        void ApplyPanelLocations(Rectangle viewport)
        {
            Action<OverlayWindow,int,int> place=(win,sx,sy)=>
            {
                if(win==null || win.IsDisposed) return;
                Point pt=ResolvePanelLocation(new Point(sx,sy),win.Size,viewport);
                if(win.Location!=pt) win.Location=pt;
            };
            place(pedals,settings.PedalsX,settings.PedalsY);
            place(table,settings.TableX,settings.TableY);
            for(int i=0;i<extras.Length;i++) place(extras[i],settings.Widgets[i].X,settings.Widgets[i].Y);
            place(brakingPanel,settings.BrakingWidget.X,settings.BrakingWidget.Y);
            place(pedalTelemetryPanel,settings.PedalTelemetryWidget.X,settings.PedalTelemetryWidget.Y);
            place(pedalWheelPanel,settings.PedalWheelWidget.X,settings.PedalWheelWidget.Y);
            place(pedalGearPanel,settings.PedalGearWidget.X,settings.PedalGearWidget.Y);
        }
        void ApplyVisibility()
        {
            double now=Now;
            bool editing=positioning.Checked;
            bool previewGear=appearancePanelIndex>=0;
            bool gameAliveNow=GameRunning();
            if(!gameAliveNow)
            {
                bool anyPedalMod=!settings.PedalsSplitModules || settings.PedalsShowTelemetry || settings.PedalsShowWheel || settings.PedalsShowGear;
                // Allow brand-new users to position and preview panels even before launching LMU!
                // As soon as positioning/gear dialog closes while LMU is closed, every panel hides cleanly.
                pedals.SetRequestedVisibility(appearancePanelIndex==0 || (editing && settings.ShowPedals && !settings.PedalsSplitModules && anyPedalMod));
                pedalTelemetryPanel.SetRequestedVisibility(appearancePanelIndex==8 || (editing && settings.ShowPedals && settings.PedalsSplitModules && settings.PedalsShowTelemetry));
                pedalWheelPanel.SetRequestedVisibility(appearancePanelIndex==9 || (editing && settings.ShowPedals && settings.PedalsSplitModules && settings.PedalsShowWheel));
                pedalGearPanel.SetRequestedVisibility(appearancePanelIndex==10 || (editing && settings.ShowPedals && settings.PedalsSplitModules && settings.PedalsShowGear));
                table.SetRequestedVisibility(appearancePanelIndex==1 || (editing && settings.ShowTable));
                for(int i=0;i<extras.Length;i++)
                    extras[i].SetRequestedVisibility(appearancePanelIndex==i+2 || (editing && settings.Widgets[i].Visible));
                brakingPanel.SetRequestedVisibility(appearancePanelIndex==7 || (editing && settings.BrakingWidget.Visible));
                PushBrakingRuntimeOptions(now);
                PushCoachRuntimeOptions(now);
                voiceOverlay.Clear();
                voiceRecordingWasValid=false;
                if(voiceDictation.Recording && !voiceStopRequested)
                {
                    voiceStopRequested=true;voiceStopAt=now;voiceDictation.Cancel();
                }
                trayVisibility.Enabled=false;
                trayVisibility.Text=editing ? "Conclua o posicionamento (Esc)" : "Mostrar / ocultar: disponível na pista";
                return;
            }
            IntPtr fg=Win32.GetForegroundWindow();
            bool gameVisible=IsGameVisibleForOverlay(fg,now);
            bool controllerFocused=Visible && WindowState!=FormWindowState.Minimized && (fg==Handle || (gearDialog!=null && !gearDialog.IsDisposed && gearDialog.IsHandleCreated && fg==gearDialog.Handle));
            bool anyPedalModule=!settings.PedalsSplitModules || settings.PedalsShowTelemetry || settings.PedalsShowWheel || settings.PedalsShowGear;
            pedals.SetRequestedVisibility(appearancePanelIndex==0 || visibility.ShouldShow(settings.ShowPedals && !settings.PedalsSplitModules && anyPedalModule,Current,now,editing,gameVisible,controllerFocused));
            pedalTelemetryPanel.SetRequestedVisibility(appearancePanelIndex==8 || visibility.ShouldShow(settings.ShowPedals && settings.PedalsSplitModules && settings.PedalsShowTelemetry,Current,now,editing,gameVisible,controllerFocused));
            pedalWheelPanel.SetRequestedVisibility(appearancePanelIndex==9 || visibility.ShouldShow(settings.ShowPedals && settings.PedalsSplitModules && settings.PedalsShowWheel,Current,now,editing,gameVisible,controllerFocused));
            pedalGearPanel.SetRequestedVisibility(appearancePanelIndex==10 || visibility.ShouldShow(settings.ShowPedals && settings.PedalsSplitModules && settings.PedalsShowGear,Current,now,editing,gameVisible,controllerFocused));
            table.SetRequestedVisibility(appearancePanelIndex==1 || visibility.ShouldShow(settings.ShowTable,Current,now,editing,gameVisible,controllerFocused));
            for(int i=0;i<extras.Length;i++)
                extras[i].SetRequestedVisibility(appearancePanelIndex==i+2 || visibility.ShouldShow(settings.Widgets[i].Visible,Current,now,editing,gameVisible,controllerFocused));
            brakingPanel.SetRequestedVisibility(appearancePanelIndex==7 || visibility.ShouldShow(settings.BrakingWidget.Visible,Current,now,editing,gameVisible,controllerFocused));
            PushBrakingRuntimeOptions(now);
            PushCoachRuntimeOptions(now);
            trayVisibility.Enabled=visibility.CanToggle(Current,now,editing);
            trayVisibility.Text=editing ? "Conclua o posicionamento para ocultar" :
                !trayVisibility.Enabled ? "Mostrar / ocultar: disponível na pista" :
                visibility.ManuallyHidden ? "Mostrar overlays na pista" : "Ocultar overlays na pista";
        }
        void ToggleVisible() { if(visibility.Toggle(Current,Now,positioning.Checked)) ApplyVisibility(); }
        public void LockPanels() { positioning.Checked=false; }
        void PositionsChanged(OverlayWindow panel)
        {
            if(closing || panel==null || panel.IsDisposed) return;
            if(panel==pedals)
            {
                settings.PedalsX=pedals.Left;settings.PedalsY=pedals.Top;
                settings.PedalsScale=(int)Math.Round(pedals.ScaleValue*100);
                settings.PedalsWidth=pedals.PreferredWidth;settings.PedalsHeight=pedals.PreferredHeight;
            }
            else if(panel==table)
            {
                settings.TableX=table.Left;settings.TableY=table.Top;
                settings.TableScale=(int)Math.Round(table.ScaleValue*100);
                settings.TableWidth=table.PreferredWidth;settings.TableHeight=table.PreferredHeight;
            }
            else if(panel==brakingPanel)
            {
                settings.BrakingWidget.X=brakingPanel.Left;settings.BrakingWidget.Y=brakingPanel.Top;
                settings.BrakingWidget.Width=brakingPanel.PreferredWidth;settings.BrakingWidget.Height=brakingPanel.PreferredHeight;
            }
            else if(panel==pedalTelemetryPanel)
            {
                settings.PedalTelemetryWidget.X=pedalTelemetryPanel.Left;settings.PedalTelemetryWidget.Y=pedalTelemetryPanel.Top;
                settings.PedalTelemetryWidget.Width=pedalTelemetryPanel.PreferredWidth;settings.PedalTelemetryWidget.Height=pedalTelemetryPanel.PreferredHeight;
            }
            else if(panel==pedalWheelPanel)
            {
                settings.PedalWheelWidget.X=pedalWheelPanel.Left;settings.PedalWheelWidget.Y=pedalWheelPanel.Top;
                settings.PedalWheelWidget.Width=pedalWheelPanel.PreferredWidth;settings.PedalWheelWidget.Height=pedalWheelPanel.PreferredHeight;
            }
            else if(panel==pedalGearPanel)
            {
                settings.PedalGearWidget.X=pedalGearPanel.Left;settings.PedalGearWidget.Y=pedalGearPanel.Top;
                settings.PedalGearWidget.Width=pedalGearPanel.PreferredWidth;settings.PedalGearWidget.Height=pedalGearPanel.PreferredHeight;
            }
            else
            {
                for(int i=0;i<extras.Length;i++)
                {
                    if(panel==extras[i])
                    {
                        var p=settings.Widgets[i];p.X=extras[i].Left;p.Y=extras[i].Top;p.Width=extras[i].PreferredWidth;p.Height=extras[i].PreferredHeight;
                        break;
                    }
                }
            }
            settings.PositionsSet=true;QueueSave();
        }
        void InitializeWidgets()
        {
            var r=Screen.PrimaryScreen.WorkingArea;
            settings.Widgets=WidgetPlacement.Expand(settings.Widgets,r);
            if(settings.BrakingWidget==null)
            {
                var bs=Painter.WidgetSize(PanelKind.Braking);
                settings.BrakingWidget=new WidgetPlacement { X=r.Left+(r.Width-bs.Width)/2,Y=r.Top+135,Visible=false };
            }
            else if(settings.BrakingWidget.Width>220 && settings.BrakingWidget.Height>0 && settings.BrakingWidget.Width>settings.BrakingWidget.Height*1.8)
            {
                var bs=Painter.WidgetSize(PanelKind.Braking);
                settings.BrakingWidget.Width=0;settings.BrakingWidget.Height=0;
                settings.BrakingWidget.X=r.Left+(r.Width-bs.Width)/2;
            }
            int splitStartX=r.Left+Math.Max(0,(r.Width-820)/2),splitY=r.Bottom-Painter.PedalsHeight-24;
            if(settings.PedalTelemetryWidget==null) settings.PedalTelemetryWidget=new WidgetPlacement { X=splitStartX,Y=splitY,Visible=true };
            if(settings.PedalWheelWidget==null) settings.PedalWheelWidget=new WidgetPlacement { X=splitStartX+480,Y=splitY,Visible=true };
            if(settings.PedalGearWidget==null) settings.PedalGearWidget=new WidgetPlacement { X=splitStartX+694,Y=splitY,Visible=true };
        }
        void ResetPositions(bool commit)
        {
            Rectangle vp=settings.FollowGameMonitor ? ResolveGameViewport() : Rectangle.Empty;
            var r=vp.IsEmpty ? Screen.PrimaryScreen.WorkingArea : vp;
            settings.PedalsScale=settings.TableScale=100;
            settings.PedalsWidth=settings.PedalsHeight=settings.TableWidth=settings.TableHeight=0;
            settings.PedalsX=r.Left+Math.Max(0,(r.Width-Painter.PedalsWidth)/2);settings.PedalsY=r.Bottom-Painter.PedalsHeight-24;
            settings.TableX=r.Left+22;settings.TableY=r.Top+120;settings.PositionsSet=true;
            for(int i=0;i<settings.Widgets.Length;i++)
            {
                var p=settings.Widgets[i];
                if(i==4) { p.X=r.Left+(r.Width-460)/2; p.Y=r.Top+24; }
                else { p.X=r.Right-(i<2 ? 344 : 690); p.Y=r.Top+120+(i%2)*300; }
                p.Width=p.Height=0;
            }
            var bs=Painter.WidgetSize(PanelKind.Braking);
            settings.BrakingWidget.X=r.Left+(r.Width-bs.Width)/2;settings.BrakingWidget.Y=r.Top+190;settings.BrakingWidget.Width=settings.BrakingWidget.Height=0;
            int splitStartX=r.Left+Math.Max(0,(r.Width-820)/2),splitY=r.Bottom-Painter.PedalsHeight-24;
            settings.PedalTelemetryWidget.X=splitStartX;settings.PedalTelemetryWidget.Y=splitY;settings.PedalTelemetryWidget.Width=settings.PedalTelemetryWidget.Height=0;
            settings.PedalWheelWidget.X=splitStartX+480;settings.PedalWheelWidget.Y=splitY;settings.PedalWheelWidget.Width=settings.PedalWheelWidget.Height=0;
            settings.PedalGearWidget.X=splitStartX+694;settings.PedalGearWidget.Y=splitY;settings.PedalGearWidget.Width=settings.PedalGearWidget.Height=0;
            if(commit) Changed();
        }
        bool SetVisibilityKey(int key,int mods)
        {
            if(sector.Busy && mods==0 && (key==(int)Keys.F6 || key==(int)Keys.F7)) return false;
            if(mods==3 && (key==(int)Keys.O || key==(int)Keys.L)) return false;
            if(visibilityHotkey!=0 && settings.HotkeyKey==key && settings.HotkeyModifiers==mods) return true;
            int newId=visibilityHotkey==3 ? 4 : 3;
            if(!Win32.RegisterHotKey(Handle,newId,(uint)mods|0x4000,(uint)key)) return false;
            if(visibilityHotkey!=0) Win32.UnregisterHotKey(Handle,visibilityHotkey);
            visibilityHotkey=newId;settings.HotkeyKey=key;settings.HotkeyModifiers=mods;hotkey.Text=KeyCapture.Display(key,mods);return true;
        }
        void BindKey()
        {
            capturing=true;bool hadTop=TopMost;TopMost=false;
            try
            {
                using(var dialog=new KeyCapture { TopMost=true }) if(dialog.ShowDialog(this)==DialogResult.OK)
                {
                    if(SetVisibilityKey(dialog.SelectedKey,dialog.SelectedModifiers)) Changed();
                    else saved.Text="Essa combinação está em uso. Seu atalho anterior foi mantido; escolha outro.";
                }
            }
            finally { capturing=false;TopMost=hadTop; }
        }
        void CalibrateWheel()
        {
            capturing=true;bool hadTop=TopMost;TopMost=false;
            try
            {
                wheel.Refresh();wheelAxes=wheel.Read(Now);
                using(var dialog=new WheelCalibrationDialog(()=>wheel.Read(Now),Current.SteeringRange>0 ? Current.SteeringRange : settings.CarMaximumRotation) { TopMost=true })
                    if(dialog.ShowDialog(this)==DialogResult.OK)
                    { settings.WheelCalibration=dialog.Calibration;settings.UsePhysicalWheel=true;physicalWheelCheck.Checked=true;Changed();saved.Text="Volante calibrado. A leitura física foi validada além de 90°."; }
            }
            finally { capturing=false;TopMost=hadTop; }
        }
        public void ReportRecoverable(string context,Exception error)
        { AppLog.Write(context,error); }
        public void RequestDisplayRefresh() { Interlocked.Exchange(ref displayRefresh,1); }
        void DisplaySettingsChanged(object sender,EventArgs e) { RequestDisplayRefresh(); }
        void Diagnostic()
        {
            if(Now-lastDiagnostic<5 || Interlocked.CompareExchange(ref diagnosticBusy,1,0)!=0) return;lastDiagnostic=Now;
            bool queued=false;
            try
            {
                var culture=System.Globalization.CultureInfo.InvariantCulture;
                var samples=History.Window(Now,1);
                string report=AppInfo.Name+" "+AppInfo.Version+"\r\n"+DateTime.Now.ToString("s")+
                    "\r\nStatus: "+Current.Status+"\r\nVersão jogo: "+Current.GameVersion+"\r\nSessão/fase: "+Current.Session+"/"+Current.Phase+
                    "\r\nCarros classificação/telemetria: "+Current.ScoringCount+"/"+Current.ActiveTelemetryCount+"\r\nIdentificação: "+Current.PlayerIdentification+
                    "\r\nID local: "+Current.PlayerId+"\r\nContadores: "+Current.ScoringEvent+"/"+Current.TelemetryEvent+
                    "\r\nET scoring/telemetria: "+Current.Elapsed.ToString(culture)+"/"+Current.TelemetryElapsed.ToString(culture)+
                    "\r\nAmostras recebidas no último segundo: "+samples.Count+
                    "\r\nAcelerador/freio: "+Current.Throttle.ToString("0.000",culture)+"/"+Current.Brake.ToString("0.000",culture)+
                    "\r\nDireção normalizada: "+Current.Steering.ToString("0.000",culture)+" ("+Current.SteeringInputSource+")"+
                    "\r\nFaixa física/setup/visual: "+Current.SteeringRange+"/"+Current.GarageSteeringRange+"/"+Current.VisualSteeringRange+
                    "\r\nFaixa usada: "+Instruments.SteeringRange(Current,Options.SteeringRange,Options.CarMaximumRotation)+" ("+Instruments.SteeringSource(Current,Options.SteeringRange)+")"+
                    "\r\nModo de direção: "+(settings.UsePhysicalWheel ? "FÍSICO" : "JOGO")+"\r\nEstado físico: "+Current.WheelStatus+
                    "\r\nDispositivo calibrado: "+(settings.WheelCalibration==null ? "nenhum" : settings.WheelCalibration.DeviceName)+
                    "\r\nÂngulo exibido: "+Instruments.SteeringAngle(Current,Options.SteeringRange,Options.SteeringGain,Options.CarMaximumRotation).ToString("0.0",culture)+
                    "\r\nLimitador: "+Current.PitLimiter+"\r\n"+penalties.Status+
                    "\r\nTravamento D/T/Zebra/ABS/TC: "+Current.FrontBrakeLock.ToString("0.00",culture)+"/"+Current.RearBrakeLock.ToString("0.00",culture)+"/"+Current.FrontLockOnKerb+"/"+Current.AbsActive+"/"+Current.TcActive+
                    "\r\nCoach/Spotter: "+(Current.Coach!=null ? Current.Coach.EffectiveModeLabel+" curvas="+Current.Coach.CornersAnalyzedSession+" dicas="+Current.Coach.TipsSpokenSession : "-")+" | "+(Current.Spotter!=null ? "spotter="+Current.Spotter.CallsSpokenSession : "-")+
                    "\r\nNa pista/local da aplicação: "+Current.InRealtime+"/"+Current.ApplicationLocation+
                    "\r\nVisibilidade: "+(OverlayVisibility.OnTrack(Current,Now) ? "leitura ativa na pista" : "oculto por menu/pausa")+
                    " • oculto pelo atalho: "+visibility.ManuallyHidden+" • posicionando: "+positioning.Checked+
                    "\r\nPainéis visíveis: "+pedals.Visible+"/"+table.Visible+"\r\nRender: "+pedals.RenderStatus+" / "+table.RenderStatus+"\r\n";
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { Directory.CreateDirectory(AppSettings.DirectoryPath);File.WriteAllText(Path.Combine(AppSettings.DirectoryPath,"diagnostico.txt"),report); }
                    catch(IOException) { } catch(UnauthorizedAccessException) { }
                    finally { Interlocked.Exchange(ref diagnosticBusy,0); }
                });
                queued=true;
            }
            catch(IOException) { } catch(UnauthorizedAccessException) { }
            finally { if(!queued) Interlocked.Exchange(ref diagnosticBusy,0); }
        }
        void Tick(object sender,EventArgs args)
        {
            if(exitAfterSector && !sector.Busy) { exitRequested=true;Close();return; }
            if(Now-lastSectorUi>=.25) { lastSectorUi=Now;UpdateSector(); }
            double now=Now;
            Frame next=pump.Latest;
            if(next!=null)
            {
                next=next.Copy();
                if(now-next.ReadAt>1) { next.Stale=true;next.HasTelemetry=false;next.Status="Sem atualização de telemetria"; }
                grid.Apply(next);countries.Apply(next,now,settings.Flags);steeringSetup.Apply(next,now);penalties.Apply(next);vehicleDamage.Apply(next,now,settings.Widgets[1].Visible);Current=next;
            }
            wheelAxes=wheel.Read(now);
            PollTrainingButtons(now);
            PollVoiceChat(now);
            PhysicalWheelState.Apply(Current,settings.UsePhysicalWheel,settings.WheelCalibration,wheelAxes,0,0);
            Display=motion.Step(Current,now,true);Display.Delta=deltaMotion.Step(Current.Delta,settings.DeltaReference,now,true);
            // Hide on state changes even while another app or a tray popup has focus.
            // Showing waits for popup/key capture to end inside OverlayWindow.
            ApplyVisibility();
            // Shell popups and the key dialog must retain focus. Acquisition runs independently.
            if(WindowInteractionPaused) return;
            IntPtr foreground=Win32.GetForegroundWindow();
            bool editorActive=gearDialog!=null && !gearDialog.IsDisposed && gearDialog.IsHandleCreated && foreground==gearDialog.Handle;
            bool learningActive=learningWindow!=null && !learningWindow.IsDisposed && learningWindow.IsHandleCreated && foreground==learningWindow.Handle;
            if(learningWindow!=null && !learningWindow.IsDisposed && !learningActive && learningWindow.TopMost) learningWindow.TopMost=false;
            bool panelActive=(Visible && WindowState!=FormWindowState.Minimized && foreground==Handle) || editorActive || learningActive;
            bool gameVisible=IsGameVisibleForOverlay(foreground,now);
            if(!panelActive && !panels.Any(p=>p.IsHandleCreated && foreground==p.Handle) && !gameVisible)
            { if(TopMost) TopMost=false; Diagnostic();return; }
            pedals.DrawFrame();pedalTelemetryPanel.DrawFrame();pedalWheelPanel.DrawFrame();pedalGearPanel.DrawFrame();extras[4].DrawFrame();brakingPanel.DrawFrame();
            if(wheelPreviewBox!=null && wheelPreviewBox.Visible) wheelPreviewBox.Invalidate();
            if(now-lastTable>=.1)
            {
                lastTable=now;
                table.FitSize(settings.FollowGameMonitor && !lastGameViewport.IsEmpty ? (Rectangle?)lastGameViewport : null);
                table.DrawFrame();
                foreach(var panel in extras) if(panel.Kind!=PanelKind.Delta)panel.DrawFrame();
            }
            if(now-lastMaintenance>=.25)
            {
                lastMaintenance=now;
                if(Interlocked.Exchange(ref displayRefresh,0)!=0)
                { foreach(var panel in panels) { panel.ResetSurface();panel.FitSize(); }lastGameViewport=Rectangle.Empty;AppLog.Write("Mudança de vídeo: painéis reajustados",null); }
                if(settings.FollowGameMonitor && !positioning.Checked && appearancePanelIndex<0)
                {
                    Rectangle vp=ResolveGameViewport();
                    if(!vp.IsEmpty && vp!=lastGameViewport)
                    {
                        lastGameViewport=vp;
                        foreach(var panel in panels) panel.FitSize(vp);
                        ApplyPanelLocations(vp);
                        foreach(var panel in panels) if(panel.Visible) panel.DrawFrame();
                    }
                }
                if(gameVisible)
                {
                    foreach(var panel in panels) panel.EnsureVisible();
                    if(voiceOverlay.Visible) Win32.SetWindowPos(voiceOverlay.Handle,new IntPtr(-1),0,0,0,0,0x213);
                }
                bool panelTop=Visible && WindowState!=FormWindowState.Minimized && panelActive && !learningActive && gearDialog==null && !capturing;
                if(TopMost!=panelTop) TopMost=panelTop;
                if(learningWindow!=null && !learningWindow.IsDisposed && learningWindow.TopMost!=learningActive) learningWindow.TopMost=learningActive;
                status.Text=pedals.RenderStatus.Length>0 ? pedals.RenderStatus : table.RenderStatus.Length>0 ? table.RenderStatus : Current.Status;
                status.ForeColor=Current.HasTelemetry ? Theme.Throttle : Theme.Muted;
                if(positioning.Checked) headerPill.SetState("POSICIONANDO PAINÉIS",Theme.Accent);
                else if(Current.HasTelemetry && !Current.Stale && Current.InRealtime) headerPill.SetState("NA PISTA • AO VIVO",Theme.Throttle);
                else if(Current.Connected) headerPill.SetState("LMU CONECTADO",Theme.Accent);
                else headerPill.SetState("AGUARDANDO LMU",Theme.Muted);
                UpdateBrakingStatusText();
                UpdateCoachStatusText();
                steeringStatus.Text=settings.UsePhysicalWheel
                    ? (settings.WheelCalibration==null
                        ? "Não calibrado — clique em Calibrar volante (leva 10 segundos)."
                        : "Calibrado: "+settings.WheelCalibration.DeviceName+" ("+Current.WheelStatus+")")
                    : "Usando giro do jogo (ative acima para sincronizar com seu volante físico).";
                Diagnostic();
            }
        }
        IntPtr ResolveGameWindow()
        {
            if(Current!=null && Current.GameWindow!=0)
            {
                IntPtr h=new IntPtr(unchecked((long)Current.GameWindow));
                if(Win32.IsWindow(h)) return h;
            }
            if(cachedGameMainWindow!=IntPtr.Zero && Win32.IsWindow(cachedGameMainWindow))
                return cachedGameMainWindow;
            return IntPtr.Zero;
        }
        bool IsGameForeground(IntPtr foreground,double now)
        {
            if(!GameRunning()) return false;
            if(foreground==IntPtr.Zero) return false;
            IntPtr root=Win32.GetAncestor(foreground,2);
            if(root==IntPtr.Zero) root=foreground;
            if(Current!=null && Current.GameWindow!=0)
            {
                ulong gw=Current.GameWindow;
                if(unchecked((ulong)foreground.ToInt64())==gw || unchecked((ulong)root.ToInt64())==gw) return true;
            }
            if(cachedGameMainWindow!=IntPtr.Zero && (foreground==cachedGameMainWindow || root==cachedGameMainWindow))
                return true;
            uint id;Win32.GetWindowThreadProcessId(root,out id);
            if(id==0) return false;
            if(id!=checkedProcess || root!=checkedWindow || now-processChecked>1)
            {
                checkedProcess=id;checkedWindow=root;processChecked=now;checkedIsGame=false;
                bool resolvedProc=false;
                string img=Win32.QueryProcessImageName(id);
                if(img.Length>0)
                {
                    resolvedProc=true;
                    string exeName=Path.GetFileNameWithoutExtension(img);
                    checkedIsGame=string.Equals(exeName,"Le Mans Ultimate",StringComparison.OrdinalIgnoreCase);
                }
                if(!resolvedProc)
                {
                    try
                    {
                        using(var process=Process.GetProcessById((int)id))
                        {
                            resolvedProc=true;
                            checkedIsGame=string.Equals(process.ProcessName,"Le Mans Ultimate",StringComparison.OrdinalIgnoreCase);
                        }
                    }
                    catch(ArgumentException) { } catch(InvalidOperationException) { } catch(System.ComponentModel.Win32Exception) { }
                }
                if(!resolvedProc)
                {
                    string title=Win32.GetWindowTitle(root);
                    if(string.Equals(title,"Le Mans Ultimate",StringComparison.OrdinalIgnoreCase)) checkedIsGame=true;
                }
            }
            return checkedIsGame;
        }
        // True when LMU is active and unobstructed on its monitor (even if the user minimized/closed
        // the controller window on another monitor or focus briefly landed on the desktop/taskbar).
        bool IsGameVisibleForOverlay(IntPtr foreground,double now)
        {
            if(!GameRunning()) return false;
            if(IsGameForeground(foreground,now)) return true;
            IntPtr gameHwnd=ResolveGameWindow();
            if(gameHwnd!=IntPtr.Zero)
            {
                if(Win32.IsIconic(gameHwnd) || !Win32.IsWindowVisible(gameHwnd)) return false;
                if(Win32.IsShellOrDesktopWindow(foreground)) return true;
                if(panels.Any(p=>p.IsHandleCreated && p.Handle==foreground)) return true;
                // On multi-monitor setups, focusing an app or desktop on a DIFFERENT monitor never covers LMU.
                try
                {
                    string fgScreen=Screen.FromHandle(foreground).DeviceName;
                    string gameScreen=Screen.FromHandle(gameHwnd).DeviceName;
                    if(!string.Equals(fgScreen,gameScreen,StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { }
                return false;
            }
            return Win32.IsShellOrDesktopWindow(foreground);
        }
        void ExitApp() { if(sector.Busy) { exitAfterSector=true;sector.RequestStop();saved.Text="Desconectando o treino antes de encerrar…";ShowController();return; }exitRequested=true;Close(); }
        void ShowController() { Show();WindowState=FormWindowState.Normal;TopMost=true;BringToFront();Activate(); }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(!exitRequested && e.CloseReason==CloseReason.UserClosing)
            {
                e.Cancel=true;Hide();TopMost=false;AppLog.Write("Painel fechado; overlays continuam ativos",null);
                if(!notifiedClose) { notifiedClose=true;tray.ShowBalloonTip(4000,AppInfo.Name+" continua na bandeja",KeyCapture.Display(settings.HotkeyKey,settings.HotkeyModifiers)+" oculta na pista • Ctrl+Alt+O reabre esta janela • Clique em Encerrar app para sair.",ToolTipIcon.Info); }
                return;
            }
            base.OnFormClosing(e);
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(positioning.Checked && (keyData&Keys.KeyCode)==Keys.Escape) { LockPanels();return true; }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        protected override void WndProc(ref Message m)
        {
            if((uint)m.Msg==Win32.OpenMessage) { ShowController();return; }
            if(m.Msg==0x219)
            {
                wheel.Refresh(); // Device arrival/removal: never enumerate on the UI thread.
                if(Now-lastAudioDeviceReset>=1.5) { lastAudioDeviceReset=Now; brakingAudio.ResetAudioDevice(); }
            }
            if(m.Msg==0x312)
            {
                if(!capturing)
                {
                    int id=m.WParam.ToInt32();if(id==1) ShowController();else if(id==2) positioning.Checked=!positioning.Checked;else if(id==visibilityHotkey) ToggleVisible();
                }
                return;
            }
            base.WndProc(ref m);
        }
        double lastErrorBalloon=-60;
        public void NotifyNonBlockingError(Exception ex)
        {
            AppLog.Write("Erro recuperado sem interromper a corrida",ex);
            if(IsDisposed) return;
            try
            {
                if(saved!=null && !saved.IsDisposed) saved.Text="Erro registrado em erro.txt (overlay mantido).";
                if(Now-lastErrorBalloon>=30)
                {
                    lastErrorBalloon=Now;
                    tray.ShowBalloonTip(4000,AppInfo.Name,"Um erro foi registrado em erro.txt sem interromper o jogo.",ToolTipIcon.Warning);
                }
            }
            catch { }
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if(!closing)
            {
                closing=true;CancelModelDownload();lmuLauncher.Dispose();sector.Dispose();timer.Stop();saveTimer.Stop();settings.Save();
                SystemEvents.DisplaySettingsChanged-=DisplaySettingsChanged;AppLog.Write("Aplicativo encerrado",null);
                for(int i=1;i<=4;i++) Win32.UnregisterHotKey(Handle,i);
                foreach(var panel in panels) panel.Close();pump.LearningSample=null;pump.Dispose();BrakingDatabase.FlushPendingSaves();deltaRepository.Dispose();learning.Dispose();
                if(learningWindow!=null && !learningWindow.IsDisposed) learningWindow.Close();
                voiceDictation.Dispose();voiceOverlay.Dispose();brakingAudio.Dispose();coachAudio.Dispose();if(previewPainter!=null) previewPainter.Dispose();if(cockpitTips!=null) cockpitTips.Dispose();countries.Dispose();steeringSetup.Dispose();vehicleDamage.Dispose();penalties.Dispose();wheel.Dispose();tray.Visible=false;tray.Dispose();trayMenu.Dispose();timer.Dispose();saveTimer.Dispose();
            }
            base.OnFormClosed(e);
        }
    }
    internal static class Program
    {
        [STAThread] static void Main()
        {
            if(Environment.OSVersion.Platform!=PlatformID.Win32NT) return;
            // Constructor and single-instance failures happen before the
            // WinForms message loop and are not covered by ThreadException.
            try { Run(); }
            catch(Exception ex) { ShowFailure("Não foi possível abrir o aplicativo.",ex); }
        }
        static bool IsLmuProcessRunning()
        {
            try
            {
                var list=Process.GetProcessesByName("Le Mans Ultimate");
                bool any=list.Length>0;
                foreach(var p in list) p.Dispose();
                return any;
            }
            catch { return false; }
        }
        static void ShowFailure(string message,Exception error)
        {
            AppLog.Write(message,error);
            // NEVER steal focus or pop a center-screen modal dialog while Le Mans Ultimate is running!
            if(IsLmuProcessRunning()) return;
            string path=Path.Combine(AppSettings.DirectoryPath,"erro.txt");
            MessageBox.Show(message+"\n\n"+error.GetType().Name+": "+error.Message+
                "\n\nEnvie uma foto desta mensagem ou o arquivo:\n"+path,
                AppInfo.Name+" • "+AppInfo.Version,MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
        static void Run()
        {
            System.Net.ServicePointManager.DefaultConnectionLimit=Math.Max(System.Net.ServicePointManager.DefaultConnectionLimit,12);
            AppLog.Write("Abertura solicitada",null);
            // ThreadException only covers the UI thread. Record fatal failures from other threads too.
            AppDomain.CurrentDomain.UnhandledException+=delegate(object sender,UnhandledExceptionEventArgs e)
            { AppLog.Write(e.IsTerminating ? "Encerramento por exceção não tratada fora da interface" : "Exceção fora da interface",e.ExceptionObject as Exception); };
            using(var mutex=new Mutex(false,"Local\\ArthurLMUOverlay"))
            {
                bool acquired;try { acquired=mutex.WaitOne(0); } catch(AbandonedMutexException) { acquired=true; }
                if(!acquired)
                {
                    AppLog.Write("Outra instância já está aberta; solicitando o painel",null);
                    if(!Win32.PostMessage(new IntPtr(0xffff),Win32.OpenMessage,IntPtr.Zero,IntPtr.Zero) && !IsLmuProcessRunning())
                        MessageBox.Show("O Arts LMU OVERLAY já está aberto. Abra o painel pelo ícone junto ao relógio do Windows.",AppInfo.Name,MessageBoxButtons.OK,MessageBoxIcon.Information);
                    return;
                }
                try
                {
                    Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Controller activeController=null;
                    Application.ThreadException+=delegate(object sender,ThreadExceptionEventArgs e)
                    {
                        // Never pop a blocking modal MessageBox mid-race! Log silently and notify in tray corner.
                        if(activeController!=null && !activeController.IsDisposed)
                        {
                            activeController.NotifyNonBlockingError(e.Exception);
                            return;
                        }
                        ShowFailure("O aplicativo encontrou um erro e será fechado.",e.Exception);
                        Application.Exit();
                    };
                    activeController=new Controller();
                    Application.Run(activeController);
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}

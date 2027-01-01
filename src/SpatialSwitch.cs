// SpatialSwitch — lightweight tray watcher that switches Windows Spatial Sound (Dolby Atmos, Windows Sonic,
// DTS Headphone:X, … or Off) automatically while selected programs run, and switches back afterwards.
//
// Build:   scripts\build.cmd   (uses the C# compiler that ships with Windows — no SDK required)
// Runtime: .NET Framework 4.8 (part of Windows 10/11). The switch itself is performed by NirSoft's
//          SoundVolumeView.exe (/SetSpatial), which must sit next to SpatialSwitch.exe (see scripts\get-soundvolumeview.cmd).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;
using Microsoft.Win32;

[assembly: AssemblyTitle("SpatialSwitch")]
[assembly: AssemblyDescription("Switch Windows Spatial Sound automatically while selected programs run")]
[assembly: AssemblyProduct("SpatialSwitch")]
[assembly: AssemblyVersion("1.4.1.0")]
[assembly: AssemblyFileVersion("1.4.1.0")]

namespace SpatialSwitch
{
    public class FormatGuid { public string Guid; public string Name; }

    public class Settings
    {
        public List<string> WatchedProcesses = new List<string>();
        /// <summary>Command-line friendly ID of the output device (SoundVolumeView format: adapter\Device\name\Render). Empty =
        /// default render device. Contains the display name, so it is kept up to date when the output is renamed.</summary>
        public string DeviceId = "";
        /// <summary>Windows' endpoint ID of the same output; survives a rename. Empty in settings files written before 1.4.0
        /// and filled in as soon as the output is found by DeviceId.</summary>
        public string DeviceItemId = "";
        /// <summary>Endpoint ID of the output used while the saved one no longer exists (see DeviceFinder). Empty = none.</summary>
        public string DeviceSubstituteId = "";
        /// <summary>Format applied while any watched program runs. Empty = spatial sound Off (plain stereo).</summary>
        public string ActiveFormat = "";
        /// <summary>Format restored when no watched program runs. Empty = spatial sound Off (plain stereo).</summary>
        public string RestoreFormat = "";
        /// <summary>True until a restore format has been adopted from the device or chosen in the window. Kept apart from
        /// RestoreFormat because "" there means Off, a deliberate choice that must never be overwritten. Absent in older
        /// settings files, which therefore count as chosen.</summary>
        public bool RestoreFormatUnset;
        public bool WatchingEnabled = true;
        public bool StartWithWindows = true;
        public bool RestoreOnExit = true;
        public int PollMs = 1000;
        /// <summary>GUID→name pairs learned from successful switches, so the status line can show names for formats we've seen.</summary>
        public List<FormatGuid> LearnedFormats = new List<FormatGuid>();
        /// <summary>The "keeps running in the notification area" tip has been shown once.</summary>
        public bool TrayHintShown;

        static string dir;
        /// <summary>Directory given on the command line (--settings &lt;dir&gt;), if any.</summary>
        public static string DirOverride;
        /// <summary>True when %APPDATA% could not be resolved and the folder next to the executable is used instead.</summary>
        public static bool DirUnresolved;
        /// <summary>True when Load() found and read settings.xml (false = built-in defaults are in use).</summary>
        public static bool Loaded;

        /// <summary>
        /// Settings directory, resolved once per process. Right after sign-in (the Run key starts us early) the
        /// roaming AppData folder can come back empty for a moment; an empty answer would silently make every path
        /// relative, the settings file would "not exist" and the app would run with an empty watch list and no log.
        /// So: shell folder, then the environment, then the folder next to the executable — never a relative path.
        /// </summary>
        public static string Dir
        {
            get
            {
                if (dir != null) return dir;
                string d = DirOverride;
                if (string.IsNullOrEmpty(d)) { try { d = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify); } catch { d = null; } }
                if (string.IsNullOrEmpty(d)) d = Environment.GetEnvironmentVariable("APPDATA");
                if (string.IsNullOrEmpty(d)) { var up = Environment.GetEnvironmentVariable("USERPROFILE"); if (!string.IsNullOrEmpty(up)) d = Path.Combine(up, "AppData", "Roaming"); }
                if (string.IsNullOrEmpty(d) || !Path.IsPathRooted(d)) { d = AppDomain.CurrentDomain.BaseDirectory; DirUnresolved = true; }
                if (string.IsNullOrEmpty(DirOverride)) d = Path.Combine(d, "SpatialSwitch");
                dir = d;
                return dir;
            }
        }
        public static string FilePath { get { return Path.Combine(Dir, "settings.xml"); } }

        public static Settings Load()
        {
            Loaded = false;
            try
            {
                if (File.Exists(FilePath))
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var loaded = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(fs);
                        Loaded = true;
                        return loaded;
                    }
            }
            catch (Exception ex)
            {
                Program.Breadcrumb("settings load failed: " + ex.GetType().Name + ": " + ex.Message); Log.Write("settings load failed: " + ex.Message);
                // the next Save() would replace the unreadable file with defaults - keep a copy so the watch list can be recovered
                try { File.Copy(FilePath, FilePath + ".bad", true); Log.Write("unreadable settings file kept as " + FilePath + ".bad"); } catch { }
            }
            return new Settings { RestoreFormatUnset = true };
        }

        /// <summary>Writes a temp file and swaps it in, so a crash or power loss mid-write never leaves a truncated settings file.</summary>
        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string tmp = FilePath + ".tmp";
                using (var fs = File.Create(tmp))
                    new XmlSerializer(typeof(Settings)).Serialize(fs, this);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null, true);
                else File.Move(tmp, FilePath);
            }
            catch (Exception ex) { Log.Write("settings save failed: " + ex.Message); }
        }
    }

    public static class Log
    {
        static readonly object gate = new object();
        public static string Path { get { return System.IO.Path.Combine(Settings.Dir, "spatialswitch.log"); } }
        public static void Write(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine;
            lock (gate)
            {
                // settings folder first; if that is not writable (unresolved profile, permissions), the folder next to the
                // executable — a log that silently goes nowhere is how a broken start stays invisible
                foreach (var p in new[] { Path, System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spatialswitch.log") })
                {
                    try
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                        Trim(p, 1024 * 1024);
                        File.AppendAllText(p, line);
                        return;
                    }
                    catch (Exception ex) { Program.Breadcrumb("log write to " + p + " failed: " + ex.GetType().Name + ": " + ex.Message); }
                }
            }
        }

        /// <summary>Once a file exceeds maxBytes, keeps only its newer half (cut at a line break).</summary>
        public static void Trim(string path, long maxBytes)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= maxBytes) return;
            string text = File.ReadAllText(path);
            int cut = text.IndexOf('\n', text.Length / 2);
            File.WriteAllText(path, cut < 0 ? "" : text.Substring(cut + 1));
        }
    }

    public class AudioDevice
    {
        /// <summary>SoundVolumeView's friendly ID (adapter\Device\name\Render): readable, but changes with a rename and need not be unique.</summary>
        public string Id;
        /// <summary>Windows' endpoint ID: unique and unaffected by a rename, but replaced when a driver re-creates the output.</summary>
        public string ItemId;
        public string Name; public string Adapter; public bool IsDefault;
        /// <summary>Spatial format GUID at the time of the query ("" = off).</summary>
        public string SpatialGuid;
        /// <summary>Identifies this output across queries.</summary>
        public string Target { get { return string.IsNullOrEmpty(ItemId) ? Id : ItemId; } }
        /// <summary>What to pass to SoundVolumeView: the friendly ID of the query this came from, or the endpoint ID if another
        /// output has the same friendly ID.</summary>
        public string Address;
        public string Label { get { return Name + " (" + Adapter + ")"; } }
        public override string ToString() { return Label + (IsDefault ? ", Windows default" : ""); }

        const string Separator = "\\Device\\";
        /// <summary>Adapter part of a friendly ID, "" if it has none.</summary>
        public static string AdapterOf(string id) { int i = (id ?? "").IndexOf(Separator, StringComparison.OrdinalIgnoreCase); return i < 0 ? "" : id.Substring(0, i); }
        /// <summary>"Name (Adapter)" from a friendly ID, for an output that is not there right now.</summary>
        public static string LabelOf(string id)
        {
            string adapter = AdapterOf(id);
            if (adapter.Length == 0) return id ?? "";
            string name = id.Substring(adapter.Length + Separator.Length);
            int end = name.LastIndexOf('\\');
            return (end > 0 ? name.Substring(0, end) : name) + " (" + adapter + ")";
        }
    }

    /// <summary>What Windows says about an endpoint ID. Away = known but unplugged or disabled; Gone = replaced, removed or never seen.</summary>
    public enum EndpointState { Unknown, Active, Away, Gone }

    /// <summary>
    /// Finds the saved output among the ones present now. Nothing identifies an output for good: the name changes with a
    /// rename, the endpoint ID when a driver re-creates it. So: endpoint ID first, then the exact friendly ID, and if Windows
    /// says the saved endpoint is gone, the only output left on the same adapter - as a substitute that never replaces the
    /// saved choice, because a switched-off monitor looks the same as a re-created output. An output that is merely unplugged
    /// or disabled is waited for, and several candidates are never guessed between.
    /// </summary>
    public static class DeviceFinder
    {
        public class Result { public AudioDevice Device; public bool Substitute; public string Note; }

        static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public static Result Find(List<AudioDevice> present, string itemId, string friendlyId, string substituteId, Func<string, EndpointState> stateOf)
        {
            if (present.Count == 0) return new Result { Note = "no outputs reported" };
            bool haveId = !string.IsNullOrEmpty(itemId);
            var state = EndpointState.Unknown;
            if (haveId)
            {
                var same = present.FirstOrDefault(d => Eq(d.ItemId, itemId));
                if (same != null) return new Result { Device = same, Note = "by endpoint ID" };
                state = stateOf(itemId);
                if (state == EndpointState.Away) return new Result { Note = "it is unplugged or disabled" };
                if (state == EndpointState.Active) return new Result { Note = "Windows knows it but SoundVolumeView does not list it" };
            }
            var named = present.Where(d => Eq(d.Id, friendlyId)).ToList();
            if (named.Count > 1) named = named.Where(d => d.IsDefault).ToList();
            if (named.Count == 1) return new Result { Device = named[0], Note = "by name" };
            if (present.Any(d => Eq(d.Id, friendlyId))) return new Result { Note = "several outputs have its name" };
            if (state != EndpointState.Gone) return new Result { Note = "no output has its name" };

            var stand = string.IsNullOrEmpty(substituteId) ? null : present.FirstOrDefault(d => Eq(d.ItemId, substituteId));
            if (stand != null) return new Result { Device = stand, Substitute = true, Note = "chosen earlier" };
            string adapter = AudioDevice.AdapterOf(friendlyId);
            var siblings = adapter.Length == 0 ? new List<AudioDevice>() : present.Where(d => Eq(d.Adapter, adapter)).ToList();
            if (siblings.Count == 1) return new Result { Device = siblings[0], Substitute = true, Note = "the only output on " + adapter };
            return new Result { Note = siblings.Count == 0 ? "it no longer exists" : "it no longer exists and " + adapter + " has several outputs" };
        }
    }

    /// <summary>
    /// Windows Core Audio, used for the two things SoundVolumeView cannot tell: why an endpoint is missing, and when outputs
    /// appear, disappear or are renamed. Windows calls the sink on its own threads; it only sets a flag that the poll timer
    /// picks up, so watching costs nothing while nothing changes.
    /// </summary>
    public static class Endpoints
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IntPtr device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, out IntPtr instance);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
            [PreserveSig] int GetId(out IntPtr id);
            [PreserveSig] int GetState(out int state);
        }

        [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Set; public int Id; }

        [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
        }

        class Sink : IMMNotificationClient
        {
            // PKEY_Device_DeviceDesc / _FriendlyName and PKEY_DeviceInterface_FriendlyName; every other property (volume
            // effects, the spatial format itself) changes often and does not matter here
            static readonly Guid device = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), adapter = new Guid("026E516E-B814-414B-83CD-856D6FEF4822");
            static int Mark(string id) { if (id == null || !id.StartsWith("{0.0.1.", StringComparison.Ordinal)) { changedAt = Environment.TickCount; changed = true; } return 0; }   // {0.0.1. = recording device
            public int OnDeviceStateChanged(string id, int state) { return Mark(id); }
            public int OnDeviceAdded(string id) { return Mark(id); }
            public int OnDeviceRemoved(string id) { return Mark(id); }
            public int OnDefaultDeviceChanged(int flow, int role, string id) { return 0; }
            public int OnPropertyValueChanged(string id, PropertyKey key) { return key.Set == device && (key.Id == 2 || key.Id == 14) || key.Set == adapter && key.Id == 2 ? Mark(id) : 0; }
        }

        static IMMDeviceEnumerator enumerator; static Sink sink;
        static volatile bool changed; static volatile int changedAt;

        public static bool Watching { get { return sink != null; } }

        public static void Watch()
        {
            try
            {
                var e = (IMMDeviceEnumerator)new DeviceEnumerator(); var k = new Sink();
                int hr = e.RegisterEndpointNotificationCallback(k);
                if (hr == 0) { enumerator = e; sink = k; }
                else Log.Write("device notifications unavailable: 0x" + hr.ToString("X8"));
            }
            catch (Exception ex) { Log.Write("device notifications unavailable: " + ex.Message); }
        }

        public static void Unwatch()
        {
            if (sink == null) return;
            try { enumerator.UnregisterEndpointNotificationCallback(sink); } catch { }
            sink = null; enumerator = null;
        }

        /// <summary>True once per burst of changes, after it has been quiet for quietMs (one plug-in raises several events).</summary>
        public static bool TakeChange(int quietMs)
        {
#if TEST
            if (TestHook("changed.flag", true) != null) return true;
#endif
            int at = changedAt;
            if (!changed || unchecked(Environment.TickCount - at) < quietMs) return false;
            changed = false;
            if (changedAt != at) changed = true;   // another event came in meanwhile: look again once that one has settled
            return true;
        }

#if TEST
        /// <summary>tests\run.ps1 scripts device changes and endpoint states through files next to the test executable.</summary>
        static string TestHook(string file, bool consume)
        {
            string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file);
            if (!File.Exists(p)) return null;
            string text = File.ReadAllText(p); if (consume) File.Delete(p);
            return text;
        }
#endif

        public static EndpointState StateOf(string itemId)
        {
#if TEST
            return (TestHook("away.txt", false) ?? "").Contains(itemId) ? EndpointState.Away : EndpointState.Gone;
#else
            try
            {
                IMMDevice d; int state;
                int hr = ((IMMDeviceEnumerator)new DeviceEnumerator()).GetDevice(itemId, out d);
                if (hr == unchecked((int)0x80070490)) return EndpointState.Gone;   // ERROR_NOT_FOUND
                if (hr != 0 || d == null || d.GetState(out state) != 0) return EndpointState.Unknown;
                return state == 1 ? EndpointState.Active : state == 4 ? EndpointState.Gone : EndpointState.Away;   // 4 = not present, 2 = disabled, 8 = unplugged
            }
            catch (Exception ex) { Log.Write("endpoint state: " + ex.Message); return EndpointState.Unknown; }
#endif
        }
    }

    /// <summary>
    /// Spatial formats. Windows learns about them from Store packages (Dolby Access, DTS Sound Unbound, …) that
    /// register "windows.mediaCodec" audio encoders taking PCM input; Windows Sonic is built in. SoundVolumeView
    /// accepts either a format's display name or its GUID.
    /// </summary>
    public static class Formats
    {
        public const string Off = "";
        public const string OffLabel = "Off (plain stereo)";
        public const string WindowsSonic = "Windows Sonic for Headphones";
        const string PcmFloatSubtype = "00000003-0000-0010-8000-00AA00389B71";

        static readonly Dictionary<string, string> guidNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "{1459AC38-3875-49BF-BB59-0FE80F4D395D}", "Dolby Atmos for Headphones" },
            { "{B53D940C-B846-4831-9F76-D102B9B725A0}", WindowsSonic },
        };

        /// <summary>Remembers the name of a GUID that has none yet; a known name is never replaced.</summary>
        public static void Learn(string guid, string name) { if (!string.IsNullOrEmpty(guid) && !string.IsNullOrEmpty(name) && !guidNames.ContainsKey(guid)) guidNames[guid] = name; }
        public static bool IsKnownGuid(string guid) { return guidNames.ContainsKey(guid ?? ""); }

        /// <summary>Turns a GUID reported by the system into a name if known; unknown GUIDs are kept verbatim (SoundVolumeView accepts GUIDs).</summary>
        public static string FromGuid(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return Off;
            string n; return guidNames.TryGetValue(guid, out n) ? n : guid;
        }
        /// <summary>True if both denote the same format; each side may be a name, a GUID or "" (Off). A name and a GUID
        /// only match once that GUID's name is known (built in, or learned from an earlier switch).</summary>
        public static bool Same(string a, string b) { return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase); }
        static string Normalize(string f) { f = (f ?? "").Trim(); return f.StartsWith("{") ? FromGuid(f) : f; }
        /// <summary>True if a GUID is known for this format name, i.e. a device reading can confirm or rule it out.</summary>
        public static bool IsKnownName(string name) { return guidNames.Values.Any(v => string.Equals(v, name, StringComparison.OrdinalIgnoreCase)); }
        public static string Label(string format) { return string.IsNullOrEmpty(format) ? OffLabel : format; }
        public static string FromLabel(string label) { var t = (label ?? "").Replace("\"", "").Trim(); return t == OffLabel ? Off : t; }

        /// <summary>
        /// Formats installed on this machine: Windows Sonic plus every PCM-input audio encoder that installed packages
        /// register — the same set the Settings app offers (a format may still not apply to a given device type;
        /// the switch is verified by reading the device back, see MainForm.Apply). Reading every manifest takes about 250 ms;
        /// a package's full name includes its version, so each one is read only once.
        /// </summary>
        static readonly Dictionary<string, List<string>> encodersByPackage = new Dictionary<string, List<string>>();
        public static List<string> Installed()
        {
            var list = new List<string> { WindowsSonic };
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                {
                    if (root != null)
                        foreach (var sub in root.GetSubKeyNames())
                        {
                            try
                            {
                                List<string> names;
                                if (!encodersByPackage.TryGetValue(sub, out names))
                                {
                                    string folder;
                                    using (var k = root.OpenSubKey(sub)) folder = k == null ? null : k.GetValue("PackageRootFolder") as string;
                                    if (string.IsNullOrEmpty(folder)) continue;
                                    var manifest = Path.Combine(folder, "AppxManifest.xml");
                                    if (!File.Exists(manifest)) continue;
                                    encodersByPackage[sub] = names = SpatialEncodersIn(manifest);
                                }
                                foreach (var n in names)
                                    if (!list.Contains(n, StringComparer.OrdinalIgnoreCase)) list.Add(n);
                            }
                            catch { }
                        }
                }
            }
            catch (Exception ex) { Log.Write("format enumeration: " + ex.Message); }
            return list;
        }

        static List<string> SpatialEncodersIn(string manifestPath)
        {
            var found = new List<string>();
            string text;
            try { text = File.ReadAllText(manifestPath); } catch { return found; }
            if (text.IndexOf("audioEncoder", StringComparison.OrdinalIgnoreCase) < 0) return found;   // cheap pre-filter
            try
            {
                var doc = new XmlDocument(); doc.LoadXml(text);
                foreach (XmlNode codec in doc.SelectNodes("//*[local-name()='MediaCodec' and @Category='audioEncoder']"))
                {
                    var name = codec.Attributes["DisplayName"] == null ? null : codec.Attributes["DisplayName"].Value;
                    if (string.IsNullOrEmpty(name)) continue;
                    bool takesPcm = false;
                    foreach (XmlNode it in codec.SelectNodes(".//*[local-name()='InputType']"))
                        if (it.Attributes["SubType"] != null && string.Equals(it.Attributes["SubType"].Value, PcmFloatSubtype, StringComparison.OrdinalIgnoreCase)) takesPcm = true;
                    if (takesPcm) found.Add(name);
                }
            }
            catch (Exception ex) { Log.Write("manifest parse (" + manifestPath + "): " + ex.Message); }
            return found;
        }
    }

    /// <summary>
    /// Windows' "Mono audio" accessibility setting. While it is in effect Windows refuses every spatial format on every output,
    /// without giving a reason. The stored value is not always in effect: a Windows start can leave it unapplied (Settings then
    /// shows the switch as off) and the next one apply it, so it only explains a switch that failed and predicts nothing.
    /// </summary>
    public static class MonoAudio
    {
        public static bool On
        {
            get
            {
#if TEST
                return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mono.txt"));
#else
                try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Multimedia\Audio")) return k != null && Convert.ToInt32(k.GetValue("AccessibilityMonoMixState", 0)) != 0; }
                catch { return false; }
#endif
            }
        }
    }

    /// <summary>
    /// Names of the running processes. Reading them takes about 3 ms, asking only for the process IDs 0.06 ms, so the names are
    /// read again only when the IDs changed (and every 10 s, in case an ID was reused between two looks).
    /// </summary>
    public static class ProcessList
    {
        [DllImport("kernel32.dll", EntryPoint = "K32EnumProcesses")] static extern bool EnumProcesses([Out] int[] ids, int size, out int used);

        static int[] ids = new int[1024], lastIds = new int[0];
        static int lastCount = -1, lastRead;
        static HashSet<string> names;

        public static HashSet<string> Names()
        {
            int used;
            bool ok = EnumProcesses(ids, ids.Length * 4, out used);
            while (ok && used == ids.Length * 4) { ids = new int[ids.Length * 2]; ok = EnumProcesses(ids, ids.Length * 4, out used); }
            int count = ok ? used / 4 : -1;
            bool same = ok && names != null && count == lastCount && unchecked(Environment.TickCount - lastRead) < 10000;
            for (int i = 0; same && i < count; i++) same = ids[i] == lastIds[i];
            if (same) return names;

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses()) { try { found.Add(p.ProcessName); } catch { } finally { p.Dispose(); } }
            if (lastIds.Length < ids.Length) lastIds = new int[ids.Length];
            if (ok) Array.Copy(ids, lastIds, count);
            lastCount = count; lastRead = Environment.TickCount; names = found;
            return names;
        }
    }

    /// <summary>Thin wrapper around NirSoft SoundVolumeView.exe.</summary>
    public static class Svv
    {
        public static string ExePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoundVolumeView.exe"); } }
        public static bool Available { get { return File.Exists(ExePath); } }
        /// <summary>/SetSpatial was updated for Windows 11 25H2 in 2.48; older builds may silently do nothing there.</summary>
        public static readonly Version MinVersion = new Version(2, 48);

        /// <summary>File version of SoundVolumeView.exe, or null if it is missing or unreadable. Read from the version
        /// string: NirSoft stores "2.53" as the numeric parts 2.5.3.0.</summary>
        public static Version FileVersion()
        {
            try
            {
                Version v;
                return Version.TryParse((FileVersionInfo.GetVersionInfo(ExePath).FileVersion ?? "").Trim(), out v) ? v : null;
            }
            catch { return null; }
        }

        static int Run(string args)
        {
            var psi = new ProcessStartInfo(ExePath, args) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            try
            {
                // can throw: exe deleted or blocked, or Windows refusing new processes while the session ends
                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return -1; }
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { Log.Write("SoundVolumeView " + args + " failed to run: " + ex.Message); return -1; }
        }

        /// <summary>Asks SoundVolumeView to set the format. Note: it returns 0 even for a format that is not installed
        /// (nothing changes then), so callers must read the device back — see MainForm.Apply.</summary>
        public static bool SetSpatial(AudioDevice device, string format)
        {
            int rc = Run("/SetSpatial \"" + device.Address + "\" \"" + (format ?? "").Replace("\"", "") + "\"");
            Log.Write("SetSpatial [" + device.Id + "] -> " + Formats.Label(format) + "  rc=" + rc);
            return rc == 0;
        }

        static List<Dictionary<string, string>> Export()
        {
            var rows = new List<Dictionary<string, string>>();
            string tmp = Path.Combine(Path.GetTempPath(), "spatialswitch-devices-" + Process.GetCurrentProcess().Id + ".csv");
            // never read a previous export: a run that "succeeds" without writing would otherwise report stale device state
            try { File.Delete(tmp); } catch { return rows; }
            string[] lines;
            try
            {
                if (Run("/scomma \"" + tmp + "\"") != 0 || !File.Exists(tmp)) return rows;
                using (var sr = new StreamReader(tmp, Encoding.Default, true)) lines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            }
            finally { try { File.Delete(tmp); } catch { } }
            if (lines.Length < 2) return rows;
            var header = ParseCsvLine(lines[0]);
            for (int i = 1; i < lines.Length; i++)
            {
                var f = ParseCsvLine(lines[i]);
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < header.Count && c < f.Count; c++) d[header[c]] = f[c];
                rows.Add(d);
            }
            return rows;
        }

        static List<string> ParseCsvLine(string line)
        {
            var result = new List<string>(); var sb = new StringBuilder(); bool inQ = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (inQ)
                {
                    if (ch == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else inQ = false; }
                    else sb.Append(ch);
                }
                else if (ch == '"') inQ = true;
                else if (ch == ',') { result.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            result.Add(sb.ToString());
            return result;
        }

        static string Get(Dictionary<string, string> d, string key) { string v; return d.TryGetValue(key, out v) ? v : ""; }

        /// <summary>The outputs usable right now (SoundVolumeView can also list unplugged and disabled ones, depending on its settings).</summary>
        public static List<AudioDevice> RenderDevices()
        {
            var list = new List<AudioDevice>();
            foreach (var r in Export())
            {
                if (Get(r, "Type") != "Device" || Get(r, "Direction") != "Render") continue;
                string state = Get(r, "Device State");
                if (state.Length > 0 && !string.Equals(state, "Active", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new AudioDevice
                {
                    Id = Get(r, "Command-Line Friendly ID"), ItemId = Get(r, "Item ID"), Name = Get(r, "Name"), Adapter = Get(r, "Device Name"),
                    IsDefault = Get(r, "Default").IndexOf("Render", StringComparison.OrdinalIgnoreCase) >= 0, SpatialGuid = Get(r, "Spatial Guid")
                });
            }
            foreach (var d in list) d.Address = list.Count(o => string.Equals(o.Id, d.Id, StringComparison.OrdinalIgnoreCase)) > 1 ? d.Target : d.Id;
            return list;
        }
    }

    /// <summary>
    /// Visual tokens. The window is deliberately native (Segoe UI, standard controls); the only colour is the state band
    /// at the top and the matching dot on the tray icon, so colour always means "this is what you hear right now".
    /// </summary>
    static class Ui
    {
        public static float Scale = 1f;
        public static int S(int px) { return (int)Math.Round(px * Scale); }

        /// <summary>A Windows contrast theme is on: use its colours instead of ours.</summary>
        public static readonly bool Contrast = SystemInformation.HighContrast;
        public static readonly Color Paper = Contrast ? SystemColors.Window : Color.White;
        public static readonly Color Ink = Contrast ? SystemColors.WindowText : Color.FromArgb(0x1F, 0x1F, 0x1F);
        public static readonly Color Muted = Contrast ? SystemColors.WindowText : Color.FromArgb(0x5B, 0x5B, 0x63);
        public static readonly Color Hairline = Contrast ? SystemColors.WindowText : Color.FromArgb(0xE2, 0xE2, 0xE7);
        public static readonly Color Running = Contrast ? SystemColors.WindowText : Color.FromArgb(0x8F, 0x55, 0x00);
        public static readonly Color Link = Contrast ? SystemColors.HotTrack : Color.FromArgb(0x1F, 0x4F, 0xC4);

        public static Font Body, Strong, Title;

        public static void Init()
        {
            if (Body != null) return;
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f; } catch { }
            Body = new Font("Segoe UI", 9f);
            Strong = new Font("Segoe UI Semibold", 9f);
            Title = new Font("Segoe UI Semibold", 14f);
        }

        /// <summary>The app icon at the requested size, from the multi-size .ico embedded in the executable.</summary>
        public static Icon AppIcon(Size size)
        {
            try
            {
                using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("SpatialSwitch.icon.ico"))
                    if (st != null) return size.IsEmpty ? new Icon(st) : new Icon(st, size);
            }
            catch { }
            return (Icon)SystemIcons.Application.Clone();
        }
    }

    /// <summary>What the state band and the tray dot express.</summary>
    public enum Mood { Spatial, Stereo, Holding, Problem }

    /// <summary>
    /// The band at the top of the window: a tinted strip whose colour is the current state, the format you hear in large
    /// type, the device beneath it, and one sentence about what happens next. Height follows the text.
    /// </summary>
    public class StateBand : Control
    {
        string title = "", device = "", detail = "";
        Mood mood = Mood.Stereo; bool hollow;

        public static Color Tint(Mood m)
        {
            if (Ui.Contrast) return Ui.Paper;
            switch (m)
            {
                case Mood.Spatial: return Color.FromArgb(0xE8, 0xEE, 0xFD);
                case Mood.Holding: return Color.FromArgb(0xFC, 0xEF, 0xD5);
                case Mood.Problem: return Color.FromArgb(0xFB, 0xE6, 0xE5);
                default: return Color.FromArgb(0xF0, 0xF0, 0xF3);
            }
        }
        public static Color Dot(Mood m)
        {
            switch (m)
            {
                case Mood.Spatial: return Color.FromArgb(0x33, 0x55, 0xD1);
                case Mood.Holding: return Color.FromArgb(0xB4, 0x6C, 0x00);
                case Mood.Problem: return Color.FromArgb(0xC4, 0x2B, 0x1C);
                default: return Color.FromArgb(0x84, 0x84, 0x8E);
            }
        }

        public StateBand()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        public void SetState(string title, string device, string detail, Mood mood, bool hollow)
        {
            this.title = title ?? ""; this.device = device ?? ""; this.detail = detail ?? ""; this.mood = mood; this.hollow = hollow;
            AccessibleName = this.title;
            AccessibleDescription = (this.device + ". " + this.detail).Trim(' ', '.');
            FitHeight();
            Invalidate();
        }

        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl | TextFormatFlags.Left | TextFormatFlags.Top;
        int Pad { get { return Ui.S(18); } }
        int DotSize { get { return Ui.S(10); } }
        int TextLeft { get { return Pad + DotSize + Ui.S(12); } }
        int TextWidth { get { return Math.Max(Ui.S(120), Width - TextLeft - Pad); } }

        int H(string text, Font f) { return text.Length == 0 ? 0 : TextRenderer.MeasureText(text, f, new Size(TextWidth, int.MaxValue), Wrap).Height; }

        void FitHeight()
        {
            int h = Pad + H(title, Ui.Title);
            if (device.Length > 0) h += Ui.S(2) + H(device, Ui.Body);
            if (detail.Length > 0) h += Ui.S(8) + H(detail, Ui.Body);
            h += Pad;
            if (Height != h) Height = h;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); FitHeight(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(Tint(mood))) g.FillRectangle(b, ClientRectangle);
            int y = Pad, x = TextLeft, w = TextWidth;

            // the dot sits on the centre of the title's first line
            var dot = new Rectangle(Pad, y + (Ui.Title.Height - DotSize) / 2, DotSize, DotSize);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            if (hollow) using (var p = new Pen(Dot(mood), Math.Max(1.5f, Ui.Scale * 1.5f))) g.DrawEllipse(p, dot.X + 1, dot.Y + 1, dot.Width - 2, dot.Height - 2);
            else using (var b = new SolidBrush(Dot(mood))) g.FillEllipse(b, dot);

            int th = H(title, Ui.Title);
            TextRenderer.DrawText(g, title, Ui.Title, new Rectangle(x, y, w, th), Ui.Ink, Wrap); y += th;
            if (device.Length > 0)
            {
                y += Ui.S(2); int dh = H(device, Ui.Body);
                TextRenderer.DrawText(g, device, Ui.Body, new Rectangle(x, y, w, dh), Ui.Muted, Wrap); y += dh;
            }
            if (detail.Length > 0)
            {
                y += Ui.S(8); int xh = H(detail, Ui.Body);
                TextRenderer.DrawText(g, detail, Ui.Body, new Rectangle(x, y, w, xh), Ui.Ink, Wrap);
            }
        }
    }

    /// <summary>Picks a running program by name. Lists windowed programs first (games have windows), searchable.</summary>
    public class PickRunningForm : Form
    {
        public string Chosen;
        readonly ListView list; readonly TextBox search; readonly CheckBox showAll; readonly Button ok;
        readonly Dictionary<string, string> titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> windowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        public PickRunningForm()
        {
            Text = "Add a running program"; Font = Ui.Body; ForeColor = Ui.Ink; BackColor = Ui.Paper;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            ClientSize = new Size(Ui.S(480), Ui.S(440));
            MinimumSize = SizeFromClientSize(new Size(Ui.S(380), Ui.S(320)));

            var hint = new Label { Text = "Start the game first, then pick it here.", AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(0, 0, 0, Ui.S(8)) };
            search = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, Ui.S(8)) };
            search.HandleCreated += (o, e) => SendMessage(search.Handle, 0x1501 /* EM_SETCUEBANNER */, (IntPtr)1, "Search by name or window title");
            list = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, Ui.S(8)) };
            list.Columns.Add("Program", Ui.S(200)); list.Columns.Add("Window", Ui.S(240));
            list.Resize += (o, e) => { int w = list.ClientSize.Width - list.Columns[0].Width; if (w > Ui.S(60)) list.Columns[1].Width = w; };
            showAll = new CheckBox { Text = "Show background processes", AutoSize = true, Margin = new Padding(0, 0, 0, Ui.S(12)) };
            ok = new Button { Text = "Add", DialogResult = DialogResult.OK, Enabled = false, AutoSize = true, MinimumSize = new Size(Ui.S(88), 0) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(Ui.S(88), 0) };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            buttons.Controls.Add(cancel); buttons.Controls.Add(ok);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(Ui.S(16)) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(hint, 0, 0); root.Controls.Add(search, 0, 1); root.Controls.Add(list, 0, 2); root.Controls.Add(showAll, 0, 3); root.Controls.Add(buttons, 0, 4);
            Controls.Add(root);
            AcceptButton = ok; CancelButton = cancel;

            int self = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == self || p.Id <= 4) continue;
                    string name = p.ProcessName + ".exe", title = "";
                    try { if (p.MainWindowHandle != IntPtr.Zero) { title = p.MainWindowTitle ?? ""; windowed.Add(name); } } catch { }
                    string have;
                    if (!titles.TryGetValue(name, out have) || (have.Length == 0 && title.Length > 0)) titles[name] = title;
                }
                catch { }
                finally { p.Dispose(); }
            }

            search.TextChanged += (o, e) => Fill();
            search.KeyDown += (o, e) => { if (e.KeyCode == Keys.Down && list.Items.Count > 0) { list.Focus(); list.Items[0].Selected = true; e.Handled = true; } };
            showAll.CheckedChanged += (o, e) => Fill();
            list.SelectedIndexChanged += (o, e) => { ok.Enabled = list.SelectedItems.Count > 0; Chosen = ok.Enabled ? list.SelectedItems[0].Text : null; };
            list.ItemActivate += (o, e) => { if (Chosen != null) { DialogResult = DialogResult.OK; Close(); } };
            Fill();
        }

        void Fill()
        {
            string q = search.Text.Trim();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var kv in titles.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!showAll.Checked && !windowed.Contains(kv.Key)) continue;
                if (q.Length > 0 && kv.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && kv.Value.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                list.Items.Add(new ListViewItem(new[] { kv.Key, kv.Value }));
            }
            list.EndUpdate();
            ok.Enabled = false; Chosen = null;
        }
    }

    public class MainForm : Form
    {
        readonly Settings s;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        readonly StateBand band;
        readonly ListBox lstApps; readonly Label lblEmpty; readonly Button btnAddExe, btnRemove;
        readonly ComboBox cboDevice, cboActive, cboRestore;
        readonly CheckBox chkEnabled, chkAutostart, chkRestoreExit;
        readonly ToolStripLabel miState;
        readonly ToolStripMenuItem miEnabled, miSetNow;
        bool overrideActive;      // true while WE have applied the "active" format because a watched program runs
        bool lastApplyFailed;     // the last switch did not take effect (format probably not installed for this device)
        bool monoBlocked;         // ... because Windows' mono audio is on; repeated as soon as that is switched off
        string lastRequested = ""; // format of the last switch, for the failure message
        bool reallyExit, populating;
        string current;           // what the device reports: format name or GUID, "" = Off; null = not known / device not found
        bool deviceQueried;       // current has been read at least once
        AudioDevice device;       // the output in use as of the last query, null = not found
        bool substitute;          // device stands in for the saved output, which no longer exists
        string deviceNote = "";   // last logged reason for a missing output or a substitute, so it is logged once
        bool lastApplyMissing;    // the last switch failed because the output was missing
        string lastBefore = "";   // format GUID the output had before the last switch
        bool startChecksDone;     // first-start adoption and self-heal have run (they need the output)
        AudioDevice held; string heldBefore;   // output the override was applied to, and the format it had before
        string owed;              // format an automatic switch could not apply because the output was missing; null = none
        bool listEmpty;           // SoundVolumeView reported no outputs at all, i.e. the query itself failed
        int lastLook, lookDelay = FirstLook;   // TickCount of the last look for the output, and when to look again unasked
        const int FirstLook = 3000, MaxLook = 60000;
        bool sessionEnding;       // Windows asked whether the session may end; it can still be cancelled
        List<string> running = new List<string>();   // watched entries running right now
        List<string> installedFormats;
        Icon trayIcon; IntPtr trayIconHandle; string trayIconKey;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        public MainForm(bool startHidden)
        {
            s = Settings.Load();
            Log.Write(Settings.Loaded
                ? "settings loaded from " + Settings.FilePath + ": " + s.WatchedProcesses.Count + " watched program(s), device '" + s.DeviceId + "', active '" + Formats.Label(s.ActiveFormat) + "', restore '" + Formats.Label(s.RestoreFormat) + "'"
                : "no usable settings file at " + Settings.FilePath + " -> defaults (nothing is watched until programs are added)");
            foreach (var fg in s.LearnedFormats) Formats.Learn(fg.Guid, fg.Name);

            Ui.Init();
            SuspendLayout();
            Text = "SpatialSwitch"; Font = Ui.Body; ForeColor = Ui.Ink; BackColor = Ui.Paper;
            AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; KeyPreview = true;
            Icon = Ui.AppIcon(Size.Empty);

            band = new StateBand { Dock = DockStyle.Top };

            // ── games and programs ──
            var lblPrograms = new Label { Text = "Games and programs", Font = Ui.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, Ui.S(2)) };
            var lblHelp = new Label { Text = "Spatial sound changes while any of these is running.", AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(0, 0, 0, Ui.S(8)) };
            lstApps = new ListBox { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, SelectionMode = SelectionMode.MultiExtended, IntegralHeight = false, BorderStyle = BorderStyle.Fixed3D, AccessibleName = "Games and programs" };
            lstApps.ItemHeight = Ui.Body.Height + Ui.S(10);
            foreach (var w in s.WatchedProcesses) lstApps.Items.Add(w);
            lstApps.DrawItem += DrawProgram;
            lstApps.Enter += (o, e) => lstApps.Invalidate(); lstApps.Leave += (o, e) => lstApps.Invalidate();
            lstApps.KeyDown += (o, e) => { if (e.KeyCode == Keys.Delete) { RemoveSelected(); e.Handled = true; } };
            lblEmpty = new Label
            {
                Text = "No programs yet." + Environment.NewLine + "Add games with their own 3D audio, like Valorant or CS2.",
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Muted, BackColor = SystemColors.Window,
                Padding = new Padding(Ui.S(16), 0, Ui.S(16), 0)
            };
            // same 1 px border as the themed list it stands in for
            lblEmpty.Paint += (o, e) => { using (var p = new Pen(Color.FromArgb(0x82, 0x87, 0x90))) e.Graphics.DrawRectangle(p, 0, 0, lblEmpty.Width - 1, lblEmpty.Height - 1); };
            var listHost = new Panel { Margin = new Padding(0, 0, Ui.S(12), 0), Size = new Size(Ui.S(300), lstApps.ItemHeight * 6 + 2), MinimumSize = new Size(0, lstApps.ItemHeight * 3 + 2), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom };
            listHost.Controls.Add(lstApps); listHost.Controls.Add(lblEmpty);

            // explicit font: the buttons are measured before they are parented and would otherwise use the default font
            btnAddExe = new Button { Text = "Add program…", Font = Ui.Body };
            var btnAddRun = new Button { Text = "Add running program…", Font = Ui.Body };
            btnRemove = new Button { Text = "Remove", Enabled = false, Font = Ui.Body };
            var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
            int bw = new[] { btnAddExe, btnAddRun, btnRemove }.Max(b => b.GetPreferredSize(Size.Empty).Width) + Ui.S(16);
            foreach (var b in new[] { btnAddExe, btnAddRun, btnRemove })
            {
                b.Size = new Size(bw, b.GetPreferredSize(Size.Empty).Height + Ui.S(4));
                b.Margin = new Padding(0, 0, 0, Ui.S(6));
                stack.Controls.Add(b);
            }
            btnAddExe.Click += (o, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Choose the game's .exe file" })
                    if (d.ShowDialog(this) == DialogResult.OK) AddWatched(Path.GetFileName(d.FileName));
            };
            btnAddRun.Click += (o, e) => { using (var d = new PickRunningForm()) if (d.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(d.Chosen)) AddWatched(d.Chosen); };
            btnRemove.Click += (o, e) => RemoveSelected();
            lstApps.SelectedIndexChanged += (o, e) => btnRemove.Enabled = lstApps.SelectedItems.Count > 0;

            // ── the rule ──
            cboActive = new ComboBox { Font = Ui.Body, DropDownStyle = ComboBoxStyle.DropDown, Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "Format while one runs" };
            cboRestore = new ComboBox { Font = Ui.Body, DropDownStyle = ComboBoxStyle.DropDown, Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "Format otherwise" };
            cboDevice = new ComboBox { Font = Ui.Body, DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "Output device" };
            cboActive.Text = Formats.Label(s.ActiveFormat);
            cboRestore.Text = Formats.Label(s.RestoreFormat);
            foreach (var c in new[] { cboActive, cboRestore })
            {
                c.SelectionChangeCommitted += (o, e) => BeginInvoke(new Action(CommitFormats));   // Text updates after this event
                c.Leave += (o, e) => CommitFormats();
                c.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { CommitFormats(); e.Handled = e.SuppressKeyPress = true; } };
            }
            cboDevice.SelectionChangeCommitted += (o, e) => CommitDevice();
            var btnUseCurrent = new Button { Text = "Use current", Font = Ui.Body, Size = new Size(bw, btnAddExe.Height) };
            btnUseCurrent.Click += (o, e) =>
            {
                var cur = CurrentFormat();
                if (cur == null) return;
                cboRestore.Text = Formats.Label(cur); CommitFormats();
            };

            chkEnabled = new CheckBox { Text = "Switch automatically", AutoSize = true, Checked = s.WatchingEnabled, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            chkAutostart = new CheckBox { Text = "Start with Windows", AutoSize = true, Checked = s.StartWithWindows, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            chkRestoreExit = new CheckBox { Text = "Switch back when SpatialSwitch quits", AutoSize = true, Checked = s.RestoreOnExit, Margin = Padding.Empty };
            chkEnabled.CheckedChanged += (o, e) => SetWatching(chkEnabled.Checked);
            chkAutostart.CheckedChanged += (o, e) => { s.StartWithWindows = chkAutostart.Checked; s.Save(); ApplyAutostart(); };
            chkRestoreExit.CheckedChanged += (o, e) => { s.RestoreOnExit = chkRestoreExit.Checked; s.Save(); };
            var checks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, Ui.S(16), 0, 0) };
            checks.Controls.AddRange(new Control[] { chkEnabled, chkAutostart, chkRestoreExit });

            var body = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Padding = new Padding(Ui.S(18), Ui.S(16), Ui.S(18), Ui.S(12)) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            int r = 0;
            body.Controls.Add(lblPrograms, 0, r); body.SetColumnSpan(lblPrograms, 3); r++;
            body.Controls.Add(lblHelp, 0, r); body.SetColumnSpan(lblHelp, 3); r++;
            int listRow = r;
            body.Controls.Add(listHost, 0, r); body.SetColumnSpan(listHost, 2); body.Controls.Add(stack, 2, r); r++;
            AddRuleRow(body, r++, "While one runs", cboActive, null, Ui.S(18));
            AddRuleRow(body, r++, "Otherwise", cboRestore, btnUseCurrent, Ui.S(8));
            AddRuleRow(body, r++, "Output device", cboDevice, null, Ui.S(8));
            body.Controls.Add(checks, 0, r); body.SetColumnSpan(checks, 3); r++;
            for (int i = 0; i < r; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // ── footer ──
            var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 3, AutoSize = true, Padding = new Padding(Ui.S(18), Ui.S(10), Ui.S(18), Ui.S(12)) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Paint += (o, e) => { using (var p = new Pen(Ui.Hairline)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
            var lblVersion = new Label { Text = "Version " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3), AutoSize = true, ForeColor = Ui.Muted, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
            var lnkGames = FooterLink("Which games to add", "https://github.com/belagrf/SpatialSwitch/blob/main/docs/known-games.md");
            var lnkLog = FooterLink("Open log", null);
            lnkLog.LinkClicked += (o, e) => OpenLog();
            footer.Controls.Add(lblVersion, 0, 0); footer.Controls.Add(lnkGames, 1, 0); footer.Controls.Add(lnkLog, 2, 0);

            // dock order: fill first, then bottom, then top
            Controls.Add(body); Controls.Add(footer); Controls.Add(band);

            // size the window to its content with the list showing six rows, then let the list take any extra height
            int width = Ui.S(600);
            band.Width = width;
            UpdateState();
            body.PerformLayout(); footer.PerformLayout();
            int bodyH = body.GetPreferredSize(new Size(width, 0)).Height;
            ClientSize = new Size(width, band.Height + bodyH + footer.GetPreferredSize(new Size(width, 0)).Height);
            body.AutoSize = false; body.Dock = DockStyle.Fill;
            body.RowStyles[listRow] = new RowStyle(SizeType.Percent, 100);
            MinimumSize = Size;
            UpdateEmpty();
            ResumeLayout(true);

            // ── tray ──
            var menu = new ContextMenuStrip { Font = Ui.Body, ShowCheckMargin = true, ShowImageMargin = false };
            miState = new ToolStripLabel("SpatialSwitch") { Font = Ui.Strong, ForeColor = Ui.Ink, Margin = new Padding(0, Ui.S(4), 0, Ui.S(4)) };
            miEnabled = new ToolStripMenuItem("Switch automatically") { Checked = s.WatchingEnabled, CheckOnClick = true };
            miEnabled.Click += (o, e) => SetWatching(miEnabled.Checked);
            miSetNow = new ToolStripMenuItem("Set spatial sound now");
            miSetNow.DropDownItems.Add(new ToolStripMenuItem("…") { Enabled = false });
            var miSettings = new ToolStripMenuItem("Settings…") { Font = Ui.Strong };
            miSettings.Click += (o, e) => ShowWindow();
            var miQuit = new ToolStripMenuItem("Quit SpatialSwitch");
            miQuit.Click += (o, e) => Quit();
            menu.Items.AddRange(new ToolStripItem[] { miState, new ToolStripSeparator(), miEnabled, miSetNow, new ToolStripSeparator(), miSettings, miQuit });
            menu.Opening += (o, e) => FillTrayMenu();
            tray = new NotifyIcon { Visible = true, Text = "SpatialSwitch", ContextMenuStrip = menu };
            tray.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
            SetTrayIcon(Color.Empty);

            timer = new System.Windows.Forms.Timer { Interval = Math.Max(500, s.PollMs) };
            timer.Tick += (o, e) => Poll();
            Endpoints.Watch();

            var showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, Program.Name + "_Show");
            ThreadPool.RegisterWaitForSingleObject(showEvt, (st, to) => { try { BeginInvoke(new Action(ShowWindow)); } catch { } }, null, -1, false);
            var quitEvt = new EventWaitHandle(false, EventResetMode.AutoReset, Program.Name + "_Quit");
            ThreadPool.RegisterWaitForSingleObject(quitEvt, (st, to) => { try { BeginInvoke(new Action(Quit)); } catch { } }, null, -1, true);

            KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Escape && !cboActive.DroppedDown && !cboRestore.DroppedDown && !cboDevice.DroppedDown) { Close(); e.Handled = true; }
            };

            Load += (o, e) =>
            {
                // Started by the Run key right after sign-in? Give the audio service and the profile a moment before the
                // first device query; otherwise the configured device may not be reported yet.
                int sinceSignIn = SecondsSinceSignIn();
                if (startHidden && sinceSignIn >= 0 && sinceSignIn < 180)
                {
                    Log.Write("started " + sinceSignIn + " s after boot/sign-in - waiting 15 s before the first device query");
                    Later(15000, InitAfterStartup);
                }
                else InitAfterStartup();
                ApplyAutostart();
                if (startHidden) { Hide(); ShowInTaskbar = false; TrimMemory(); }
            };
            FormClosing += (o, e) =>
            {
                // only the window's own close button hides to the tray; sign-out, shutdown and Task Manager really close -
                // cancelling those would make Windows list SpatialSwitch as "preventing shutdown"
                if (!reallyExit && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true; CommitFormats(); Hide(); ShowInTaskbar = false;
                    if (!s.TrayHintShown)
                    {
                        tray.ShowBalloonTip(4000, "SpatialSwitch keeps running", "It switches spatial sound from the notification area. Right-click the icon to quit.", ToolTipIcon.None);
                        s.TrayHintShown = true; s.Save();
                    }
                    TrimMemory(); return;
                }
                bool restore = overrideActive && s.RestoreOnExit && Svv.Available;
                if (e.CloseReason == CloseReason.WindowsShutDown)
                {
                    // Windows is only asking: another program may still cancel, and then we carry on (see WndProc). It waits only a
                    // few seconds per app and refuses new processes later on, so switch now, once, without reading back
                    if (restore && device != null) { Svv.SetSpatial(device, s.RestoreFormat); Log.Write("session end: sent restore format " + Formats.Label(s.RestoreFormat)); }
                    sessionEnding = true; overrideActive = false; held = null; owed = null;
                    return;
                }
                timer.Stop();
                if (restore) Log.Write("exit: restore format " + Formats.Label(s.RestoreFormat) + (Apply(s.RestoreFormat) ? " applied" : " NOT applied"));
            };
            FormClosed += (o, e) =>
            {
                timer.Stop(); Endpoints.Unwatch();
                Log.Write("closing (" + e.CloseReason + ")");
                tray.Visible = false;
                if (trayIconHandle != IntPtr.Zero) DestroyIcon(trayIconHandle);
            };
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int WM_ENDSESSION = 0x16;
            if (m.Msg != WM_ENDSESSION || m.WParam != IntPtr.Zero || !sessionEnding) return;
            sessionEnding = false;   // the next poll applies the active format again if a watched program still runs
            Log.Write("sign-out or shutdown was cancelled - carrying on");
        }

        static void AddRuleRow(TableLayoutPanel t, int row, string label, ComboBox combo, Control extra, int top)
        {
            // stretched to the row and centred, so the text lines up with the combo's text at any scaling
            var l = new Label { Text = label, AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, top, Ui.S(16), 0) };
            combo.Margin = new Padding(0, top, Ui.S(12), 0);
            t.Controls.Add(l, 0, row); t.Controls.Add(combo, 1, row);
            if (extra != null) { extra.Margin = new Padding(0, top, 0, 0); extra.Anchor = AnchorStyles.Left; t.Controls.Add(extra, 2, row); }
        }

        static LinkLabel FooterLink(string text, string url)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(Ui.S(16), 0, 0, 0), LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = Ui.Link, ActiveLinkColor = Ui.Link };
            if (url != null) l.LinkClicked += (o, e) => { try { Process.Start(url); } catch (Exception ex) { Log.Write("open link: " + ex.Message); } };
            return l;
        }

        void OpenLog()
        {
            try
            {
                if (File.Exists(Log.Path)) Process.Start("explorer.exe", "/select,\"" + Log.Path + "\"");
                else Process.Start("explorer.exe", "\"" + Settings.Dir + "\"");
            }
            catch (Exception ex) { Log.Write("open log: " + ex.Message); }
        }

        void Quit() { reallyExit = true; Close(); }

        int startupRetries;

        /// <summary>Runs an action once on the UI thread after a delay.</summary>
        void Later(int ms, Action action)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += (o, e) => { t.Stop(); t.Dispose(); action(); };
            t.Start();
        }

        /// <summary>Device/format discovery, first-start adoption, self-heal, then regular polling.</summary>
        void InitAfterStartup()
        {
            try { Init(); }
            catch (Exception ex) { Log.Write("start error: " + ex); timer.Start(); }
        }

        void Init()
        {
            PopulateDevices();
            if (startupRetries == 0) PopulateFormats();
            if (!Svv.Available)
            {
                Log.Write("SoundVolumeView.exe is missing next to SpatialSwitch.exe - switching disabled");
                UpdateState(); timer.Start(); return;
            }
            if (startupRetries == 0)
            {
                var v = Svv.FileVersion();
                if (v != null && v < Svv.MinVersion) Log.Write("WARNING: SoundVolumeView " + v + " is older than " + Svv.MinVersion + " - /SetSpatial may silently do nothing on Windows 11 25H2; run scripts\\get-soundvolumeview.cmd");
                else Log.Write("SoundVolumeView " + (v == null ? "(version unknown)" : v.ToString()));
            }
            // configured device not reported yet (audio service still coming up)? retry for up to a minute
            if (!string.IsNullOrEmpty(s.DeviceId) && device == null && startupRetries++ < 30)
            {
                Log.Write("device '" + s.DeviceId + "' not reported yet - retrying in 2 s"); Later(2000, InitAfterStartup); return;
            }
            RefreshStatus(false);
            StartChecks();
            Poll();
            timer.Start();
        }

        /// <summary>First-start adoption and self-heal. Runs once, as soon as the output is there.</summary>
        void StartChecks()
        {
            if (startChecksDone || device == null || current == null) return;
            startChecksDone = true;
            // first start: adopt whatever format is currently in use (Off included) as the restore format
            if (s.RestoreFormatUnset)
            {
                s.RestoreFormat = current; s.RestoreFormatUnset = false; cboRestore.Text = Formats.Label(current); s.Save();
                Log.Write("adopted current format as restore format: " + Formats.Label(current));
            }
            // self-heal: if we were not running when the last watched program exited (crash, kill, power loss), the device
            // is still on the "active" format - put the restore format back before regular polling starts. Only from the
            // active format: any other format was chosen by hand while we were not running and is left alone.
            if (s.WatchingEnabled && !Formats.Same(s.ActiveFormat, s.RestoreFormat) && !AnyWatchedRunning() && Formats.Same(current, s.ActiveFormat))
            {
                Log.Write("start: no watched program runs but the device is still on the active format " + Formats.Label(current) + " -> applying restore format " + Formats.Label(s.RestoreFormat));
                Apply(s.RestoreFormat); UpdateState();
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr h, IntPtr min, IntPtr max);
        /// <summary>Release startup/JIT pages while hidden so the tray footprint stays small.</summary>
        static void TrimMemory() { try { GC.Collect(); GC.WaitForPendingFinalizers(); SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1)); } catch { } }

        /// <summary>Seconds since the later of boot and this session's sign-in. Uptime alone is not enough: with Fast Startup
        /// (the default) "Shut down" resumes the kernel, so uptime counts from the last full restart, and a sign-out/sign-in
        /// keeps it running too. The session's oldest Explorer stands in for the sign-in time. -1 if neither is known.</summary>
        static int SecondsSinceSignIn()
        {
            int uptime = Environment.TickCount >= 0 ? Environment.TickCount / 1000 : -1;
            int shell = -1;
            try
            {
                int session = Process.GetCurrentProcess().SessionId;
                foreach (var p in Process.GetProcessesByName("explorer"))
                {
                    try { if (p.SessionId == session) shell = Math.Max(shell, (int)(DateTime.Now - p.StartTime).TotalSeconds); }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            if (uptime < 0) return shell;
            if (shell < 0) return uptime;
            return Math.Min(uptime, shell);
        }

        /// <summary>Shows the window, then refreshes devices (headphones may have been plugged in) and formats.</summary>
        void ShowWindow()
        {
            Show(); ShowInTaskbar = true; WindowState = FormWindowState.Normal; Activate(); Update();
            PopulateDevices(); PopulateFormats(); RefreshStatus(false);
        }

        /// <summary>Finds the saved output in a fresh device list (see DeviceFinder), sets device/current/substitute, and saves
        /// its new name or endpoint ID if one of them changed.</summary>
        AudioDevice Locate(List<AudioDevice> present)
        {
            listEmpty = present.Count == 0;
            var m = DeviceFinder.Find(present, s.DeviceItemId, s.DeviceId, s.DeviceSubstituteId, Endpoints.StateOf);
            string note = "";
            if (m.Device == null) note = "output '" + s.DeviceId + "' not found: " + m.Note;
            else if (m.Substitute)
            {
                note = "output '" + s.DeviceId + "' no longer exists -> using '" + m.Device.Id + "' instead (" + m.Note + ")";
                if (s.DeviceSubstituteId != m.Device.ItemId) { s.DeviceSubstituteId = m.Device.ItemId; s.Save(); }
            }
            else
            {
                if (deviceNote.Length > 0) Log.Write("output '" + m.Device.Id + "' is available");
                bool newId = m.Device.ItemId.Length > 0 && !string.Equals(m.Device.ItemId, s.DeviceItemId, StringComparison.OrdinalIgnoreCase);
                bool newName = m.Device.Id.Length > 0 && m.Device.Id != s.DeviceId;
                if (newName) Log.Write("output '" + s.DeviceId + "' is now called '" + m.Device.Id + "'");
                if (newId) Log.Write("output '" + m.Device.Id + "' " + (s.DeviceItemId.Length == 0 ? "has" : "was re-created, now has") + " endpoint ID " + m.Device.ItemId);
                if (newId || newName || s.DeviceSubstituteId.Length > 0)
                {
                    if (newId) s.DeviceItemId = m.Device.ItemId;
                    if (newName) s.DeviceId = m.Device.Id;
                    s.DeviceSubstituteId = ""; s.Save();
                }
            }
            if (note != deviceNote) { if (note.Length > 0) Log.Write(note); deviceNote = note; }
            device = m.Device; substitute = m.Substitute;
            deviceQueried = true;
            current = device == null ? null : Formats.FromGuid(device.SpatialGuid);
            return device;
        }

        /// <summary>Format currently set on the configured device, as a name or GUID; null if unavailable.</summary>
        string CurrentFormat()
        {
            if (!Svv.Available || string.IsNullOrEmpty(s.DeviceId)) return null;
            Locate(Svv.RenderDevices());
            return current;
        }

        /// <summary>Switches the device and verifies by reading it back (SoundVolumeView reports success even for
        /// formats that are not installed). Learns GUID→name on success. Returns true if the device now reports the requested format.</summary>
        bool Apply(string format)
        {
            if (!Svv.Available || string.IsNullOrEmpty(s.DeviceId)) return false;
            owed = null;
            var target = Locate(Svv.RenderDevices());
            if (target == null)
            {
                lastApplyFailed = lastApplyMissing = true; monoBlocked = false; lastRequested = format ?? "";
                Log.Write("WARNING: '" + Formats.Label(format) + "' not applied - output device not found");
                return false;
            }
            string before = target.SpatialGuid;
            lastBefore = before; lastApplyMissing = false;
            bool sent = Svv.SetSpatial(target, format);
            device = Svv.RenderDevices().FirstOrDefault(d => d.Target == target.Target);
            string after = device == null ? null : device.SpatialGuid;
            bool ok, unnamed = false;
            if (!sent || after == null) ok = false;
            else if (string.IsNullOrEmpty(format)) ok = after == "";
            else if (after == "") ok = false;
            else if (Formats.Same(after, format)) ok = true;
            // some other format we know: a failure, unless only a part of its name was typed (SoundVolumeView accepts that)
            else if (Formats.IsKnownGuid(after)) ok = Formats.FromGuid(after).IndexOf(format, StringComparison.OrdinalIgnoreCase) >= 0;
            // a GUID without a name, requested by a name without a GUID: nothing contradicts it, so assume they belong together
            else ok = unnamed = !format.StartsWith("{") && !Formats.IsKnownName(format);
            // ... and remember the pair only if the switch visibly did something
            if (unnamed && after != before)
            {
                Formats.Learn(after, format);
                s.LearnedFormats.RemoveAll(x => string.Equals(x.Guid, after, StringComparison.OrdinalIgnoreCase));
                s.LearnedFormats.Add(new FormatGuid { Guid = after, Name = format }); s.Save();
            }
            deviceQueried = true;
            current = after == null ? null : Formats.FromGuid(after);
            lastApplyFailed = !ok; lastRequested = format ?? "";
            monoBlocked = !ok && after == "" && MonoAudio.On;
            if (!ok) Log.Write("WARNING: '" + Formats.Label(format) + "' did not take effect — device still reports " + (current == null ? "nothing (device not found)" : Formats.Label(current))
                + (monoBlocked ? ". Windows' mono audio is on, which blocks every spatial format: turn it off in Settings > Accessibility > Audio" : ". Is that format installed and valid for this device?"));
            return ok;
        }

        void AddWatched(string exeName)
        {
            if (string.IsNullOrEmpty(exeName)) return;
            if (!s.WatchedProcesses.Any(w => string.Equals(w, exeName, StringComparison.OrdinalIgnoreCase)))
            {
                s.WatchedProcesses.Add(exeName); lstApps.Items.Add(exeName); s.Save();
                Log.Write("watching " + exeName);
            }
            lstApps.ClearSelected(); lstApps.SelectedItem = s.WatchedProcesses.First(w => string.Equals(w, exeName, StringComparison.OrdinalIgnoreCase));
            UpdateEmpty(); Poll(); UpdateState();
        }

        void RemoveSelected()
        {
            var sel = lstApps.SelectedItems.Cast<string>().ToList();
            if (sel.Count == 0) return;
            foreach (var w in sel) { s.WatchedProcesses.Remove(w); lstApps.Items.Remove(w); }
            s.Save(); Log.Write("no longer watching " + string.Join(", ", sel));
            UpdateEmpty(); Poll(); UpdateState();
        }

        /// <summary>The list and its empty-state hint share one cell; exactly one of them is visible.</summary>
        void UpdateEmpty()
        {
            bool empty = lstApps.Items.Count == 0;
            lblEmpty.Visible = empty; lstApps.Visible = !empty;
            btnRemove.Enabled = lstApps.SelectedItems.Count > 0;
        }

        void DrawProgram(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= lstApps.Items.Count) return;
            string name = (string)lstApps.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0, focused = lstApps.Focused;
            Color bg = !selected ? lstApps.BackColor : focused ? SystemColors.Highlight : SystemColors.Control;
            Color fg = !selected ? Ui.Ink : focused ? SystemColors.HighlightText : SystemColors.ControlText;
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            var box = new Rectangle(e.Bounds.X + Ui.S(8), e.Bounds.Y, e.Bounds.Width - Ui.S(16), e.Bounds.Height);
            const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            bool isRunning = running.Contains(name);
            int tagW = isRunning ? TextRenderer.MeasureText("running", Ui.Body).Width + Ui.S(8) : 0;
            TextRenderer.DrawText(e.Graphics, name, Ui.Body, new Rectangle(box.X, box.Y, box.Width - tagW, box.Height), fg, f | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (isRunning) TextRenderer.DrawText(e.Graphics, "running", Ui.Body, box, selected && focused ? fg : Ui.Running, f | TextFormatFlags.Right);
            if ((e.State & DrawItemState.Focus) != 0 && focused) e.DrawFocusRectangle();
        }

        void PopulateDevices() { PopulateDevices(Svv.Available ? Svv.RenderDevices() : new List<AudioDevice>()); }

        void PopulateDevices(List<AudioDevice> present)
        {
            if (Svv.Available && string.IsNullOrEmpty(s.DeviceId))
            {
                var first = present.FirstOrDefault(d => d.IsDefault) ?? present.FirstOrDefault();
                if (first != null) { s.DeviceId = first.Id; s.DeviceItemId = first.ItemId; s.Save(); }
            }
            if (Svv.Available && !string.IsNullOrEmpty(s.DeviceId)) Locate(present);
            populating = true;
            try
            {
                cboDevice.Items.Clear();
                foreach (var d in present) cboDevice.Items.Add(d);
                cboDevice.SelectedItem = device;
            }
            finally { populating = false; }
        }

        /// <summary>Outputs appeared, disappeared or were renamed: find ours again and catch up on a switch that was missed.</summary>
        void DevicesChanged()
        {
            var present = Svv.RenderDevices();
            if (Visible && !cboDevice.DroppedDown) PopulateDevices(present); else Locate(present);
            if (device != null)
            {
                StartChecks();
                if (owed != null && s.WatchingEnabled)
                {
                    string format = owed;
                    Log.Write("output is back -> applying " + Formats.Label(format));
                    Apply(format);
                    if (device == null) owed = format;
                    if (overrideActive) Hold();
                }
                else if (overrideActive && s.WatchingEnabled && held != null && held.Target != device.Target)
                {
                    Log.Write("output changed during override: '" + held.Id + "' -> '" + device.Id + "'");
                    var old = present.FirstOrDefault(d => d.Target == held.Target);
                    if (old != null) Svv.SetSpatial(old, heldBefore);
                    Apply(s.ActiveFormat); Hold();
                }
                else if (lastApplyMissing) lastApplyFailed = false;
            }
            UpdateState();
        }

        /// <summary>Fills both format lists with Off + the formats installed on this machine (keeps the typed text).</summary>
        void PopulateFormats()
        {
            installedFormats = Formats.Installed();
            populating = true;
            try
            {
                foreach (var cbo in new[] { cboActive, cboRestore })
                {
                    string keep = cbo.Text;
                    cbo.Items.Clear(); cbo.Items.Add(Formats.OffLabel);
                    foreach (var f in installedFormats) cbo.Items.Add(f);
                    cbo.Text = keep;
                }
            }
            finally { populating = false; }
            string list = string.Join(", ", installedFormats);
            if (list != lastFormatList) { Log.Write("installed spatial formats: " + list); lastFormatList = list; }
        }
        string lastFormatList;

        /// <summary>Saves the two formats as soon as one is picked or typed. If the one that applies right now changed, it
        /// is applied at once, so the band at the top always describes what you hear.</summary>
        void CommitFormats()
        {
            if (populating) return;
            string act = Formats.FromLabel(cboActive.Text), res = Formats.FromLabel(cboRestore.Text);
            bool actChanged = !string.Equals(act, s.ActiveFormat, StringComparison.Ordinal);
            bool resChanged = !string.Equals(res, s.RestoreFormat, StringComparison.Ordinal);
            if (!actChanged && !resChanged) return;
            s.ActiveFormat = act; s.RestoreFormat = res;
            if (resChanged) s.RestoreFormatUnset = false;   // otherwise a pending first-start adoption stays pending
            s.Save();
            Log.Write("formats set: while running " + Formats.Label(act) + ", otherwise " + Formats.Label(res));
            if (s.WatchingEnabled && Svv.Available && !string.IsNullOrEmpty(s.DeviceId))
            {
                if (overrideActive && actChanged) Apply(act);
                else if (!overrideActive && resChanged) Apply(res);
            }
            UpdateState();
        }

        void CommitDevice()
        {
            if (populating) return;
            var d = cboDevice.SelectedItem as AudioDevice;
            if (d == null || (d.Id == s.DeviceId && d.ItemId == s.DeviceItemId)) return;
            var old = device;
            s.DeviceId = d.Id; s.DeviceItemId = d.ItemId; s.DeviceSubstituteId = ""; s.Save();
            Log.Write("device set: " + d.Id);
            lastApplyFailed = monoBlocked = false; owed = null;
            // device changed while a watched program runs: hand the override over instead of stranding the old device on it
            if (overrideActive && Svv.Available && (old == null || old.Target != d.Target))
            {
                Log.Write("device changed during override -> restoring '" + (old == null ? "(none)" : old.Id) + "', applying active format to '" + d.Id + "'");
                if (old != null) Svv.SetSpatial(old, s.RestoreFormat);
                Apply(s.ActiveFormat); Hold();
            }
            RefreshStatus(true);
        }

        void SetWatching(bool on)
        {
            if (chkEnabled.Checked != on) chkEnabled.Checked = on;
            if (miEnabled != null && miEnabled.Checked != on) miEnabled.Checked = on;
            if (s.WatchingEnabled == on) return;
            s.WatchingEnabled = on; s.Save();
            Log.Write(on ? "automatic switching on" : "automatic switching paused");
            if (on) Poll();
            UpdateState();
        }

        void ApplyAutostart()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    string cmd = "\"" + Application.ExecutablePath + "\" --tray";
                    if (!string.IsNullOrEmpty(Settings.DirOverride))
                    {
                        // a trailing backslash would escape the closing quote ("C:\x\" -> C:\x")
                        string dirArg = Settings.DirOverride.EndsWith("\\") ? Settings.DirOverride + "." : Settings.DirOverride;
                        cmd += " --settings \"" + dirArg + "\"";
                    }
                    if (s.StartWithWindows) k.SetValue(Program.Name, cmd);
                    else k.DeleteValue(Program.Name, false);
                }
            }
            catch (Exception ex) { Log.Write("autostart: " + ex.Message); }
        }

        static string StripExe(string w) { return w.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? w.Substring(0, w.Length - 4) : w; }

        /// <summary>Watched entries whose process is running right now.</summary>
        List<string> RunningWatched()
        {
            var result = new List<string>();
            if (s.WatchedProcesses.Count == 0) return result;
            var names = ProcessList.Names();
            foreach (var w in s.WatchedProcesses) if (names.Contains(StripExe(w))) result.Add(w);
            return result;
        }

        bool AnyWatchedRunning() { return RunningWatched().Count > 0; }

        void Poll()
        {
            try { PollCore(); }
            catch (Exception ex) { Log.Write("poll error: " + ex.Message); }
        }

        void PollCore()
        {
            if (sessionEnding) return;
            var now = RunningWatched();
            if (!now.SequenceEqual(running)) { running = now; lstApps.Invalidate(); UpdateState(); }
            if (!Svv.Available || string.IsNullOrEmpty(s.DeviceId)) return;
            bool look = Endpoints.TakeChange(1500);
            if (look || (device != null && owed == null)) lookDelay = FirstLook;
            // Windows tells us about changes, but not when a query failed: with a switch outstanding, or nothing known about the
            // output, look again by ourselves - soon at first, then less and less often
            else if ((owed != null || listEmpty || !Endpoints.Watching) && unchecked(Environment.TickCount - lastLook) > lookDelay) { look = true; lookDelay = Math.Min(lookDelay * 2, MaxLook); }
            if (look) { lastLook = Environment.TickCount; DevicesChanged(); }
            if (monoBlocked && !MonoAudio.On)
            {
                Log.Write("mono audio was switched off -> applying " + Formats.Label(lastRequested) + " again");
                Apply(lastRequested); UpdateState();
            }
            if (!s.WatchingEnabled) return;
            bool any = running.Count > 0;
            if (any && !overrideActive)
            {
                Log.Write("watched program detected (" + string.Join(", ", running) + ") -> applying active format " + Formats.Label(s.ActiveFormat));
                held = null;
                Apply(s.ActiveFormat);
                if (device == null) Owe(s.ActiveFormat);
                overrideActive = true;      // edge-triggered: one attempt per transition, never a retry storm
                Hold();
                UpdateState();
            }
            else if (!any && overrideActive)
            {
                Log.Write("watched programs gone -> applying restore format " + Formats.Label(s.RestoreFormat));
                Apply(s.RestoreFormat);
                if (device == null && held != null) Owe(s.RestoreFormat);
                overrideActive = false; held = null;
                UpdateState();
            }
        }

        /// <summary>The output could not be reached: apply this format as soon as it can.</summary>
        void Owe(string format) { owed = format; lastLook = Environment.TickCount; lookDelay = FirstLook; }

        /// <summary>Remembers which output the override is on (the first one counts for the format it had before).</summary>
        void Hold()
        {
            if (device == null || (held != null && held.Target == device.Target)) return;
            held = device; heldBefore = lastBefore;
        }

        void RefreshStatus(bool queryDevice)
        {
            if (queryDevice) CurrentFormat();
            running = RunningWatched();
            lstApps.Invalidate();
            UpdateState();
        }

        string DeviceLabel()
        {
            if (device == null) return AudioDevice.LabelOf(s.DeviceId);
            return device.Label + (substitute ? ", in place of " + AudioDevice.LabelOf(s.DeviceId) : "");
        }

        /// <summary>Recomputes the state band, the tray tooltip and the tray dot from what we know right now.</summary>
        void UpdateState()
        {
            string fmt = current == null ? null : Formats.Label(current);
            string title, detail; Mood mood; bool hollow = false;
            Mood byFormat = string.IsNullOrEmpty(current) ? Mood.Stereo : Mood.Spatial;
            if (!Svv.Available)
            {
                mood = Mood.Problem; title = "Can't switch spatial sound";
                detail = "SoundVolumeView.exe is missing next to SpatialSwitch.exe. Reinstall SpatialSwitch to put it back.";
            }
            else if (string.IsNullOrEmpty(s.DeviceId) || (deviceQueried && current == null))
            {
                mood = Mood.Problem; title = "Output device not found";
                detail = "Connect it, or choose another output device below.";
            }
            else if (current == null) { mood = Mood.Stereo; title = "Checking the output device…"; detail = ""; }
            else if (lastApplyFailed)
            {
                mood = Mood.Problem; title = fmt;
                detail = monoBlocked
                    ? "Couldn't switch to " + Formats.Label(lastRequested) + " because Mono audio is on in Windows. Turn it off in Settings > Accessibility > Audio."
                    : "Couldn't switch to " + Formats.Label(lastRequested) + ". It may not be available for this device; the log has details.";
            }
            else if (!s.WatchingEnabled)
            {
                mood = byFormat; hollow = true; title = fmt;
                detail = "Automatic switching is paused.";
            }
            else if (overrideActive)
            {
                mood = Mood.Holding; title = fmt;
                detail = (running.Count > 0 ? StripExe(running[0]) + " is running." : "A program from your list is running.")
                    + " Switches back to " + Formats.Label(s.RestoreFormat) + " when it closes.";
            }
            else if (s.WatchedProcesses.Count == 0) { mood = byFormat; title = fmt; detail = "Add a game below to switch automatically."; }
            else if (Formats.Same(s.ActiveFormat, s.RestoreFormat)) { mood = byFormat; title = fmt; detail = "Both formats below are the same, so nothing changes."; }
            else { mood = byFormat; title = fmt; detail = "Switches to " + Formats.Label(s.ActiveFormat) + " while a program below runs."; }

            band.SetState(title, Svv.Available ? DeviceLabel() : "", detail, mood, hollow);
            if (tray != null)
            {
                string t = "SpatialSwitch: " + (fmt ?? title);
                tray.Text = t.Length > 63 ? t.Substring(0, 62) + "…" : t;
                SetTrayIcon(mood == Mood.Holding || mood == Mood.Problem ? StateBand.Dot(mood) : Color.Empty);
            }
        }

        /// <summary>Tray icon at the system's small-icon size, with a dot in the state colour while a program holds the
        /// format (amber) or something needs attention (red).</summary>
        void SetTrayIcon(Color dot)
        {
            var size = SystemInformation.SmallIconSize;
            string key = dot.ToArgb() + "@" + size.Width;
            if (key == trayIconKey) return;
            trayIconKey = key;
            Icon next; IntPtr handle = IntPtr.Zero;
            if (dot.IsEmpty) next = Ui.AppIcon(size);
            else
            {
                using (var bmp = new Bitmap(size.Width, size.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                    using (var baseIcon = Ui.AppIcon(size))
                    {
                        g.DrawIcon(baseIcon, new Rectangle(Point.Empty, size));
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        int d = Math.Max(6, size.Width * 7 / 16);
                        var r = new RectangleF(size.Width - d - 0.5f, size.Height - d - 0.5f, d, d);
                        using (var b = new SolidBrush(dot)) g.FillEllipse(b, r);
                        using (var p = new Pen(Color.White, Math.Max(1f, size.Width / 16f))) g.DrawEllipse(p, r);
                    }
                    handle = bmp.GetHicon();
                }
                next = Icon.FromHandle(handle);
            }
            var oldIcon = trayIcon; var oldHandle = trayIconHandle;
            tray.Icon = next; trayIcon = next; trayIconHandle = handle;
            if (oldIcon != null) oldIcon.Dispose();
            if (oldHandle != IntPtr.Zero) DestroyIcon(oldHandle);
        }

        void FillTrayMenu()
        {
            CurrentFormat();          // the format may have been changed in Windows settings since our last look
            UpdateState();
            miState.Text = current == null ? (Svv.Available ? "Output device not found" : "Can't switch spatial sound") : Formats.Label(current);
            miSetNow.DropDownItems.Clear();
            var formats = new List<string> { Formats.Off };
            formats.AddRange(installedFormats ?? Formats.Installed());
            foreach (var f in formats)
            {
                var format = f;
                var item = new ToolStripMenuItem(Formats.Label(f)) { Checked = current != null && Formats.Same(current, f), Enabled = Svv.Available && !string.IsNullOrEmpty(s.DeviceId) };
                item.Click += (o, e) => { Log.Write("tray: set " + Formats.Label(format)); Apply(format); UpdateState(); };
                miSetNow.DropDownItems.Add(item);
            }
        }
    }

    public static class Program
    {
        /// <summary>Prefix of the mutex and events (the installer knows them) and name of the Run entry; tests must not meet the real app.</summary>
#if TEST
        public const string Name = "SpatialSwitchTest";
#else
        public const string Name = "SpatialSwitch";
#endif

        /// <summary>Breadcrumb in %TEMP% written before anything else, so a start that never reaches the log is still visible.</summary>
        public static void Breadcrumb(string what)
        {
            try { string p = Path.Combine(Path.GetTempPath(), "spatialswitch-start.txt"); Log.Trim(p, 64 * 1024); File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  pid " + Process.GetCurrentProcess().Id + "  " + what + Environment.NewLine); } catch { }
        }

        [STAThread]   // keep directly on Main: WinForms dialogs and COM need the UI thread to be STA
        static void Main(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i].Equals("--settings", StringComparison.OrdinalIgnoreCase))
                {
                    // absolute, so the autostart entry and a later working directory resolve to the same folder
                    try { Settings.DirOverride = Path.GetFullPath(args[i + 1]); } catch { Settings.DirOverride = args[i + 1]; }
                }
            Breadcrumb("main: args='" + string.Join(" ", args) + "' dir=" + Settings.Dir + " settingsFile=" + (File.Exists(Settings.FilePath) ? "found" : "MISSING") + " cwd=" + Environment.CurrentDirectory);
            bool quit = args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase));
            bool created;
            using (var mx = new Mutex(true, Name + "_SingleInstance", out created))
            {
                Breadcrumb("single-instance mutex created=" + created);
                if (quit)
                {
                    // used by the installer and uninstaller: ask the running instance to quit (it restores the format) and
                    // wait until it has released the mutex, so its files can be replaced
                    if (created) return;
                    // the event appears a moment after the mutex when the other instance is only just starting
                    for (int i = 0; ; i++)
                    {
                        try { EventWaitHandle.OpenExisting(Name + "_Quit").Set(); break; }
                        catch { if (i == 20) return; Thread.Sleep(250); }
                    }
                    try { mx.WaitOne(15000); } catch (AbandonedMutexException) { }
                    return;
                }
                if (!created)
                {
                    // second launch (e.g. a shortcut) just asks the running instance to show its window
                    try { EventWaitHandle.OpenExisting(Name + "_Show").Set(); } catch { }
                    return;
                }
                // a tray app has nobody in front of it: log what went wrong and keep watching instead of showing an error box
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (o, e) => Log.Write("ERROR: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Write("CRASH: " + e.ExceptionObject);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Log.Write("start v" + Assembly.GetExecutingAssembly().GetName().Version + " " + string.Join(" ", args));
                Log.Write("settings dir: " + Settings.Dir + (Settings.DirUnresolved ? "  (WARNING: settings folder could not be resolved - using the folder next to the executable)" : ""));
                Application.Run(new MainForm(args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase))));
                Log.Write("stop");
            }
        }
    }
}

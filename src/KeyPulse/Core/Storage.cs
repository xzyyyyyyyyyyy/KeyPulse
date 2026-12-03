using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace KeyPulse.Core
{
    [DataContract]
    public sealed class RowDto
    {
        [DataMember] public bool Enabled;
        [DataMember] public int Kind;
        [DataMember] public int Vk;
        [DataMember] public int Scan;
        [DataMember] public bool Ext;
        [DataMember] public int ModsIndex;
        [DataMember] public int ActionIndex;
        [DataMember] public int Button;
        [DataMember] public int PosIndex;
        [DataMember] public int X;
        [DataMember] public int Y;
        [DataMember] public bool Relative;
        [DataMember] public bool HasPoint;
        [DataMember] public int MinMs;
        [DataMember] public int MaxMs;

        public RowDto() { Defaults(); }

        [OnDeserializing] void OnDeserializing(StreamingContext c) => Defaults();

        void Defaults()
        {
            Enabled = true;
            MinMs = 1000;
            MaxMs = 1000;
        }
    }

    [DataContract]
    public sealed class ProfileDto
    {
        [DataMember] public int Version;
        [DataMember] public List<RowDto> Rows;
        [DataMember] public string TargetTitle;
        [DataMember] public string TargetProcess;
        [DataMember] public string TargetClass;
        [DataMember] public int SendMode;
        [DataMember] public bool OnlyWhenActive;
        [DataMember] public int RunMode;
        [DataMember] public bool Infinite;
        [DataMember] public int LoopCount;
        [DataMember] public int LoopMin;
        [DataMember] public int LoopMax;
        [DataMember] public int Speed;
        [DataMember] public int HoldMin;
        [DataMember] public int HoldMax;
        [DataMember] public bool Human;
        [DataMember] public int StartDelay;
        [DataMember] public int StopAfter;

        public ProfileDto() { Defaults(); }

        public const int CurrentVersion = 2;

        [OnDeserializing] void OnDeserializing(StreamingContext c) => Defaults();

        [OnDeserialized]
        void OnDeserialized(StreamingContext c)
        {
            // v2: parallel mode and the human-like rhythm became the defaults.
            if (Version < 2)
            {
                RunMode = 2;
                Human = true;
            }
            Version = CurrentVersion;
        }

        void Defaults()
        {
            Version = CurrentVersion;
            Rows = new List<RowDto>();
            RunMode = 2;
            Human = true;
            OnlyWhenActive = true;
            Infinite = true;
            LoopCount = 10;
            Speed = 100;
            HoldMin = 30;
            HoldMax = 70;
        }
    }

    [DataContract]
    public sealed class SettingsDto
    {
        [DataMember] public string Profile;
        [DataMember] public int StartVk;
        [DataMember] public int StartMods;
        [DataMember] public int RecordVk;
        [DataMember] public int RecordMods;
        [DataMember] public bool Sound;
        [DataMember] public bool Topmost;
        [DataMember] public bool LogOpen;
        [DataMember] public bool HasBounds;
        [DataMember] public double Left;
        [DataMember] public double Top;
        [DataMember] public double Width;
        [DataMember] public double Height;
        [DataMember] public bool Maximized;

        public SettingsDto() { Defaults(); }

        [OnDeserializing] void OnDeserializing(StreamingContext c) => Defaults();

        void Defaults()
        {
            StartVk = 0x78;   // F9
            RecordVk = 0x77;  // F8
            Sound = true;
            LogOpen = true;
        }
    }

    internal static class Storage
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KeyPulse");
        public static readonly string ProfilesDir = Path.Combine(Dir, "profiles");
        public static readonly string SettingsPath = Path.Combine(Dir, "settings.json");

        public static T Read<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = File.OpenRead(path))
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(fs);
            }
            catch { return null; }
        }

        public static void Write<T>(string path, T obj)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(fs, Encoding.UTF8, false, true, "  "))
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(writer, obj);
                writer.Flush();
            }
            File.Copy(tmp, path, true);
            File.Delete(tmp);
        }

        public static string ToJson<T>(T obj)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(ms, obj);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static T FromJson<T>(string json) where T : class
        {
            try
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(ms);
            }
            catch { return null; }
        }

        public static string Sanitize(string name)
        {
            if (name == null) return "";
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (char c in name.Trim())
                if (!bad.Contains(c)) sb.Append(c);
            return sb.ToString().Trim().TrimEnd('.');
        }

        public static string ProfilePath(string name) => Path.Combine(ProfilesDir, Sanitize(name) + ".json");

        public static List<string> ListProfiles()
        {
            try
            {
                if (!Directory.Exists(ProfilesDir)) return new List<string>();
                return Directory.GetFiles(ProfilesDir, "*.json")
                    .Select(Path.GetFileNameWithoutExtension)
                    .OrderBy(n => n, StringComparer.CurrentCulture)
                    .ToList();
            }
            catch { return new List<string>(); }
        }
    }
}

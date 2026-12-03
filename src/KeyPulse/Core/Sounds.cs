using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Text;

namespace KeyPulse.Core
{
    /// <summary>Tiny synthesized blips so you can tell start/stop apart while in a full-screen game.</summary>
    internal static class Sounds
    {
        static SoundPlayer start, stop, record;

        public static void Init()
        {
            try
            {
                start = Make(new[] { 660, 0, 990 }, new[] { 60, 20, 90 });
                stop = Make(new[] { 760, 0, 470 }, new[] { 60, 20, 110 });
                record = Make(new[] { 880 }, new[] { 70 });
            }
            catch { }
        }

        public static void Start() => Play(start);
        public static void Stop() => Play(stop);
        public static void Record() => Play(record);

        static void Play(SoundPlayer p)
        {
            try { p?.Play(); } catch { }
        }

        static SoundPlayer Make(int[] freqs, int[] durations)
        {
            const int rate = 44100;
            var samples = new List<short>();
            for (int s = 0; s < freqs.Length; s++)
            {
                int n = rate * durations[s] / 1000;
                for (int i = 0; i < n; i++)
                {
                    double env = Math.Min(1.0, Math.Min(i / (rate * 0.004), (n - i) / (rate * 0.018)));
                    double v = freqs[s] == 0 ? 0 : Math.Sin(2 * Math.PI * freqs[s] * i / rate) * env * 0.26;
                    samples.Add((short)(v * short.MaxValue));
                }
            }

            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            int dataLen = samples.Count * 2;
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + dataLen);
            w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes("fmt "));
            w.Write(16);
            w.Write((short)1);       // PCM
            w.Write((short)1);       // mono
            w.Write(rate);
            w.Write(rate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(dataLen);
            foreach (var v in samples) w.Write(v);
            w.Flush();
            stream.Position = 0;

            var player = new SoundPlayer(stream);
            player.Load();
            return player;
        }
    }
}

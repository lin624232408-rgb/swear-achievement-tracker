using System;
using System.IO;
using System.Media;
using System.Text;
using System.Threading;

namespace SwearTracker.Helper
{
    public static class SoundSynthesizer
    {
        private static readonly object CacheLock = new object();
        private static byte[] _cachedUnlockWav;

        public static byte[] BuildUnlockChimeWav()
        {
            lock (CacheLock)
            {
                if (_cachedUnlockWav != null)
                {
                    return _cachedUnlockWav;
                }

                const int sampleRate = 44100;
                const double durationSec = 0.78;
                int totalSamples = (int)(sampleRate * durationSec);
                double[] mix = new double[totalSamples];

                // Steam-inspired crisp 4-note ascending bell chime (C5 -> E5 -> G5 -> C6)
                double[] freqs = new double[] { 523.25, 659.25, 783.99, 1046.50 };
                double[] starts = new double[] { 0.00, 0.085, 0.17, 0.255 };
                double[] decays = new double[] { 5.5, 5.2, 4.8, 3.4 };
                double[] gains = new double[] { 0.24, 0.24, 0.25, 0.30 };

                for (int n = 0; n < freqs.Length; n++)
                {
                    double startSec = starts[n];
                    int startIdx = (int)(startSec * sampleRate);
                    double f = freqs[n];
                    double decay = decays[n];
                    double gain = gains[n];

                    for (int i = startIdx; i < totalSamples; i++)
                    {
                        double t = (i - startIdx) / (double)sampleRate;
                        double attack = t < 0.008 ? (t / 0.008) : 1.0;
                        double env = attack * Math.Exp(-decay * t);
                        double wave = Math.Sin(2.0 * Math.PI * f * t)
                            + 0.32 * Math.Sin(2.0 * Math.PI * (f * 2.0) * t)
                            + 0.10 * Math.Sin(2.0 * Math.PI * (f * 3.0) * t);
                        mix[i] += wave * env * gain;
                    }
                }

                // Soft normalize to ~0.35 peak
                double maxAbs = 0.0001;
                for (int i = 0; i < totalSamples; i++)
                {
                    double a = Math.Abs(mix[i]);
                    if (a > maxAbs) maxAbs = a;
                }
                double scale = 0.35 / maxAbs;

                int dataBytes = totalSamples * 2;
                using (MemoryStream ms = new MemoryStream(44 + dataBytes))
                using (BinaryWriter bw = new BinaryWriter(ms, Encoding.ASCII))
                {
                    bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                    bw.Write(36 + dataBytes);
                    bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                    bw.Write(Encoding.ASCII.GetBytes("fmt "));
                    bw.Write(16);              // PCM chunk size
                    bw.Write((short)1);        // AudioFormat = PCM
                    bw.Write((short)1);        // NumChannels = 1 (Mono)
                    bw.Write(sampleRate);      // SampleRate
                    bw.Write(sampleRate * 2);  // ByteRate
                    bw.Write((short)2);        // BlockAlign
                    bw.Write((short)16);       // BitsPerSample
                    bw.Write(Encoding.ASCII.GetBytes("data"));
                    bw.Write(dataBytes);

                    for (int i = 0; i < totalSamples; i++)
                    {
                        double sample = mix[i] * scale;
                        if (sample > 1.0) sample = 1.0;
                        if (sample < -1.0) sample = -1.0;
                        short pcm = (short)(sample * 32767.0);
                        bw.Write(pcm);
                    }

                    bw.Flush();
                    _cachedUnlockWav = ms.ToArray();
                }

                return _cachedUnlockWav;
            }
        }

        public static void PlayUnlockChimeAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    byte[] wav = BuildUnlockChimeWav();
                    using (MemoryStream ms = new MemoryStream(wav, false))
                    using (SoundPlayer player = new SoundPlayer(ms))
                    {
                        player.PlaySync();
                    }
                }
                catch
                {
                }
            });
        }
    }
}

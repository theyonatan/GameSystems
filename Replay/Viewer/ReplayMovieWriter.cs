using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Debug = UnityEngine.Debug;

namespace GameSystems.Replay
{
    // FFmpeg receives uncompressed frames over stdin. Only compressed video and the audio mix touch disk.
    internal sealed class ReplayMovieWriter : IDisposable
    {
        public const int Fps = 30;
        public static string OutputDirectory => Path.Combine(ReplayStorage.DirectoryPath, "Exports");
        public string OutputPath { get; private set; }

        readonly string work, executable;
        readonly int channels, sampleRate;
        readonly double duration;
        readonly byte[][] pixels = new byte[2][];
        int bufferIndex;
        Process encoder, muxer;
        Stream input;
        FileStream audio;
        Task writing = Task.CompletedTask;
        readonly object errorLock = new();
        string error;
        bool sealedInput;
        static string testedEncoder, testedOptions;

        public ReplayMovieWriter(string takePath, int width, int height, double duration,
            int channels, int sampleRate, bool nvidia, string streamingAssets)
        {
            this.duration = duration;
            this.channels = channels;
            this.sampleRate = sampleRate;
            string id = Guid.NewGuid().ToString("N");
            string label = Path.GetFileNameWithoutExtension(takePath);
            OutputPath = Path.Combine(OutputDirectory, label + "_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_" + id.Substring(0, 6) + ".mp4");
            work = Path.Combine(OutputDirectory, ".compose-" + id);
            Directory.CreateDirectory(work);
            string name = Path.DirectorySeparatorChar == '\\' ? "ffmpeg.exe" : "ffmpeg";
            string bundled = Path.Combine(streamingAssets, "FFmpeg", name);
            executable = File.Exists(bundled) ? bundled : name;
            try
            {
                string size = width + "x" + height;
                string options = EncoderOptions(nvidia, size);
                encoder = Launch($"-f rawvideo -pix_fmt rgba -video_size {size} -framerate {Fps} -i pipe:0 " +
                    $"-an -vf vflip,scale=out_color_matrix=bt709 -pix_fmt yuv420p {options} -bf 0 " +
                    "-colorspace bt709 -color_primaries bt709 -color_trc bt709 video.mp4", true);
                input = encoder.StandardInput.BaseStream;
                audio = new FileStream(Path.Combine(work, "audio.f32"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                pixels[0] = new byte[checked(width * height * 4)];
                pixels[1] = new byte[pixels[0].Length];
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Dispose();
                throw new IOException("FFmpeg could not start. Install it on PATH or place it in StreamingAssets/FFmpeg.", ex);
            }
            catch { Dispose(); throw; }
        }

        string EncoderOptions(bool nvidia, string size)
        {
            const string software = "-c:v libx264 -preset ultrafast -crf 18";
            if (!nvidia) return software;
            if (testedEncoder == executable + size) return testedOptions;
            const string hardware = "-c:v h264_nvenc -preset p3 -rc vbr -cq 20 -b:v 0";
            using var probe = Launch($"-f lavfi -i color=s={size}:r={Fps} -frames:v 1 {hardware} -f null -", false);
            bool ok = probe.WaitForExit(2500);
            if (!ok) { probe.Kill(); probe.WaitForExit(); }
            testedOptions = ok && probe.ExitCode == 0 ? hardware : software;
            testedEncoder = executable + size;
            return testedOptions;
        }

        Process Launch(string arguments, bool pipe)
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo(executable, "-hide_banner -nostdin -loglevel error " + arguments)
                {
                    WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = pipe, RedirectStandardError = true
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    lock (errorLock) error = e.Data.Substring(0, Math.Min(300, e.Data.Length));
            };
            try { process.Start(); process.BeginErrorReadLine(); return process; }
            catch { process.Dispose(); throw; }
        }

        public byte[] FrameBuffer => pixels[bufferIndex];

        public void Submit(byte[] samples, int count)
        {
            if (encoder.HasExited) throw EncoderError();
            if (!writing.Wait(TimeSpan.FromSeconds(8))) throw new IOException("The video encoder stopped responding.");
            var frame = FrameBuffer;
            writing = Task.Run(() => input.Write(frame, 0, frame.Length));
            bufferIndex ^= 1;
            if (count > 0) audio.Write(samples, 0, count);
        }

        // Poll so finishing an MP4 never freezes the viewer on a long take.
        public bool Finish()
        {
            if (!writing.IsCompleted) return false;
            writing.GetAwaiter().GetResult();
            if (!sealedInput)
            {
                sealedInput = true;
                input.Close();
                audio.Dispose();
                audio = null;
            }
            if (muxer == null)
            {
                if (!encoder.HasExited) return false;
                if (encoder.ExitCode != 0) throw EncoderError();
                string end = duration.ToString("0.########", CultureInfo.InvariantCulture);
                muxer = Launch($"-i video.mp4 -f f32le -ar {sampleRate} -ac {channels} -i audio.f32 " +
                    $"-map 0:v:0 -map 1:a:0 -c:v copy -af apad -c:a aac -b:a 192k -ac 2 -t {end} -movflags +faststart movie.mp4", false);
                return false;
            }
            if (!muxer.HasExited) return false;
            if (muxer.ExitCode != 0) throw EncoderError();
            File.Move(Path.Combine(work, "movie.mp4"), OutputPath);
            return true;
        }

        IOException EncoderError()
        {
            lock (errorLock) return new IOException("MP4 encoding failed. " + error);
        }

        static void Stop(Process p)
        {
            if (p == null) return;
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(2000); } }
            catch (InvalidOperationException) { }
        }

        public void Dispose()
        {
            Stop(muxer);
            Stop(encoder);
            try { writing.GetAwaiter().GetResult(); } catch (Exception) { /* A cancelled pipe is closed. */ }
            input?.Dispose();
            audio?.Dispose();
            encoder?.Dispose();
            muxer?.Dispose();
            try
            {
                foreach (string name in new[] { "audio.f32", "video.mp4", "movie.mp4" }) File.Delete(Path.Combine(work, name));
                Directory.Delete(work);
            }
            catch (IOException ex) { Debug.LogWarning(ex.Message); }
            catch (UnauthorizedAccessException ex) { Debug.LogWarning(ex.Message); }
        }
    }
}

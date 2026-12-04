using System;
using System.IO;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace GameSystems.Replay
{
    internal sealed class ReplayMovieCapture : IDisposable
    {
        readonly Camera camera;
        readonly bool cameraEnabled, runInBackground;
#if UNITY_EDITOR
        readonly bool editorAudioMuted;
#endif
        readonly float captureDelta;
        readonly int vSync, targetRate, channels;
        readonly RenderPipeline.StandardRequest request = new();
        ReplayMovieWriter writer;
        Texture2D readback;
        RenderTexture frame;
        float[] mix;
        byte[] audioBytes;
        bool audioStarted, captureSettingsApplied;
        long samplesWritten;
        readonly long sampleLimit;
        public int Written { get; private set; }
        public int Frames { get; }
        public RenderTexture Frame => frame;
        public string OutputPath => writer.OutputPath;

        public ReplayMovieCapture(Camera camera, string path, float start, float end)
        {
            this.camera = camera;
            cameraEnabled = camera.enabled;
#if UNITY_EDITOR
            editorAudioMuted = UnityEditor.EditorUtility.audioMasterMute;
#endif
            runInBackground = Application.runInBackground;
            captureDelta = Time.captureDeltaTime;
            vSync = QualitySettings.vSyncCount;
            targetRate = Application.targetFrameRate;
            double length = (double)end - start;
            Frames = Math.Max(1, (int)Math.Ceiling(length * ReplayMovieWriter.Fps - 0.00001));
            float scale = Mathf.Min(1f, 1920f / Mathf.Max(1, Mathf.Max(camera.pixelWidth, camera.pixelHeight)));
            int w = Mathf.Max(2, Mathf.RoundToInt(camera.pixelWidth * scale / 2f) * 2);
            int h = Mathf.Max(2, Mathf.RoundToInt(camera.pixelHeight * scale / 2f) * 2);
            int rate = AudioSettings.outputSampleRate;
            channels = AudioSettings.speakerMode switch
            {
                AudioSpeakerMode.Mono => 1, AudioSpeakerMode.Quad => 4, AudioSpeakerMode.Surround => 5,
                AudioSpeakerMode.Mode5point1 => 6, AudioSpeakerMode.Mode7point1 => 8, _ => 2
            };
            if (rate <= 0) throw new IOException("The replay audio mixer has no output sample rate.");
            sampleLimit = (long)Math.Ceiling(rate * length);
            try
            {
                writer = new ReplayMovieWriter(path, w, h, length, channels, rate,
                    SystemInfo.graphicsDeviceVendorID == 0x10de, Application.streamingAssetsPath);
                frame = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "Replay movie" };
                if (!frame.Create()) throw new IOException("The replay camera render target could not be created.");
                readback = new Texture2D(w, h, TextureFormat.RGBA32, false);
                request.destination = frame;
                if (GraphicsSettings.currentRenderPipeline && !RenderPipeline.SupportsRenderRequest(camera, request))
                    throw new NotSupportedException("This render pipeline does not support camera capture.");
                captureSettingsApplied = true;
                Time.captureFramerate = ReplayMovieWriter.Fps;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                Application.runInBackground = true;
                camera.enabled = false;
#if UNITY_EDITOR
                // The Game view speaker button controls monitoring. Keep it out of the exported mix.
                if (editorAudioMuted) UnityEditor.EditorUtility.audioMasterMute = false;
#endif
                audioStarted = AudioRenderer.Start();
                if (!audioStarted) throw new IOException("The Unity audio mixer could not start capture.");
            }
            catch { Dispose(); throw; }
        }

        public void WriteFrame()
        {
            var active = RenderTexture.active;
            var oldTarget = camera.targetTexture;
            try
            {
                if (GraphicsSettings.currentRenderPipeline) RenderPipeline.SubmitRenderRequest(camera, request);
                else
                {
                    camera.targetTexture = frame;
                    camera.Render();
                }
                RenderTexture.active = frame;
                readback.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0, false);
                readback.GetRawTextureData<byte>().CopyTo(writer.FrameBuffer);
            }
            finally
            {
                camera.targetTexture = oldTarget;
                RenderTexture.active = active;
            }

            int sampleFrames = AudioRenderer.GetSampleCountForCaptureFrame();
            int floats = checked(sampleFrames * channels);
            int bytes = 0;
            if (floats > 0)
            {
                using var samples = new NativeArray<float>(floats, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                if (!AudioRenderer.Render(samples)) throw new IOException("The Unity audio mixer stopped supplying samples.");
                if (mix == null || mix.Length != floats) mix = new float[floats];
                samples.CopyTo(mix);
                bytes = checked((int)Math.Min(sampleLimit - samplesWritten, sampleFrames) * channels * sizeof(float));
                if (audioBytes == null || audioBytes.Length < bytes) audioBytes = new byte[bytes];
                Buffer.BlockCopy(mix, 0, audioBytes, 0, bytes);
                samplesWritten += bytes / (channels * sizeof(float));
            }
            writer.Submit(audioBytes, bytes);
            Written++;
            if (Written == Frames)
            {
                if (samplesWritten == 0) throw new IOException("No audio samples were returned during capture.");
                RestoreCaptureSettings();
            }
        }

        public bool Finish() => writer.Finish();

        void RestoreCaptureSettings()
        {
            if (!captureSettingsApplied) return;
            captureSettingsApplied = false;
            if (audioStarted) AudioRenderer.Stop();
#if UNITY_EDITOR
            if (editorAudioMuted) UnityEditor.EditorUtility.audioMasterMute = true;
#endif
            if (camera) camera.enabled = cameraEnabled;
            Time.captureDeltaTime = captureDelta;
            QualitySettings.vSyncCount = vSync;
            Application.targetFrameRate = targetRate;
            Application.runInBackground = runInBackground;
        }

        public void Dispose()
        {
            RestoreCaptureSettings();
            try { writer?.Dispose(); }
            finally
            {
                if (frame) { frame.Release(); Object.Destroy(frame); }
                if (readback) Object.Destroy(readback);
            }
        }
    }
}

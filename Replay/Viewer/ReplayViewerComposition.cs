using System;
using System.IO;
using UnityEngine;

namespace GameSystems.Replay
{
    public sealed partial class ReplayViewer
    {
        bool preview, returnToPreview;
        ReplayCameraShots.Shot editingPose, previewFreePose;
        int previewSlot, firstExportFrame;
        float returnTime, lastExportTime;
        ReplayMovieCapture composing;
        RenderTexture exportFrame => composing?.Frame;
        float PlaybackStart => preview ? shots.Start : 0f;
        float PlaybackEnd => preview ? shots.End(take.Header.duration) : take.Header.duration;
        bool OnMark => !playing && shots.waypoints.BinarySearch(playhead) >= 0;

        void AssignMarkCamera()
        {
            if (preview || !OnMark) return;
            try { shots.AssignCut(take, playhead, activeSlot, view); }
            catch (Exception ex) { ShowError(ex); }
        }

        void ToggleBoundary(bool start)
        {
            if (preview || !OnMark) return;
            try { shots.ToggleBoundary(take, playhead, start); }
            catch (Exception ex) { ShowError(ex); }
        }

        void BeginAudio(float time)
        {
            if (adapter is IReplayViewerAudioSeek audio) audio.BeginAudioAt(time);
            else if (time == 0f) (adapter as IReplayViewerEffects)?.Advance(-float.Epsilon, 0f);
        }

        void ApplyCut()
        {
            var shot = shots.Resolve(playhead, previewFreePose);
            previewSlot = shot.slot;
            shot.Apply(view);
            AimAtTarget(shot.lookAtKey);
        }

        double nextPreviewShortcut;

        // The Game view can deliver one chord through both its editor menu and player input.
        void PreviewShortcut()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < nextPreviewShortcut) return;
            nextPreviewShortcut = now + 0.12;
            TogglePreview();
        }

#if UNITY_EDITOR
        const string PreviewMenu = "GameSystems/Replay/Toggle Compose Preview %SPACE";

        [UnityEditor.MenuItem(PreviewMenu, true)]
        static bool CanPreviewFromEditor() => Application.isPlaying &&
            UnityEditor.EditorWindow.focusedWindow && UnityEditor.EditorWindow.focusedWindow.GetType().Name == "GameView" &&
            FindFirstObjectByType<ReplayViewer>() is { Ready: true, composing: null };

        [UnityEditor.MenuItem(PreviewMenu)]
        static void PreviewFromEditor() => FindFirstObjectByType<ReplayViewer>()?.PreviewShortcut();
#endif

        public void TogglePreview()
        {
            if (!Ready || composing != null) return;
            SetControls(true);
            if (!preview)
            {
                editingPose = ReplayCameraShots.Shot.Pose(activeSlot, view);
                previewFreePose = activeSlot == 0 ? editingPose : freePose;
                preview = true;
                if (playhead < PlaybackStart || playhead > PlaybackEnd || (playing && playhead == PlaybackEnd))
                    Seek(PlaybackStart);
                else
                    ApplyCut();
            }
            else
            {
                preview = false;
                editingPose.Apply(view);
                AimAtTarget(lookAtKey);
            }
        }

        public void Compose()
        {
            if (!Ready || composing != null) return;
            if (shots.End(take.Header.duration) <= shots.Start) { message = "Choose a longer export range."; return; }
            returnTime = playhead;
            returnToPreview = preview;
            try
            {
                PausePlayback();
                if (!preview) TogglePreview();
                SetControls(true);
                ApplyTime(PlaybackStart);
                composing = new ReplayMovieCapture(view, takePath, PlaybackStart, PlaybackEnd);
                firstExportFrame = Time.frameCount + 1;
            }
            catch (Exception ex) { FinishComposition(ex); }
        }

        void LateUpdate()
        {
            if (composing == null || Time.frameCount < firstExportFrame) return;
            try
            {
                int frame = composing.Written;
                if (frame == composing.Frames)
                {
                    if (composing.Finish())
                    {
                        string name = Path.GetFileName(composing.OutputPath);
                        FinishComposition(null);
                        message = "Saved " + name;
                    }
                    return;
                }
                float time = playhead;
                if (frame == 0) BeginAudio(time);
                else (adapter as IReplayViewerEffects)?.Advance(lastExportTime, time);
                lastExportTime = time;
                composing.WriteFrame();
                // Compose primes frame zero. Prepare each subsequent pose before Unity
                // updates GPU-driven meshes in PostLateUpdate, so rigid gear and skins
                // reach the same frame when the next camera request is submitted.
                if (composing.Written < composing.Frames)
                    ApplyTime((float)(PlaybackStart + (double)composing.Written / ReplayMovieWriter.Fps));
            }
            catch (Exception ex) { FinishComposition(ex); }
        }

        void ReleaseComposition()
        {
            var capture = composing;
            composing = null;
            capture?.Dispose();
        }

        void FinishComposition(Exception failure)
        {
            try
            {
                ReleaseComposition();
                (adapter as IReplayViewerEffects)?.ResetEffects();
                if (Ready)
                {
                    if (!returnToPreview && preview) TogglePreview();
                    Seek(returnTime);
                }
            }
            finally { if (failure != null) ShowError(failure); }
        }

        void ShowExports()
        {
            try
            {
                Directory.CreateDirectory(ReplayMovieWriter.OutputDirectory);
                Application.OpenURL(new Uri(Path.GetFullPath(ReplayMovieWriter.OutputDirectory)).AbsoluteUri);
            }
            catch (Exception ex) { ShowError(ex); }
        }
    }
}

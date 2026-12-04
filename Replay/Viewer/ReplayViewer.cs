using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace GameSystems.Replay
{
    [DisallowMultipleComponent]
    public sealed partial class ReplayViewer : MonoBehaviour
    {
        public static Func<IReplayViewerAdapter> CreateAdapter { get; set; }
        public static Action ReturnToMenu { get; set; }

        IReplayViewerAdapter adapter;
        IReadOnlyList<ReplayEntry> entries = Array.Empty<ReplayEntry>();
        readonly Dictionary<string, ReplayActorTarget> targets = new Dictionary<string, ReplayActorTarget>();
        readonly ReplayActorPicker picker = new ReplayActorPicker();
        readonly ReplayActorMenu actorMenu = new ReplayActorMenu();
        Camera view;
        GameObject stage;
        ReplayTake take;
        ReplayCameraShots shots;
        string takePath;
        string notice;
        double noticeUntil;
        string message
        {
            get => Time.realtimeSinceStartupAsDouble < noticeUntil ? notice : null;
            set { notice = value; noticeUntil = Time.realtimeSinceStartupAsDouble + 3.5; }
        }
        ReplayCameraShots.Shot freePose;
        bool loading;
        bool controlsVisible = true;
        bool playing;
        float playhead;
        Vector2 browserScroll;
        Vector2 shotsScroll;
        int activeSlot;
        string lookAtKey;

        public bool Ready => take != null && !loading;
        public float Playhead => playhead;
        public Camera View => view;
        public int CameraCount => shots?.shots.Count ?? 0;

        void Awake()
        {
            view = gameObject.AddComponent<Camera>();
            view.nearClipPlane = 0.1f;
            view.farClipPlane = 4000f;
            view.backgroundColor = new Color(0.08f, 0.1f, 0.13f);
            view.clearFlags = CameraClearFlags.SolidColor;
            gameObject.AddComponent<AudioListener>();
            SetLook(false);
        }

        void Start()
        {
            try { adapter = CreateAdapter?.Invoke(); }
            catch (Exception exception) { ShowError(exception); return; }
            RefreshList();
        }

        void RefreshList()
        {
            if (adapter == null)
            {
                message = "This game has no replay viewer adapter.";
                return;
            }
            try
            {
                entries = ReplayStorage.List(adapter.GameId);
                RefreshFilters();
                message = null;
            }
            catch (Exception exception) { ShowError(exception); }
        }

        public void OpenTake(string path)
        {
            if (loading || composing != null || adapter == null) return;
            CloseTake();
            loading = true;
            message = null;
            StartCoroutine(OpenRoutine(path));
        }

        IEnumerator OpenRoutine(string path)
        {
            // Give the loading label a frame before opening the file.
            yield return null;
            var pending = new Stack<IEnumerator>();
            try
            {
                take = ReplayTake.Load(path);
                if (take.Header.gameId != adapter.GameId)
                    throw new InvalidOperationException("This take belongs to a different game.");
                takePath = path;
                stage = new GameObject("Replay stage");
                SceneManager.MoveGameObjectToScene(stage, gameObject.scene);
                var open = adapter.Open(take, stage.transform, targets);
                if (open != null) pending.Push(open);
            }
            catch (Exception exception) { FailOpen(exception); }

            // Unity's coroutine runner doesn't propagate exceptions from nested coroutines.
            // Step these here so failed world restores return to the take browser.
            while (loading && pending.Count > 0)
            {
                object wait = null;
                try
                {
                    var step = pending.Peek();
                    if (!step.MoveNext())
                    {
                        pending.Pop();
                        (step as IDisposable)?.Dispose();
                        continue;
                    }
                    wait = step.Current;
                    if (wait is IEnumerator nested)
                    {
                        pending.Push(nested);
                        continue;
                    }
                }
                catch (Exception exception)
                {
                    while (pending.Count > 0) (pending.Pop() as IDisposable)?.Dispose();
                    FailOpen(exception);
                }
                if (loading) yield return wait;
            }
            if (!loading) yield break;
            try
            {
                ApplyTime(0f);
                view.clearFlags = CameraClearFlags.Skybox;
                FrameFirstActor();
                freePose = ReplayCameraShots.Shot.Pose(0, view);
            }
            catch (Exception exception) { FailOpen(exception); }
            if (loading)
            {
                // A damaged optional camera file should still allow the take to play.
                try
                {
                    shots = ReplayCameraShots.Load(take, path);
                    if (shots.hasFreeCamera) shots.freeCamera.Apply(view);
                }
                catch (Exception exception) { shots = new ReplayCameraShots(); ShowError(exception); }
            }
            loading = false;
        }

        void FrameFirstActor()
        {
            var preferred = (adapter as IReplayCameraFocus)?.PreferredFocus;
            if (preferred && preferred.gameObject.activeInHierarchy)
            {
                Frame(preferred);
                return;
            }
            foreach (var target in targets.Values)
            {
                if (!target.root || !target.root.gameObject.activeInHierarchy) continue;
                Frame(target.root);
                return;
            }
        }

        void Frame(Transform subject)
        {
            var focus = subject.position + Vector3.up;
            var offset = subject.rotation * new Vector3(4, 2, -5);
            view.transform.SetPositionAndRotation(focus + offset, Quaternion.LookRotation(-offset));
        }

        void FailOpen(Exception exception)
        {
            CloseTake();
            ShowError(exception);
        }

        void ShowError(Exception exception)
        {
            message = exception.Message;
            Debug.LogException(exception, this);
        }

        void CloseTake()
        {
            ReleaseComposition();
            preview = false;
            playing = false;
            playhead = 0f;
            controlsVisible = true;
            SetLook(false);
            loading = false;
            if (stage)
            {
                try
                {
                    adapter?.Close();
                }
                catch (Exception exception) { ShowError(exception); }
                stage.SetActive(false);
                Destroy(stage);
                stage = null;
            }
            targets.Clear();
            take?.Dispose();
            take = null;
            takePath = null;
            shots = null;
            shotsScroll = Vector2.zero;
            actorMenu.Close();
            activeSlot = 0;
            lookAtKey = null;
            if (view) view.clearFlags = CameraClearFlags.SolidColor;
        }

        public void Seek(float time)
        {
            if (!Ready || composing != null) return;
            try
            {
                (adapter as IReplayViewerEffects)?.ResetEffects();
                ApplyTime(time);
                if (playing && playhead < PlaybackEnd) BeginAudio(playhead);
            }
            catch (Exception exception) { FailOpen(exception); }
        }

        void ApplyTime(float time)
        {
            playhead = Mathf.Clamp(time, PlaybackStart, PlaybackEnd);
            take.Apply(playhead, targets);
            (adapter as IReplayViewerVisuals)?.SampleVisuals(playhead);
            if (preview) ApplyCut();
            else AimAtTarget(lookAtKey);
        }

        void AimAtTarget(string key)
        {
            if (string.IsNullOrEmpty(key) || !targets.TryGetValue(key, out var actor) ||
                !actor.root || !actor.root.gameObject.activeInHierarchy || !actor.aimPoint) return;
            Vector3 direction = actor.aimPoint.position - view.transform.position;
            if (direction.sqrMagnitude > 0.000001f)
                view.transform.rotation = Quaternion.LookRotation(direction, Vector3.up);
        }

        void PausePlayback()
        {
            playing = false;
            (adapter as IReplayViewerEffects)?.ResetEffects();
        }

        public void TogglePlayback()
        {
            if (!Ready || composing != null) return;
            if (playing) { PausePlayback(); return; }
            if (playhead >= PlaybackEnd) Seek(PlaybackStart);
            if (!Ready) return;
            BeginAudio(playhead);
            playing = true;
        }

        void Update()
        {
            if (!Ready || composing != null) return;
            try
            {
                var keyboard = Keyboard.current;
                if (keyboard != null)
                {
                    bool space = keyboard.spaceKey.wasPressedThisFrame;
                    bool ctrl = keyboard.ctrlKey.isPressed || keyboard.ctrlKey.wasReleasedThisFrame;
#if ENABLE_LEGACY_INPUT_MANAGER
                    space |= Input.GetKeyDown(KeyCode.Space);
                    ctrl |= Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
#endif
                    if (space && ctrl) PreviewShortcut();
                    else if (space && Time.realtimeSinceStartupAsDouble >= nextPreviewShortcut) TogglePlayback();
                    if (keyboard.hKey.wasPressedThisFrame) SetControls(!controlsVisible);
                    if (keyboard.escapeKey.wasPressedThisFrame) SetControls(true);
                    if (!preview) UpdateFreeCamera(keyboard);
                }
                if (!preview) UpdateCameraShortcuts(keyboard);
                UpdateWaypoints(keyboard);
                if (!playing) { if (!preview) AimAtTarget(lookAtKey); return; }
                float previous = playhead;
                ApplyTime(playhead + Time.unscaledDeltaTime);
                (adapter as IReplayViewerEffects)?.Advance(previous, playhead);
                if (playhead >= PlaybackEnd) PausePlayback();
            }
            catch (Exception exception) { FailOpen(exception); }
        }

        void UpdateWaypoints(Keyboard keyboard)
        {
            bool markPressed = keyboard != null && keyboard.bKey.wasPressedThisFrame;
            bool previous = keyboard != null && keyboard.kKey.wasPressedThisFrame;
            bool next = keyboard != null && keyboard.lKey.wasPressedThisFrame;
#if ENABLE_LEGACY_INPUT_MANAGER
            markPressed |= Input.GetKeyDown(KeyCode.B);
            previous |= Input.GetKeyDown(KeyCode.K);
            next |= Input.GetKeyDown(KeyCode.L);
#endif
            if (!preview)
            {
                if (markPressed) ToggleWaypoint();
                bool assign = keyboard != null && keyboard.vKey.wasPressedThisFrame;
#if ENABLE_LEGACY_INPUT_MANAGER
                assign |= Input.GetKeyDown(KeyCode.V);
#endif
                if (assign) AssignMarkCamera();
            }
            if ((previous || next) && shots.waypoints.Count > 0)
                Seek(shots.Adjacent(playhead, next, PlaybackStart, PlaybackEnd));
        }

        void ToggleWaypoint()
        {
            try { shots.ToggleWaypoint(take, playhead, allowRemoval: !playing); }
            catch (Exception e) { ShowError(e); }
        }

        void UpdateCameraShortcuts(Keyboard keyboard)
        {
            bool shift = keyboard != null && (keyboard.shiftKey.isPressed || keyboard.shiftKey.wasPressedThisFrame);
#if ENABLE_LEGACY_INPUT_MANAGER
            shift |= Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#endif
            bool zero = keyboard != null && keyboard.digit0Key.wasPressedThisFrame;
#if ENABLE_LEGACY_INPUT_MANAGER
            zero |= Input.GetKeyDown(KeyCode.Alpha0);
#endif
            if (zero)
            {
                if (shift) SaveSlot(0);
                else LoadSlot(0);
            }
            for (int i = 0; i < 9; i++)
            {
                bool pressed = keyboard != null && keyboard[(Key)((int)Key.Digit1 + i)].wasPressedThisFrame;
#if ENABLE_LEGACY_INPUT_MANAGER
                pressed |= Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha1 + i));
#endif
                if (!pressed) continue;
                if (shift) SaveSlot(i + 1);
                else LoadSlot(i + 1);
            }
        }

        void UpdateFreeCamera(Keyboard keyboard)
        {
            var mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.rightButton.wasPressedThisFrame)
                {
                    actorMenu.Close();
                    SetLook(true);
                }
                if (mouse.rightButton.wasReleasedThisFrame) SetLook(false);
                if (Cursor.lockState == CursorLockMode.Locked && string.IsNullOrEmpty(lookAtKey))
                {
                    var delta = mouse.delta.ReadValue() * 0.12f;
                    var angles = view.transform.eulerAngles;
                    float pitch = Mathf.Clamp(Mathf.DeltaAngle(0, angles.x) - delta.y, -89, 89);
                    view.transform.rotation = Quaternion.Euler(pitch, angles.y + delta.x, 0);
                }
            }
            float strafe = keyboard.dKey.ReadValue() - keyboard.aKey.ReadValue();
            float forward = keyboard.wKey.ReadValue() - keyboard.sKey.ReadValue();
            float up = keyboard.eKey.ReadValue() - keyboard.qKey.ReadValue();
            var direction = view.transform.right * strafe + view.transform.forward * forward + Vector3.up * up;
            float speed = keyboard.shiftKey.isPressed ? 36f : 10f;
            view.transform.position += Vector3.ClampMagnitude(direction, 1f) * speed * Time.unscaledDeltaTime;
        }

        void SetControls(bool visible)
        {
            actorMenu.Close();
            controlsVisible = visible;
            SetLook(false);
        }

        public void SaveCamera()
        {
            if (!Ready || preview) return;
            SaveSlot(shots.FirstEmptySlot());
        }

        void SaveSlot(int slot)
        {
            try
            {
                shots.SavePose(take, slot, view);
                if (slot == 0) freePose = shots.freeCamera;
                LoadSlot(slot);
                message = "Saved Cam " + slot;
            }
            catch (Exception exception) { ShowError(exception); }
        }

        void LoadSlot(int slot)
        {
            if (slot == 0)
            {
                actorMenu.Close();
                if (activeSlot != 0) freePose.Apply(view);
                activeSlot = 0;
                lookAtKey = null;
                return;
            }
            int index = shots.FindSlot(slot);
            if (index >= 0) RecallCamera(index);
        }

        public void RecallCamera(int index)
        {
            if (preview || index < 0 || index >= CameraCount) return;
            actorMenu.Close();
            if (activeSlot == 0) freePose = ReplayCameraShots.Shot.Pose(0, view);
            shots.shots[index].Apply(view);
            activeSlot = shots.shots[index].slot;
            lookAtKey = shots.shots[index].lookAtKey;
            message = null;
            AimAtTarget(lookAtKey);
        }

        void AssignLookAt(int index, string actorKey)
        {
            try
            {
                shots.SetLookAt(take, index, actorKey);
                RecallCamera(index);
            }
            catch (Exception exception) { ShowError(exception); }
        }

        void SetLook(bool enabled)
        {
            Cursor.lockState = enabled ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !enabled && controlsVisible;
        }

        void OnApplicationFocus(bool focus)
        {
            if (!focus)
            {
                actorMenu.Close();
                SetLook(false);
            }
        }

        void OnDisable()
        {
            if (composing != null) FinishComposition(null);
        }

        void OnDestroy()
        {
            picker.Dispose();
            CloseTake();
        }

        void OnGUI()
        {
            if (exportFrame && composing != null && Event.current.type == EventType.Repaint)
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), exportFrame, ScaleMode.ScaleToFit);
            if (!controlsVisible) return;
            var input = Event.current;
            if (Ready && input.isKey && input.keyCode == KeyCode.Space)
            {
                if (input.type == EventType.KeyDown && input.control) PreviewShortcut();
                input.Use(); // Space belongs to the timeline even if a camera button has focus.
            }
            float scale = Mathf.Min(Mathf.Clamp(Screen.height / 800f, 0.75f, 2f), Screen.width / 760f, Screen.height / 510f);
            if (scale <= 0) return;
            var original = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            float width = Screen.width / scale;
            float height = Screen.height / scale;
            try
            {
                if (Ready) DrawTimeline(width, height, scale);
                else DrawBrowser(width, height);
            }
            finally { GUI.matrix = original; }
        }

        static string FormatTime(float value)
        {
            var time = TimeSpan.FromSeconds(Mathf.Max(0, value));
            return ((int)time.TotalMinutes) + time.ToString(@"\:ss\.f");
        }

        static string LocalDate(string utc) =>
            DateTimeOffset.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date.ToLocalTime().ToString("MMM d, yyyy  HH:mm:ss", CultureInfo.CurrentCulture) : utc;
    }
}

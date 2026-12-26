using System.Collections;
using UnityEngine;
using System;
using System.Collections.Generic;
using System.Linq;
using AYellowpaper.SerializedCollections;
using UnityEngine.Events;

namespace SHG.AnimatorCoder
{
    public abstract class AnimatorCoder : MonoBehaviour
    {
        public bool Initialized;
        public bool DebugMode;
        
        /// <summary> The baseline animation logic on a specific layer </summary>
        protected void EntryAnimation() => OnDefaultAnimationRequested?.Invoke();
        protected readonly UnityEvent OnDefaultAnimationRequested = new ();
        
        /// <summary>
        /// Raised whenever an animation successfully begins playing.
        /// External systems can observe playback without AnimatorCoder depending on them.
        /// </summary>
        public event Action<int, int, float> AnimationPlayed;
        /// <summary>Playback with the transition time unit, used by visual network replicas.</summary>
        public event Action<int, int, float, bool> AnimationTransitionPlayed;
        
        private Animator _animator;
        private readonly HashSet<int> _sampleFromZero = new();

        public void SampleEntryFrame(params string[] states)
        {
            foreach (string state in states) _sampleFromZero.Add(Animator.StringToHash(state));
        }

        public void CrossFadeFixed(Animator actor, int hash, float duration, int layer)
        {
            // Unity advances the blend on the first evaluation while the incoming
            // clip is still at time zero. Match both clocks for contact animations.
            float entry = duration > 0f && _sampleFromZero.Contains(hash)
                ? -Mathf.Min(1f, Time.deltaTime / duration) : 0f;
            actor.CrossFadeInFixedTime(hash, duration, layer, 0f, entry);
        }

        protected Dictionary<string, AnimationData> Animations; // all available animations for the current animator controller
        protected SerializedDictionary<string, bool> Parameters; // code animator params to control animation flow
        protected Dictionary<string, int> AnimatorParameters; // animator params to control blend trees and animation values
        
        private string[] _currentAnimation;
        private bool[] _layerLocked;
        private Coroutine[] _currentCoroutine;
        
        private readonly HashSet<string> _loggedErrors = new();

        /// <summary> Sets up the Animator Brain </summary>
        protected void Initialize(Animator animator)
        {
            _animator = animator;
            
            // 3 arrays each the size of the amount of layers.
            _currentCoroutine = new Coroutine[_animator.layerCount];
            _layerLocked = new bool[_animator.layerCount];
            _currentAnimation = new string[_animator.layerCount];

            // setup default animation hash for all layers
            for (int i = 0; i < _animator.layerCount; ++i)
            {
                _layerLocked[i] = false;
                _currentAnimation[i] = null;
            }

            Initialized = true;
            EntryAnimation();
        }
        
        protected void RefreshBrain(Animator animator)
        {
            // reassign animator
            _animator = animator;
        }

        /// <summary> Returns the current animation that is playing </summary>
        public string GetCurrentAnimation(int layer)
        {
            try
            {
                return _currentAnimation[layer];
            }
            catch
            {
                Debug.LogError("Can't retrieve Current Animation. Fix: Initialize() in Start() and don't exceed number of animator layers");
                return "RESET";
            }
        }

        /// <summary> Sets the whole layer to be locked or unlocked </summary>
        public void SetLocked(bool lockLayer, int layer)
        {
            try
            {
                _layerLocked[layer] = lockLayer;
            }
            catch
            {
                Debug.LogError("Can't retrieve Current Animation. Fix: Initialize() in Start() and don't exceed number of animator layers");
            }
        }

        public bool IsLocked(int layer)
        {
            try
            {
                return _layerLocked[layer];
            }
            catch
            {
                Debug.LogError("Can't retrieve Current Animation. Fix: Initialize() in Start() and don't exceed number of animator layers");
                return false;
            }
        }

        /// <summary> Sets an animator parameter </summary>
        public void SetBool(string parameterName, bool value)
        {
            if (!Initialized) return;
            
            try
            {
                if (Parameters[parameterName] == value)
                    return;
                
                if (DebugMode) Debug.Log($"Setting {parameterName} to {value}");

                Parameters[parameterName] = value;
            }
            catch (Exception e)
            {
                Debug.LogError($"Trying to set: Parameter Not found: {parameterName}\n {e}");
            }
            
            ReEvaluateParameters();
        }

        /// <summary> Returns an animator parameter </summary>
        public bool GetBool(string parameterName)
        {
            try
            {
                return Parameters[parameterName];
            }
            catch
            {
                Debug.LogError($"Trying to get: Parameter Not found: {parameterName}");
                return false;
            }
        }
        
        /// <summary>
        /// Sets a parameter on the actual Unity animator
        /// </summary>
        public void SetFloat(string parameter, float value)
        {
            _animator.SetFloat(AnimatorParameters[parameter], value);
        }

        /// <summary> Takes in the animation details and the animation layer, then attempts to play the animation </summary>
        public void Play(string animationClipName, int layer = 0, float customCrossfade=-1, string reason="Play()")
        {
            if (DebugMode) Debug.LogWarning($"Playing {animationClipName} from {reason}");

            // Verify animation exists
            if (!Animations.TryGetValue(animationClipName, out var animationToPlay))
            {
                Debug.LogError($"Animation '{animationClipName}' was not registered in Builder");
                return;
            }
            
            // verify layer locked
            if (_layerLocked[layer] || _currentAnimation[layer] == animationClipName)
                return;
            
            if (_currentCoroutine[layer] != null)
            {
                StopCoroutine(_currentCoroutine[layer]);
                _currentCoroutine[layer] = null;
            }
            _layerLocked[layer] = animationToPlay.LockLayer;
            _currentAnimation[layer] = animationClipName;

            // before playing, reevaluate to check if we need to pass to somewhere else.
            ReEvaluateParameters();
            
            // Animator Play new animation
            if (Mathf.Approximately(customCrossfade, -1))
                customCrossfade = animationToPlay.EntryCrossfade;
            var resolvedAnimation = Animations[_currentAnimation[layer]];
            if (resolvedAnimation.UseFixedTimeCrossfade)
                CrossFadeFixed(_animator, resolvedAnimation.Hash, customCrossfade, layer);
            else
                _animator.CrossFade(resolvedAnimation.Hash, customCrossfade, layer);
            AnimationPlayed?.Invoke(resolvedAnimation.Hash, layer, customCrossfade);
            AnimationTransitionPlayed?.Invoke(resolvedAnimation.Hash, layer, customCrossfade,
                resolvedAnimation.UseFixedTimeCrossfade);
            
            // Handle if There's next animation
            if (animationToPlay.AutoNextAnimation == null)
            {
                if (!animationToPlay.Loops)
                    _currentCoroutine[layer] = StartCoroutine(WaitAndPlayDefault());
                
                return;
            }
            
            // Handle if there is a next animation:
            // wait for current one to finish in coroutine, and play the next after.
            _currentCoroutine[layer] = StartCoroutine(WaitAndPlayNext());
            
            IEnumerator WaitAndPlayNext()
            {
                yield return null; // let animator switch to current playing animation so we can work with it.
                
                // wait for the current animation to finish
                // A short crossfade can already have finished by this frame, especially
                // when leaving a faster locomotion cycle. There is then no next state.
                float delay = _animator.IsInTransition(layer)
                    ? _animator.GetNextAnimatorStateInfo(layer).length
                    : _animator.GetCurrentAnimatorStateInfo(layer).length;
                
                // Get next animation (earlier we checked not null)
                var nextAnimation = Animations[animationToPlay.AutoNextAnimation];

                // play next animation
                float timeToWait = delay < nextAnimation.EntryCrossfade ? delay : delay - nextAnimation.EntryCrossfade;
                yield return new WaitForSeconds(timeToWait);
                
                // get crossfade
                float crossfade = animationToPlay.AutoNextCrossfade >= 0
                    ? animationToPlay.AutoNextCrossfade
                    : nextAnimation.EntryCrossfade;
                
                // above we can cancel the coroutine in case an overriding animation is played before reaching this
                animationToPlay.OnEnd?.Invoke();
                SetLocked(false, layer);
                Play(nextAnimation.AnimationClipName, layer, crossfade, reason: "nextClip");
            }

            IEnumerator WaitAndPlayDefault()
            {
                yield return null; // let animator switch to current playing animation so we can work with it.
                
                // wait for the current animation to finish
                float delay = _animator.IsInTransition(layer)
                    ? _animator.GetNextAnimatorStateInfo(layer).length
                    : _animator.GetCurrentAnimatorStateInfo(layer).length;
                
                yield return new WaitForSeconds(delay);
                
                // above we can cancel the coroutine in case an overriding animation is played before reaching this
                animationToPlay.OnEnd?.Invoke();
                SetLocked(false, layer);
                
                if (animationToPlay.OnEndControlsTransition)
                    yield break;
                
                EntryAnimation();
            }
        }

        /// <summary>
        /// Called after animation finishes or parameter changed
        /// checks if we can transition to a new state based on parameters
        /// </summary>
        private void ReEvaluateParameters()
        {
            if (!_animator) return;

            for (int layer = 0; layer < _currentAnimation.Length; layer++)
            {
                if (_layerLocked[layer])
                    continue;

                var current = _currentAnimation[layer];

                // No active brain animation on this layer yet - nothing to evaluate.
                if (string.IsNullOrEmpty(current))
                    continue;
                if (!Animations.TryGetValue(current, out var animData))
                    continue;

                foreach (var possible in animData.FollowingAnimations)
                {
                    if (!possible.Evaluate(Parameters)) continue;

                    Play(possible.ResultAnimationName, layer, possible.CustomCrossfade);
                    
                    return;
                }
            }
        }
        
        protected void ResetCurrentAnimationCache()
        {
            if (_currentAnimation == null || _layerLocked == null || _currentCoroutine == null)
                return;

            for (int i = 0; i < _currentAnimation.Length; i++)
            {
                _currentAnimation[i] = null;
                _layerLocked[i] = false;

                if (_currentCoroutine[i] != null)
                {
                    StopCoroutine(_currentCoroutine[i]);
                    _currentCoroutine[i] = null;
                }
            }
        }
    }

    /// <summary> Holds all data about an animation </summary>
    [Serializable]
    public class AnimationData
    {
        public readonly string AnimationClipName;
        
        public int Hash;
        
        /// <summary> Should the layer lock for this animation? </summary>
        public readonly bool LockLayer;
        
        /// <summary> Should an animation play immediately after? </summary>
        public string AutoNextAnimation;
        
        /// <summary> Crossfade to next animation playing immediately after </summary>
        public readonly float AutoNextCrossfade;
        
        /// <summary> Should there be a transition time into this animation? </summary>
        public float EntryCrossfade;
        public bool UseFixedTimeCrossfade;

        /// <summary> Does this animation loop? e.g. walking, idle </summary>
        public bool Loops;

        /// <summary> Next animations with conditions </summary>
        public IReadOnlyList<Connection> FollowingAnimations;

        /// <summary> When this animation ends, the onEnd callback decides what animation plays next. </summary>
        public readonly bool OnEndControlsTransition;
        
        /// <summary> Action to call when the animation finishes playing </summary>
        public readonly UnityAction OnEnd;

        /// <summary> Sets the animation data </summary>
        public AnimationData(string animationClipName = "RESET", bool lockLayer = false, string autoNextAnimation = null, float autoNextCrossfade = -1, bool loops = true, float entryCrossfade = 0, IReadOnlyList<Connection> conditions = null, bool onEndControlsTransition = false, UnityAction onEnd = null)
        {
            AnimationClipName = animationClipName;
            LockLayer = lockLayer;
            AutoNextAnimation = autoNextAnimation;
            AutoNextCrossfade = autoNextCrossfade;
            Loops = loops;
            EntryCrossfade = entryCrossfade;
            FollowingAnimations = conditions ?? new List<Connection>();
            OnEndControlsTransition = onEndControlsTransition;
            OnEnd = onEnd;
            Hash = Animator.StringToHash(animationClipName);
        }
    }

    public class Connection
    {
        public string ResultAnimationName { get; private set; }
        public float CustomCrossfade;
        public List<AnimationParameter> Conditions { get; } = new();
        
        public static Connection To(string animationName, float customCrossfade=-1) => 
            new() { ResultAnimationName = animationName, CustomCrossfade =  customCrossfade };

        public Connection When(string param, bool value) 
        {
            Conditions.Add(new AnimationParameter(param, value));
            return this;
        }

        public bool Evaluate(Dictionary<string, bool> parameters)
        {
            if (Conditions == null || Conditions.Count == 0)
                return false;

            return Conditions.All(c => parameters[c.ParameterName] == c.TargetCondition);
        }
    }
    
    public class AnimationParameter
    {
        public readonly string ParameterName;
        public readonly bool TargetCondition;
        
        public AnimationParameter(string parameterName, bool targetValue)
        {
            ParameterName = parameterName;
            TargetCondition = targetValue;
        }
    }
}

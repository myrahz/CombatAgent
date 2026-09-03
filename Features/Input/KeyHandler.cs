using System;
using System.Collections.Generic;
using System.Windows.Forms;
using ExileCore2;

namespace CombatAgent.Features.Input
{
    public class KeyHandler : IDisposable
    {
        private class KeyState
        {
            public Keys Key { get; }
            public DateTime LastPressed { get; private set; }
            public bool IsHeld { get; private set; }

            public KeyState(Keys key)
            {
                Key = key;
                LastPressed = DateTime.Now;
                IsHeld = false;
            }

            public void Press()
            {
                LastPressed = DateTime.Now;
                IsHeld = true;
            }

            public void Release()
            {
                IsHeld = false;
            }
        }

        private readonly Dictionary<Keys, KeyState> _activeKeys = new();

        // Keys pressed by SinglePress, awaiting release on a later tick.
        private readonly Dictionary<Keys, long> _pendingReleases = new();
        private readonly List<Keys> _releaseScratch = new();

        private bool _isDisposed;
        private const int SINGLE_PRESS_DELAY = 5;

        public void Hold(Keys key)
        {
            if (_isDisposed) return;

            try
            {
                if (!_activeKeys.TryGetValue(key, out var state))
                {
                    state = new KeyState(key);
                    _activeKeys[key] = state;
                }

                if (!state.IsHeld)
                {
                    ExileCore2.Input.KeyDown(key);
                    state.Press();
                }
            }
            catch (Exception ex)
            {
                LogError($"Error holding key {key}: {ex.Message}");
                ReleaseAll();
            }
        }

        public void Release(Keys key)
        {
            if (_isDisposed) return;

            try
            {
                if (_activeKeys.TryGetValue(key, out var state) && state.IsHeld)
                {
                    ExileCore2.Input.KeyUp(key);
                    state.Release();
                }
            }
            catch (Exception ex)
            {
                LogError($"Error releasing key {key}: {ex.Message}");
            }
        }

        // Presses the key now and schedules its release. The release used to be done with
        // a blocking Thread.Sleep, which stalled the render thread on every click-mode
        // skill use; ProcessPendingReleases() picks it up on a subsequent tick instead.
        public void SinglePress(Keys key)
        {
            if (_isDisposed) return;

            try
            {
                Hold(key);
                _pendingReleases[key] = Environment.TickCount64;
            }
            catch (Exception ex)
            {
                LogError($"Error single pressing key {key}: {ex.Message}");
                ReleaseAll();
            }
        }

        // Releases any SinglePress key that has been held for at least SINGLE_PRESS_DELAY.
        // Must be pumped once per tick or click-mode skills stay held down.
        public void ProcessPendingReleases()
        {
            if (_isDisposed || _pendingReleases.Count == 0) return;

            var now = Environment.TickCount64;
            _releaseScratch.Clear();

            foreach (var kvp in _pendingReleases)
            {
                if (now - kvp.Value >= SINGLE_PRESS_DELAY)
                    _releaseScratch.Add(kvp.Key);
            }

            foreach (var key in _releaseScratch)
            {
                _pendingReleases.Remove(key);
                Release(key);
            }
        }

        public void ReleaseAll()
        {
            if (_isDisposed) return;

            _pendingReleases.Clear();

            foreach (var state in _activeKeys.Values)
            {
                try
                {
                    if (state.IsHeld)
                    {
                        ExileCore2.Input.KeyUp(state.Key);
                        state.Release();
                    }
                }
                catch (Exception ex)
                {
                    LogError($"Error releasing key {state.Key}: {ex.Message}");
                }
            }

            _activeKeys.Clear();
        }

        public bool IsKeyHeld(Keys key)
        {
            return _activeKeys.TryGetValue(key, out var state) && state.IsHeld;
        }

        public DateTime GetLastPressTime(Keys key)
        {
            return _activeKeys.TryGetValue(key, out var state) ? state.LastPressed : DateTime.MinValue;
        }

        private void LogError(string message)
        {
            DebugWindow.LogError($"[KeyHandler] {message}");
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                if (disposing)
                {
                    try
                    {
                        ReleaseAll();
                    }
                    catch (Exception ex)
                    {
                        LogError($"Error disposing: {ex.Message}");
                    }
                }
                _isDisposed = true;
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        ~KeyHandler()
        {
            Dispose(false);
        }
    }
}
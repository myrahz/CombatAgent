using CombatAgent.Core.Combat.Skills;
using CombatAgent.Core.Combat.State;
using CombatAgent.Features.Targeting.EntityInformation;
using CombatAgent.Features.Input;
using ExileCore2;
using System;
using CombatAgent.Settings;
using System.Numerics;
using CombatAgent.Features.Rendering;
using CombatAgent.Core.Events;
using CombatAgent.Core.Events.Events;

namespace CombatAgent.Core.Combat
{
    public abstract class RoutineBase : IRoutine
    {
        protected readonly GameController GameController;
        protected readonly SkillMonitor SkillMonitor;
        protected readonly SkillHandler SkillHandler;
        protected readonly KeyHandler KeyHandler;
        protected readonly StateCoordinator StateCoordinator;
        protected readonly ICombatRenderer CombatRenderer;
        protected EntityInfo CurrentTarget;
        protected bool IsInitialized;
        protected bool IsDisposed;

        public string Name { get; }
        public bool CanExecute => ValidateExecutionState();
        public RoutineState State => StateCoordinator.CurrentState;

        protected RoutineBase(string name, GameController gameController)
        {
            Name = name;
            GameController = gameController;

            SkillMonitor = new SkillMonitor();
            SkillHandler = new SkillHandler(gameController);
            KeyHandler = new KeyHandler();
            StateCoordinator = new StateCoordinator();
            CombatRenderer = new CombatRenderer(gameController);

            SubscribeToEvents();
        }

        private void SubscribeToEvents()
        {
            var eventBus = EventBus.Instance;
            eventBus.Subscribe<AreaChangeEvent>(HandleAreaChange);
            eventBus.Subscribe<TickEvent>(HandleTick);
            eventBus.Subscribe<TargetChangedEvent>(HandleTargetChanged);
            eventBus.Subscribe<SkillsRefreshEvent>(HandleSkillsRefresh);
        }

        public virtual bool Initialize()
        {
            if (IsDisposed)
                return false;

            try
            {
                if (!ValidateGameState())
                    return false;

                InitializeSkills();
                IsInitialized = true;
                return true;
            }
            catch (Exception ex)
            {
                LogError($"Failed to initialize routine: {ex.Message}");
                return false;
            }
        }

        protected virtual void HandleAreaChange(AreaChangeEvent evt)
        {
            if (IsDisposed) return;

            try
            {
                Stop();
                InitializeSkills();
                StateCoordinator.Reset();
            }
            catch (Exception ex)
            {
                LogError($"Error handling area change: {ex.Message}");
            }
        }

        protected virtual void HandleTick(TickEvent evt)
        {
            if (!CanExecute || IsDisposed) return;

            // Release any click-mode key whose press window has elapsed.
            SkillHandler.ProcessPendingInput();
            try
            {
                if (evt.IsActive)
                {
                    StateCoordinator.SetState(RoutineState.Active);
                    OnTickActive();
                }
                else
                {
                    StateCoordinator.SetState(RoutineState.Idle);
                    Stop();
                }
            }
            catch (Exception ex)
            {
                LogError($"Error handling tick: {ex.Message}");
                Stop();
                StateCoordinator.SetError(ex);
            }
        }
        // Raised by CombatAgent while the skills panel is open and once when it closes.
        // Deliberately calls RefreshSkills() and not InitializeSkills(): a routine's
        // InitializeSkills also reloads its rule profile from disk, which would fight the
        // settings UI while the user is editing and would run several times a second here.
        private void HandleSkillsRefresh(SkillsRefreshEvent evt)
        {
            if (IsDisposed) return;

            try
            {
                RefreshSkills(evt.Final ? "skills panel closed" : null);
            }
            catch (Exception ex)
            {
                LogError($"Error refreshing skills: {ex.Message}");
            }
        }

        // Re-reads the skill bar only. Safe to call repeatedly: SkillHandler.Initialize
        // keeps the existing table when the bar cannot be read, and rewrites the settings
        // list only when the set of skills actually changed.
        protected virtual void RefreshSkills(string logReason = null)
        {
            SkillHandler.Initialize(logReason);
        }

        protected virtual void OnTickActive() { }

        protected virtual void HandleTargetChanged(TargetChangedEvent evt)
        {
            if (IsDisposed) return;

            try
            {
                CurrentTarget = evt.NewTarget;
                OnTargetChanged(evt.OldTarget, evt.NewTarget);
            }
            catch (Exception ex)
            {
                LogError($"Error handling target change: {ex.Message}");
                Stop();
            }
        }

        protected virtual void OnCombatStart() { }
        protected virtual void OnCombatEnd() { }
        protected virtual void OnTargetChanged(EntityInfo oldTarget, EntityInfo newTarget) { }
        protected virtual void InitializeSkills() { }

        protected bool IsCursorOnTarget(EntityInfo target)
        {
            var cursorPos = ExileCore2.Input.MousePosition;
            var targetPos = GameController.IngameState.Camera.WorldToScreen(target.Pos);

            return Vector2.Distance(cursorPos, targetPos) <= CombatAgent.Instance.Settings.Combat.CombatRange.Value;
        }

        protected bool ValidateExecutionState()
        {
            if (!IsInitialized || IsDisposed)
                return false;

            return ValidateGameState();
        }

        protected virtual bool ValidateGameState()
        {
            return GameController != null &&
                   GameController.Game.IngameState?.Data != null &&
                   GameController.Game.IngameState.IngameUi != null &&
                   GameController.Player != null;
        }

        protected virtual bool ValidateTarget()
        {
            return CurrentTarget != null &&
                   CurrentTarget.IsValid &&
                   CurrentTarget.IsAlive &&
                   !CurrentTarget.IsHidden;
        }

        protected void LogError(string message)
        {
            DebugWindow.LogError($"[{Name}] {message}");
        }

        public virtual void Stop()
        {
            if (IsDisposed) return;

            try
            {
                KeyHandler.ReleaseAll();
                StateCoordinator.Reset();
                CurrentTarget = null;
            }
            catch (Exception ex)
            {
                LogError($"Error stopping routine: {ex.Message}");
            }
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!IsDisposed)
            {
                if (disposing)
                {
                    try
                    {
                        Stop();
                        KeyHandler.Dispose();
                        SkillMonitor.Reset();
                        CombatRenderer.Clear();

                        var eventBus = EventBus.Instance;
                        eventBus.Unsubscribe<AreaChangeEvent>(HandleAreaChange);
                        eventBus.Unsubscribe<TickEvent>(HandleTick);
                        eventBus.Unsubscribe<TargetChangedEvent>(HandleTargetChanged);
                        eventBus.Unsubscribe<SkillsRefreshEvent>(HandleSkillsRefresh);
                    }
                    catch (Exception ex)
                    {
                        LogError($"Error disposing routine: {ex.Message}");
                    }
                }
                IsDisposed = true;
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        ~RoutineBase()
        {
            Dispose(false);
        }
    }
}
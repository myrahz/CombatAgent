using ExileCore2;
using CombatAgent.Core.Combat;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Core.Combat.State;
using CombatAgent.Features.Targeting.EntityInformation;
using CombatAgent.Settings;
using CombatAgent.Features.Targeting;
using CombatAgent.Features.Targeting.Priority;
using CombatAgent.Routines.WyvernMonkLeveling.Strategy;
using CombatAgent.Utils;
using CombatAgent.Core.Events;
using CombatAgent.Core.Events.Events;
using System;
using System.Linq;
using System.Numerics;
using ExileCore2.PoEMemory.Components;

namespace CombatAgent.Routines.WyvernDruidLeveling
{
    public class WyvernMonkLeveling : OrbWalkingRoutineBase
    {
        private readonly TargetSelector _targetSelector;
        private readonly SkillPriority _skillPriority;
        private readonly LineOfSight _lineOfSight;

        private string _activeCastSkill = null;
        private bool _animationStarted = false;
        private long _pressTimestamp = 0;
        private const long ANIMATION_START_WAIT_MS = 100;

        public WyvernMonkLeveling(GameController gameController)
            : base("WyvernMonkLeveling", gameController)
        {
            _lineOfSight = new LineOfSight(gameController);
            var entityScanner = new EntityScanner(gameController, _lineOfSight);
            var priorityCalculator = new PriorityCalculator(gameController);

            _targetSelector = new TargetSelector(
                gameController,
                entityScanner,
                priorityCalculator,
                _lineOfSight
            );

            _targetSelector.Configure();
            _skillPriority = new SkillPriority(gameController);

            var eventBus = EventBus.Instance;
            eventBus.Subscribe<RenderEvent>(HandleRender);
        }

        protected override void InitializeSkills()
        {
            try
            {
                SkillHandler.Initialize();
                StateCoordinator.SetState(RoutineState.Idle);
            }
            catch (Exception ex)
            {
                LogError($"Error initializing skills: {ex.Message}");
                StateCoordinator.SetError(ex);
            }
        }

        protected override EntityInfo GetTarget()
        {
            _targetSelector.Update();
            var target = _targetSelector.GetCurrentTarget();
            return target != null ? new EntityInfo(target, GameController) : null;
        }

        protected override void ExecuteCombatTick()
        {
            if (CurrentTarget == null)
            {
                SkillHandler.ReleaseAllSkills();
                _activeCastSkill = null;
                _animationStarted = false;
                return;
            }

            // Wait for the current cast to complete before re-evaluating priority.
            if (_activeCastSkill != null)
            {
                var casting = SkillHandler.GetAllSkills().FirstOrDefault(s => s.Name == _activeCastSkill);
                if (casting != null)
                {
                    if (!casting.CanUse)
                    {
                        _animationStarted = true;
                        return;
                    }
                    // Skill is ready: if animation was seen, cast is done.
                    // If animation never started, wait up to ANIMATION_START_WAIT_MS before giving up
                    // (handles instant-cast skills that never lock CanUse).
                    if (!_animationStarted && Environment.TickCount64 - _pressTimestamp < ANIMATION_START_WAIT_MS)
                        return;
                }
                _activeCastSkill = null;
                _animationStarted = false;
            }

            var nextSkill = _skillPriority.GetNextSkill(
                CurrentTarget,
                SkillHandler.GetAllSkills(),
                SkillMonitor);

            SkillHandler.ReleaseAllSkills();

            if (nextSkill != null)
            {
                var screenPos = CurrentTarget.ScreenPos;
                if (screenPos != Vector2.Zero)
                {
                    ExileCore2.Input.SetCursorPos(screenPos);

                    if (IsCursorOnTarget(CurrentTarget))
                    {
                        CombatRenderer.LastSkillUsed = nextSkill.Name;
                        SkillMonitor.TrackUse(nextSkill);
                        SkillHandler.UseSkill(nextSkill.Name);
                        _activeCastSkill = nextSkill.Name;
                        _animationStarted = false;
                        _pressTimestamp = Environment.TickCount64;
                    }
                }
            }
        }

        private void HandleRender(RenderEvent evt)
        {
            if (!CombatAgent.Instance.Settings.Render.EnableRendering) return;

            try
            {
                CombatRenderer.Render(evt.Graphics, CurrentTarget, StateCoordinator.CurrentState);
            }
            catch (Exception ex)
            {
                LogError($"Error in render: {ex.Message}");
            }
        }

        protected override void HandleAreaChange(AreaChangeEvent evt)
        {
            _targetSelector?.Clear();
            StateCoordinator.Reset();
            base.HandleAreaChange(evt);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                var eventBus = EventBus.Instance;
                eventBus.Unsubscribe<RenderEvent>(HandleRender);
                _targetSelector?.Clear();
            }
            base.Dispose(disposing);
        }
    }
}
using ExileCore2;
using CombatAgent.Core.Combat;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Core.Combat.State;
using CombatAgent.Features.Targeting.EntityInformation;
using CombatAgent.Settings;
using CombatAgent.Features.Targeting;
using CombatAgent.Features.Targeting.Priority;
using CombatAgent.Routines.LightningArrow.Strategy;
using CombatAgent.Utils;
using CombatAgent.Core.Events;
using CombatAgent.Core.Events.Events;
using System;
using System.Numerics;

namespace CombatAgent.Routines.LightningArrow
{
    public class LightningArrowRoutine : OrbWalkingRoutineBase
    {
        private readonly TargetSelector _targetSelector;
        private readonly SkillPriority _skillPriority;
        private readonly LineOfSight _lineOfSight;
        private string _lastUsedSkillName = null;
        public LightningArrowRoutine(GameController gameController)
            : base("Lightning Arrow", gameController)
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
            if (CurrentTarget == null) return;



            var nextSkill = _skillPriority.GetNextSkill(
                CurrentTarget,
                SkillHandler.GetAllSkills(),
                SkillMonitor);

            if (nextSkill != null)
            {
                var screenPos = CurrentTarget.ScreenPos;
                if (screenPos != Vector2.Zero)
                {
                    ExileCore2.Input.SetCursorPos(screenPos);

                    if (IsCursorOnTarget(CurrentTarget))
                    {
                        // Only release held keys when switching to a different skill.
                        // Releasing every tick would interrupt casts and cause kicked-out-of-cast issues.
                        if (nextSkill.Name != _lastUsedSkillName)
                        {
                            SkillHandler.ReleaseAllSkills();
                            _lastUsedSkillName = nextSkill.Name;
                        }
                        CombatRenderer.LastSkillUsed = nextSkill.Name;
                        SkillMonitor.TrackUse(nextSkill);
                        SkillHandler.UseSkill(nextSkill.Name);
                    }
                }
            }
            else
            {
                // No skill selected — release everything and reset tracking
                SkillHandler.ReleaseAllSkills();
                _lastUsedSkillName = null;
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
            _lastUsedSkillName = null;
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
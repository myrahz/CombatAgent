using ExileCore2;
using CombatAgent.Core.Combat;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Core.Combat.State;
using CombatAgent.Features.Targeting.EntityInformation;
using CombatAgent.Settings;
using CombatAgent.Features.Targeting;
using CombatAgent.Features.Targeting.Priority;
using CombatAgent.Routines.WyvernDruidLeveling.Strategy;
using CombatAgent.Utils;
using CombatAgent.Core.Events;
using CombatAgent.Core.Events.Events;
using System;
using System.Numerics;
using ExileCore2.PoEMemory.Components;

namespace CombatAgent.Routines.WyvernDruidLeveling
{
    public class WyvernDruidLeveling : OrbWalkingRoutineBase
    {
        private readonly TargetSelector _targetSelector;
        private readonly SkillPriority _skillPriority;
        private readonly LineOfSight _lineOfSight;
        private GameController _gameController;

        public WyvernDruidLeveling(GameController gameController)
            : base("WyvernDruidLeveling", gameController)
        {
            _lineOfSight = new LineOfSight(gameController);
            _gameController = gameController;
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
                var player = _gameController.Player;
                var screenPos = CurrentTarget.ScreenPos;
                var playerPos = GameController.IngameState.Camera.WorldToScreen(player.Pos);
                Vector2 interpolatedPosition = Vector2.Lerp(playerPos, screenPos, 0.6f);

                float offset = 80f; // desired backward offset
                Vector2 adjusted = interpolatedPosition;

                Vector2 directionToPlayer = playerPos - interpolatedPosition;
                float distToPlayer = directionToPlayer.Length();

                if (distToPlayer > 0.01f)
                {
                    Vector2 dirNorm = directionToPlayer / distToPlayer;

                    // If the offset would go PAST the player, clamp to playerPos
                    if (offset >= distToPlayer)
                    {
                        adjusted = playerPos; // clamp
                    }
                    else
                    {
                        adjusted = interpolatedPosition + dirNorm * offset;
                    }
                }


                if (screenPos != Vector2.Zero)
                {
                    Vector2 posToUseSkill =
                     (nextSkill.Name == "ExplosiveGrenadePlayer" || nextSkill.Name == "ToxicGrenadePlayer" || nextSkill.Name == "OilGrenadePlayer")
                     ? adjusted
                     : screenPos;



                    ExileCore2.Input.SetCursorPos(posToUseSkill);

                    if (IsCursorOnTarget(CurrentTarget))
                    {
                        SkillMonitor.TrackUse(nextSkill);
                        SkillHandler.UseSkill(nextSkill.Name);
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
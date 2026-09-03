using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Combat;
using CombatAgent.Core.Combat.Context;
using CombatAgent.Core.Combat.Rules;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Core.Events;
using CombatAgent.Core.Events.Events;
using CombatAgent.Features.Targeting;
using CombatAgent.Features.Targeting.EntityInformation;
using CombatAgent.Features.Targeting.Priority;
using CombatAgent.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;

namespace CombatAgent.Routines.Generic
{
    // Generic no-code routine driven by JSON profiles loaded into ContentNode<RuleGroup>.
    // Select a profile from the dropdown; rules become editable in the settings panel;
    // changes are auto-saved back to the original JSON file every few seconds.
    public class RuleBasedRoutine : OrbWalkingRoutineBase
    {
        private readonly TargetSelector _targetSelector;
        private readonly CombatContextBuilder _contextBuilder;
        private readonly RuleEvaluator _ruleEvaluator;
        private readonly ProfileManager _profileManager;
        private readonly LineOfSight _lineOfSight;

        private CombatContext _combatContext;
        private string _currentAreaName;

        // Profile tracking
        private string _loadedProfileName;
        private string _lastSavedJson;
        private long _lastAutoSaveMs;
        private const long AUTO_SAVE_INTERVAL_MS = 5_000;

        // Cast state machine.
        //
        // The only thing this is for is not stomping a cast that has not started yet: the
        // press has to survive long enough for the game to register it, because switching
        // skills calls ReleaseAllSkills() and would pull the key back up first.
        //
        // "Has the cast started" is read off the player's own action flags, NOT off the
        // cast skill's CanUse. CanUse is false for every reason a skill cannot fire -
        // cooldown, no charges, no mana, a pending reload - so gating on it meant that
        // firing a charge-based skill (a grenade) parked the whole rotation for up to a
        // second and a half waiting for that charge to come back, while other skills that
        // were ready the entire time never got evaluated.
        private string _activeCastSkill;
        private bool _animationStarted;
        private long _pressTimestamp;

        // Phase 1 ceiling: how long to let a press prove itself before assuming it did not
        // take and going back to the rules. This is input-registration latency (a few frames
        // plus the action appearing in Actor.Action), not animation length. It used to be
        // 100 ms and was spent unconditionally after every single cast, which capped the
        // rotation at ~9 actions/second on skills whose CanUse never dropped.
        private const long ANIMATION_START_WAIT_MS = 40;

        // Phase 2 ceiling: waiting for an observed animation to finish. Sized to cover one
        // slow cast, not a run of auto-repeats; past this the rotation is handed back so a
        // higher-priority rule can preempt. Raise it if a genuinely slow skill is being cut
        // off mid-animation, lower it for snappier priority switching.
        private const long CAST_ANIMATION_MAX_MS = 400;

        // Both phases are bounded above, so the longest a cast can hold the rotation is
        // CAST_ANIMATION_MAX_MS. There is deliberately no separate wedge timeout any more -
        // the old one existed because gating on CanUse could park the routine indefinitely,
        // and nothing here can do that.

        // Active rules for the current tick, built once in GetTarget() and reused by
        // ExecuteCombatTick(). Sorted by descending priority at build time.
        private readonly List<SkillRule> _activeRules = new();

        // Reused across candidates during the targeting weight pass so the bonus lambda
        // does not allocate a RuleState per entity per tick.
        private RuleState _bonusState;

        // The skill name whose key is currently held down.
        // When the same skill wins two consecutive ticks, we skip ReleaseAllSkills()
        // so channeling skills are never interrupted by the tick cycle.
        private string _heldSkill;

        // Sticky target: hold the last valid entity for up to TARGET_GRACE_MS so that
        // brief entity-state flickers (IsAlive/IsTargetable between attacks) don't drop
        // combat and trigger EndCombat() between consecutive casts.
        private Entity _lastKnownTarget;
        private long _lastKnownTargetMs;
        private const long TARGET_GRACE_MS = 300;

        public RuleBasedRoutine(GameController gameController)
            : base("RuleBasedRoutine", gameController)
        {
            _lineOfSight = new LineOfSight(gameController);
            var entityScanner = new EntityScanner(gameController, _lineOfSight);
            var priorityCalculator = new PriorityCalculator(gameController);

            _targetSelector = new TargetSelector(
                gameController, entityScanner, priorityCalculator, _lineOfSight);
            _targetSelector.Configure();

            var profilesDir = Path.Combine(
                Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".",
                "Profiles");

            _profileManager = new ProfileManager(profilesDir);
            _contextBuilder = new CombatContextBuilder(gameController, _targetSelector);
            _ruleEvaluator = new RuleEvaluator();

            // Subscribed once here, not in InitializeSkills(). InitializeSkills runs on
            // every area change, so subscribing there stacked a new handler per zone and
            // every later profile selection replayed ForceSave + LoadProfile once per
            // accumulated handler - synchronous disk I/O on the render thread.
            var rules = CombatAgent.Instance?.Settings?.Rules;
            if (rules != null)
                rules.ActiveProfile.OnValueSelected += OnProfileSelected;

            EventBus.Instance.Subscribe<RenderEvent>(HandleRender);
        }

        protected override void InitializeSkills()
        {
            try
            {
                SkillHandler.Initialize();
                RefreshProfileList();

                var rules = CombatAgent.Instance?.Settings?.Rules;
                if (rules != null)
                {
                    // OnValueSelected is wired up in the constructor - see the note there.

                    // Load whatever profile is already selected
                    if (!string.IsNullOrEmpty(rules.ActiveProfile.Value))
                        LoadProfile(rules.ActiveProfile.Value);
                }

                StateCoordinator.SetState(Core.Combat.State.RoutineState.Idle);
            }
            catch (Exception ex)
            {
                LogError($"InitializeSkills: {ex.Message}");
                StateCoordinator.SetError(ex);
            }
        }

        private void OnProfileSelected(string profileName)
        {
            if (!string.IsNullOrEmpty(_loadedProfileName))
                ForceSave();
            LoadProfile(profileName);
        }

        private void LoadProfile(string name)
        {
            var ruleGroups = CombatAgent.Instance?.Settings?.Rules?.RuleGroups;
            if (ruleGroups == null || string.IsNullOrEmpty(name)) return;
            _lastSavedJson = _profileManager.Load(name, ruleGroups);
            _loadedProfileName = name;
            _lastAutoSaveMs = Environment.TickCount64;
        }

        protected override EntityInfo GetTarget()
        {
            AutoSaveIfChanged();

            var skills = SkillHandler.GetAllSkills();

            // Built once per tick. This used to run twice - again inside
            // ExecuteCombatTick - allocating two LINQ lists per tick.
            RebuildActiveRules();

            _combatContext = _contextBuilder.Build(skills);
            if (_combatContext == null) return null;

            var hasBonusRule = false;
            foreach (var rule in _activeRules)
            {
                if (rule.TargetWeightBonus.Value > 0f) { hasBonusRule = true; break; }
            }

            if (hasBonusRule)
            {
                var rules = _activeRules;
                _bonusState = new RuleState(_combatContext);
                var state = _bonusState;

                _targetSelector.SetRuleWeightBonus(candidate =>
                {
                    float bonus = 0f;
                    state.SetTargetOverride(candidate);
                    foreach (var rule in rules)
                    {
                        if (rule.TargetWeightBonus.Value <= 0f) continue;
                        if (rule.TryEvaluate(state, out bool met) && met)
                            bonus += rule.TargetWeightBonus.Value;
                    }
                    return bonus;
                });
            }

            _targetSelector.Update();
            _targetSelector.SetRuleWeightBonus(null);

            _combatContext.LogicalTarget = _targetSelector.GetCurrentTarget();

            // Sticky-target grace period: if the selector just dropped the target due to a
            // brief entity-state flicker (common between attack animations), keep the last
            // known entity for TARGET_GRACE_MS so EndCombat() isn't triggered mid-rotation.
            if (_combatContext.LogicalTarget == null && _lastKnownTarget != null)
            {
                if (Environment.TickCount64 - _lastKnownTargetMs < TARGET_GRACE_MS)
                {
                    try
                    {
                        if (_lastKnownTarget.IsValid && _lastKnownTarget.IsAlive)
                            _combatContext.LogicalTarget = _lastKnownTarget;
                    }
                    catch { }
                }
            }

            if (_combatContext.LogicalTarget != null)
            {
                _lastKnownTarget = _combatContext.LogicalTarget;
                _lastKnownTargetMs = Environment.TickCount64;
            }

            return _combatContext.LogicalTarget != null
                ? new EntityInfo(_combatContext.LogicalTarget, GameController)
                : null;
        }

        protected override void ExecuteCombatTick()
        {
            if (CurrentTarget == null || _combatContext == null)
            {
                SkillHandler.ReleaseAllSkills();
                _activeCastSkill = null;
                _animationStarted = false;
                _heldSkill = null;
                return;
            }

            // A cast is only allowed to hold the rotation up while it is genuinely still
            // going. Once it is done - or once it turns out the press never took - control
            // falls straight through to the rules below.
            if (_activeCastSkill != null && !IsFreeToCast())
                return;

            var customModes = CombatAgent.Instance?.Settings?.Rules?.CustomTargetModes?.Content;
            var result = _ruleEvaluator.Evaluate(_combatContext, _activeRules, SkillHandler.GetAllSkills(), customModes);

            var nextSkill = result?.rule.SkillName.Value;

            // Only release held keys when switching to a different skill (or no skill).
            // Keeping the same key held across ticks lets channeling skills run uninterrupted.
            if (nextSkill != _heldSkill)
            {
                SkillHandler.ReleaseAllSkills();
                _heldSkill = null;
            }

            if (result == null) return;

            var aimScreenPos = GameController.IngameState.Camera.WorldToScreen(result.Value.aimTarget.Pos);
            if (aimScreenPos == Vector2.Zero) return;

            var screenPos = ApplyAimOffset(aimScreenPos, result.Value.rule);

            ExileCore2.Input.SetCursorPos(screenPos);

            float tolerance = CombatAgent.Instance.Settings.Combat.CombatRange.Value;
            if (Vector2.Distance(ExileCore2.Input.MousePosition, screenPos) > tolerance) return;

            var skillName = result.Value.rule.SkillName.Value;
            var skill = SkillHandler.GetAllSkills().FirstOrDefault(s => s.Name == skillName);
            if (skill == null) return;

            CombatRenderer.LastSkillUsed = skillName;
            SkillMonitor.TrackUse(skill);
            SkillHandler.UseSkill(skillName);
            _combatContext?.CastTracker?.Record(result.Value.aimTarget, skillName);
            _heldSkill = skillName;
            _activeCastSkill = skillName;
            _animationStarted = false;
            _pressTimestamp = Environment.TickCount64;
        }

        // Advances the cast state machine and reports whether the routine may pick a skill
        // this tick. Clears _activeCastSkill on every path that returns true, so a caller
        // that gets true is free to evaluate the rules and press a key.
        //
        // Only ever consults the *player's* action state, never the cast skill's CanUse -
        // see the note on _activeCastSkill for why that distinction is the whole point.
        private bool IsFreeToCast()
        {
            var elapsed = Environment.TickCount64 - _pressTimestamp;
            var acting = IsPlayerUsingAbility();

            if (!_animationStarted)
            {
                // The press landed - hand the animation the rest of its time.
                if (acting)
                {
                    _animationStarted = true;
                    return false;
                }

                // Nothing happening yet. Give the keypress a few frames to register.
                if (elapsed < ANIMATION_START_WAIT_MS)
                    return false;

                // It never took (skill went on cooldown, target moved out of range, the
                // key was swallowed). Re-evaluate instead of sitting on it.
                _activeCastSkill = null;
                return true;
            }

            // Animation was observed to start; wait for it to end - but only for about as
            // long as one animation can plausibly take.
            //
            // The key stays held down between ticks (see _heldSkill), so the game
            // auto-repeats the skill and UsingAbility can stay set continuously for as long
            // as the rotation keeps picking it. Waiting on the flag alone would sit here for
            // the whole repeat streak and a higher-priority rule could not preempt. The
            // character is attacking the whole time, so that is not dead air - but it is a
            // stall in reaction time, and it is the same shape of mistake as gating on
            // CanUse was.
            if (acting && elapsed < CAST_ANIMATION_MAX_MS)
                return false;

            _activeCastSkill = null;
            _animationStarted = false;
            return true;
        }

        // True while the player is mid-ability. Failing closed (false) on any read problem
        // is deliberate: it degrades the whole machine to a flat ANIMATION_START_WAIT_MS
        // pause between casts rather than holding the rotation on a flag it cannot read.
        private bool IsPlayerUsingAbility()
        {
            try
            {
                var player = GameController?.Player;
                if (player == null) return false;
                if (!player.TryGetComponent<Actor>(out var actor)) return false;
                return actor.Action.HasFlag(ActionFlags.UsingAbility);
            }
            catch { return false; }
        }

        // Shifts the aim point along the player->target screen line for skills that should land
        // short of the target - thrown grenades, which travel past whatever the cursor sits on.
        // AimLerp picks a point on that line, AimPullback then steps back toward the player,
        // clamping at the player rather than overshooting past them.
        //
        // The convergence check in ExecuteCombatTick measures against the point returned here,
        // not against the target, so a large offset does not suppress its own cast.
        private Vector2 ApplyAimOffset(Vector2 targetScreenPos, SkillRule rule)
        {
            float lerp = rule.AimLerp.Value;
            float pullback = rule.AimPullback.Value;

            if (lerp >= 1f && pullback <= 0f) return targetScreenPos;

            var player = GameController.Player;
            if (player == null) return targetScreenPos;

            var playerScreenPos = GameController.IngameState.Camera.WorldToScreen(player.Pos);
            if (playerScreenPos == Vector2.Zero) return targetScreenPos;

            var pos = Vector2.Lerp(playerScreenPos, targetScreenPos, lerp);
            if (pullback <= 0f) return pos;

            var toPlayer = playerScreenPos - pos;
            float distToPlayer = toPlayer.Length();
            if (distToPlayer <= 0.01f) return pos;

            return pullback >= distToPlayer
                ? playerScreenPos
                : pos + (toPlayer / distToPlayer) * pullback;
        }

        // ---- profile management ----

        private void RefreshProfileList()
        {
            var rules = CombatAgent.Instance?.Settings?.Rules;
            if (rules == null) return;

            var names = _profileManager.GetProfileNames();
            rules.ActiveProfile.Values = names;

            if (!names.Contains(rules.ActiveProfile.Value))
                rules.ActiveProfile.Value = names.FirstOrDefault() ?? string.Empty;
        }

        private void AutoSaveIfChanged()
        {
            if (string.IsNullOrEmpty(_loadedProfileName)) return;
            if (Environment.TickCount64 - _lastAutoSaveMs < AUTO_SAVE_INTERVAL_MS) return;

            _lastAutoSaveMs = Environment.TickCount64;

            var ruleGroups = CombatAgent.Instance?.Settings?.Rules?.RuleGroups;
            if (ruleGroups == null) return;

            var current = _profileManager.Serialize(_loadedProfileName, ruleGroups);
            if (current == _lastSavedJson) return;

            _lastSavedJson = _profileManager.Save(_loadedProfileName, ruleGroups);
        }

        private void ForceSave()
        {
            var ruleGroups = CombatAgent.Instance?.Settings?.Rules?.RuleGroups;
            if (ruleGroups == null || string.IsNullOrEmpty(_loadedProfileName)) return;
            _lastSavedJson = _profileManager.Save(_loadedProfileName, ruleGroups);
        }

        // ---- helpers ----

        // Rebuilds _activeRules for this tick, sorted by descending priority so that
        // RuleEvaluator does not have to sort on every evaluation.
        private void RebuildActiveRules()
        {
            _activeRules.Clear();

            var groups = CombatAgent.Instance?.Settings?.Rules?.RuleGroups;
            if (groups == null) return;

            foreach (var group in groups.Content)
            {
                if (!group.Enabled.Value) continue;

                var locationFilter = group.LocationFilter.Value;
                if (!string.IsNullOrEmpty(locationFilter) &&
                    _currentAreaName?.Contains(locationFilter, StringComparison.OrdinalIgnoreCase) != true)
                    continue;

                foreach (var rule in group.Rules.Content)
                {
                    if (rule.Enabled.Value) _activeRules.Add(rule);
                }
            }

            _activeRules.Sort((a, b) => b.Priority.Value.CompareTo(a.Priority.Value));
        }

        private void HandleRender(RenderEvent evt)
        {
            if (!CombatAgent.Instance.Settings.Render.EnableRendering) return;
            try { CombatRenderer.Render(evt.Graphics, CurrentTarget, StateCoordinator.CurrentState); }
            catch (Exception ex) { LogError($"Render: {ex.Message}"); }
        }

        protected override void HandleAreaChange(AreaChangeEvent evt)
        {
            ForceSave(); // flush any pending edits before base.HandleAreaChange reloads from disk
            _currentAreaName = evt?.NewArea?.Name;
            _targetSelector?.Clear();
            _contextBuilder.ClearCastHistory();
            _lastKnownTarget = null;
            _heldSkill = null;
            _activeCastSkill = null;
            _animationStarted = false;
            _activeRules.Clear();
            StateCoordinator.Reset();
            _combatContext = null;
            base.HandleAreaChange(evt);
        }

        public override void Stop()
        {
            // Cast state is tick-local; leaving it set across a stop was another way for
            // the routine to come back wedged.
            _activeCastSkill = null;
            _animationStarted = false;
            _heldSkill = null;
            base.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ForceSave();
                var rules = CombatAgent.Instance?.Settings?.Rules;
                if (rules != null)
                    rules.ActiveProfile.OnValueSelected -= OnProfileSelected;
                EventBus.Instance.Unsubscribe<RenderEvent>(HandleRender);
                _targetSelector?.Clear();
            }
            base.Dispose(disposing);
        }
    }
}

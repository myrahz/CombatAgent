using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Events;
using CombatAgent.Core.Events.Events;
using CombatAgent.Utils;

namespace CombatAgent.Features.Targeting.EntityInformation
{
    public class EntityScanner
    {
        private readonly GameController _gameController;
        private readonly LineOfSight _lineOfSight;
        private readonly HashSet<Entity> _trackedEntities;
        private readonly Dictionary<Entity, float> _entityDistances;
        private readonly Dictionary<Entity, bool> _entityLineOfSight;
        private readonly Dictionary<Entity, DateTime> _lastSeenTimes;
        private readonly object _lock = new();

        private Vector2 _lastPlayerPosition;
        private float _maxScanRange;
        private DateTime _lastFullScan;

        public EntityScanner(GameController gameController, LineOfSight lineOfSight)
        {
            _gameController = gameController;
            _lineOfSight = lineOfSight;
            _trackedEntities = new HashSet<Entity>();
            _entityDistances = new Dictionary<Entity, float>();
            _entityLineOfSight = new Dictionary<Entity, bool>();
            _lastSeenTimes = new Dictionary<Entity, DateTime>();
            _maxScanRange = 100f;
            _lastFullScan = DateTime.MinValue;

            var eventBus = EventBus.Instance;
            eventBus.Subscribe<AreaChangeEvent>(HandleAreaChange);
        }

        private void HandleAreaChange(AreaChangeEvent evt)
        {
            Clear();
        }

        public void SetScanRange(float range)
        {
            _maxScanRange = range;
        }


        public void Scan()
        {
            if (_gameController?.Player == null) return;

            var currentTime = DateTime.UtcNow;
            var playerPosition = _gameController.Player.GridPos;

            if (ShouldPerformFullScan(playerPosition, currentTime))
            {
                PerformFullScan(playerPosition, currentTime);
                _lastPlayerPosition = playerPosition;
                _lastFullScan = currentTime;
            }
            else
            {
                UpdateTrackedEntities(playerPosition, currentTime);
            }

            CleanupStaleEntities(currentTime);
        }

        private bool ShouldPerformFullScan(Vector2 currentPlayerPos, DateTime currentTime)
        {
            if (_lastFullScan == DateTime.MinValue) return true;
            if ((currentTime - _lastFullScan).TotalMilliseconds > 100) return true;
            if (_lastPlayerPosition == Vector2.Zero) return true;
            return Vector2.Distance(_lastPlayerPosition, currentPlayerPos) > 10f;
        }

        private void PerformFullScan(Vector2 playerPosition, DateTime currentTime)
        {
            var validMonsters = _gameController.EntityListWrapper.ValidEntitiesByType[EntityType.Monster];
            var newEntities = new HashSet<Entity>();

            foreach (var entity in validMonsters)
            {
                if (!IsValidTarget(entity)) continue;

                var distance = Vector2.Distance(playerPosition, entity.GridPos);
                if (distance > _maxScanRange) continue;

                newEntities.Add(entity);
                UpdateEntityTracking(entity, distance, currentTime, playerPosition);
            }

            // Diff and swap under one lock. Reading _trackedEntities outside the lock
            // raced with UpdateTrackedEntities mutating it.
            List<Entity> removedEntities;
            lock (_lock)
            {
                removedEntities = _trackedEntities.Except(newEntities).ToList();
                _trackedEntities.Clear();
                _trackedEntities.UnionWith(newEntities);
            }

            foreach (var entity in removedEntities)
            {
                RemoveEntity(entity);
            }
        }

        private void UpdateTrackedEntities(Vector2 playerPosition, DateTime currentTime)
        {
            var invalidEntities = new List<Entity>();

            lock (_lock)
            {
                foreach (var entity in _trackedEntities)
                {
                    if (!IsEntityValid(entity))
                    {
                        invalidEntities.Add(entity);
                        continue;
                    }

                    var distance = Vector2.Distance(playerPosition, entity.GridPos);
                    UpdateEntityTracking(entity, distance, currentTime, playerPosition);
                }

                foreach (var entity in invalidEntities)
                {
                    RemoveEntity(entity);
                }
            }
        }

        private void UpdateEntityTracking(Entity entity, float distance, DateTime currentTime, Vector2 playerPosition)
        {
            bool isNewEntity = !_entityDistances.ContainsKey(entity);
            float? oldDistance = isNewEntity ? null : _entityDistances[entity];
            bool hadLineOfSight = _entityLineOfSight.TryGetValue(entity, out var previousLoS) ? previousLoS : false;

            var currentLoS = CheckLineOfSight(entity, playerPosition);

            lock (_lock)
            {
                _entityDistances[entity] = distance;
                _entityLineOfSight[entity] = currentLoS;
                _lastSeenTimes[entity] = currentTime;
            }

            if (isNewEntity)
            {
                EventBus.Instance.Publish(new EntityDiscoveredEvent
                {
                    Entity = entity,
                    Distance = distance
                });
            }
            else if (oldDistance.HasValue && (Math.Abs(oldDistance.Value - distance) > 5f || hadLineOfSight != currentLoS))
            {
                if (hadLineOfSight != currentLoS)
                {
                    EventBus.Instance.Publish(new TargetInLineOfSightEvent(
                        entity,
                        currentLoS,
                        entity.GridPos,
                        distance));
                }

                EventBus.Instance.Publish(new TargetStateChangedEvent(
                    entity,
                    entity.IsAlive,
                    entity.IsTargetable,
                    GetHealthPercentage(entity),
                    distance));
            }
        }

        private void RemoveEntity(Entity entity)
        {
            lock (_lock)
            {
                _trackedEntities.Remove(entity);
                _entityDistances.Remove(entity);
                _entityLineOfSight.Remove(entity);
                _lastSeenTimes.Remove(entity);
            }

            if (entity.GridPos != Vector2.Zero)
            {
                EventBus.Instance.Publish(new TargetLostEvent(
                    entity,
                    "Entity no longer valid",
                    entity.GridPos));
            }
        }

        private void CleanupStaleEntities(DateTime currentTime)
        {
            var staleEntities = new List<Entity>();

            lock (_lock)
            {
                foreach (var kvp in _lastSeenTimes)
                {
                    if ((currentTime - kvp.Value).TotalSeconds > 5)
                    {
                        staleEntities.Add(kvp.Key);
                    }
                }

                foreach (var entity in staleEntities)
                {
                    RemoveEntity(entity);
                }
            }
        }

        private bool IsValidTarget(Entity entity)
        {
            if (entity == null) return false;

            return entity.IsValid &&
                   entity.IsAlive &&
                   !entity.IsDead &&
                   entity.IsTargetable &&
                   !entity.IsHidden &&
                   entity.IsHostile &&
                   !IsImmuneToAllDamage(entity);
        }

        private bool IsEntityValid(Entity entity)
        {
            if (entity == null) return false;
            if (!entity.IsValid) return false;
            if (entity.Address == 0) return false;

            try
            {
                var pos = entity.GridPos;
                var isAlive = entity.IsAlive;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool IsImmuneToAllDamage(Entity entity)
        {
            if (!entity.Stats.TryGetValue(GameStat.CannotBeDamaged, out var value))
                return false;
            return value == 1;
        }

        private float GetHealthPercentage(Entity entity)
        {
            if (entity?.GetComponent<Life>() is not Life life)
                return 0f;
            return life.HPPercentage;
        }

        private bool CheckLineOfSight(Entity entity, Vector2 playerPos)
        {
            if (entity == null) return false;

            try
            {
                return _lineOfSight.HasLineOfSight(playerPos, entity.GridPos);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public IEnumerable<Entity> GetEntitiesInRange(float range)
        {
            var results = new List<Entity>();
            GetEntitiesInRange(range, results);
            return results;
        }

        // Fills a caller-owned buffer instead of allocating. The targeting loop calls this
        // every tick, so the allocation showed up as steady GC pressure.
        public void GetEntitiesInRange(float range, List<Entity> buffer)
        {
            buffer.Clear();

            lock (_lock)
            {
                foreach (var kvp in _entityDistances)
                {
                    if (kvp.Value <= range)
                        buffer.Add(kvp.Key);
                }
            }
        }

        public float? GetEntityDistance(Entity entity)
        {
            lock (_lock)
            {
                return _entityDistances.TryGetValue(entity, out float distance) ? distance : null;
            }
        }

        public bool? GetEntityLineOfSight(Entity entity)
        {
            lock (_lock)
            {
                return _entityLineOfSight.TryGetValue(entity, out bool los) ? los : null;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _trackedEntities.Clear();
                _entityDistances.Clear();
                _entityLineOfSight.Clear();
                _lastSeenTimes.Clear();
                _lastPlayerPosition = Vector2.Zero;
                _lastFullScan = DateTime.MinValue;
            }
        }
    }
}
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore2;
using ExileCore2.PoEMemory.MemoryObjects;
using CombatAgent.Core.Events;
using CombatAgent.Features.Targeting.Density;
using CombatAgent.Features.Targeting.EntityInformation;
using CombatAgent.Utils;

namespace CombatAgent.Features.Targeting.Density
{
    public class DensityAnalyzer
    {
        private readonly GameController _gameController;
        private readonly LineOfSight _lineOfSight;
        private readonly EntityScanner _entityScanner;
        private readonly Dictionary<Vector2, DensityInfo> _densityClusters;
        private readonly object _lock = new();

        private float _maxRadius = 50f;
        private float _minEntities = 3;
        private bool _requireLineOfSight;
        private DateTime _lastUpdate;

        public DensityAnalyzer(GameController gameController, LineOfSight lineOfSight, EntityScanner entityScanner)
        {
            _gameController = gameController;
            _lineOfSight = lineOfSight;
            _entityScanner = entityScanner;
            _densityClusters = new Dictionary<Vector2, DensityInfo>();
            _lastUpdate = DateTime.MinValue;
        }

        public void Configure(float maxRadius, float minEntities, bool requireLineOfSight)
        {
            _maxRadius = maxRadius;
            _minEntities = minEntities;
            _requireLineOfSight = requireLineOfSight;
        }

        public void Update(IEnumerable<Entity> entities)
        {
            if (_gameController?.Player == null) return;

            var currentTime = DateTime.Now;
            if ((currentTime - _lastUpdate).TotalMilliseconds < 100) return;

            // Stamp before the work, not after. Setting this at the end of the try meant
            // any exception skipped it, so the 100 ms throttle disengaged and full
            // clustering re-ran every tick - exactly when things were already going wrong.
            _lastUpdate = currentTime;

            try
            {
                var playerPos = _gameController.Player.GridPos;
                var validEntities = FilterEntities(entities, playerPos);
                var clusters = FindDensityClusters(validEntities, playerPos);

                lock (_lock)
                {
                    _densityClusters.Clear();
                    foreach (var cluster in clusters)
                    {
                        _densityClusters[cluster.Center] = cluster;
                    }
                }

                // Publish density update event - Currently not used
                EventBus.Instance.Publish(new DensityUpdatedEvent
                {
                    Densities = clusters
                });
            }
            catch (Exception ex)
            {
                DebugWindow.LogError($"[DensityAnalyzer] Error updating densities: {ex.Message}");
            }
        }

        private IEnumerable<Entity> FilterEntities(IEnumerable<Entity> entities, Vector2 playerPos)
        {
            return entities.Where(entity =>
            {
                if (entity == null || !entity.IsValid) return false;
                if (!entity.IsAlive || entity.IsDead) return false;
                if (!entity.IsTargetable || entity.IsHidden) return false;

                var distance = Vector2.Distance(playerPos, entity.GridPos);
                if (distance > _maxRadius * 2) return false;

                if (_requireLineOfSight && !HasLineOfSight(playerPos, entity))
                    return false;

                return true;
            });
        }

        private List<DensityInfo> FindDensityClusters(IEnumerable<Entity> entities, Vector2 playerPos)
        {
            var remainingEntities = new HashSet<Entity>(entities);
            var clusters = new List<DensityInfo>();

            while (remainingEntities.Count > 0)
            {
                var seedEntity = remainingEntities.First();
                var clusterEntities = GetEntitiesInRange(seedEntity, remainingEntities);

                if (clusterEntities.Count >= _minEntities)
                {
                    var density = DensityInfo.Calculate(clusterEntities, _maxRadius, _minEntities);
                    if (density != null)
                    {
                        clusters.Add(density);
                    }
                }

                foreach (var entity in clusterEntities)
                {
                    remainingEntities.Remove(entity);
                }

                // Guarantee progress. The seed is normally in its own cluster at distance
                // zero, but a NaN GridPos from a torn read makes every comparison false,
                // so nothing was removed and this span forever on the render thread.
                remainingEntities.Remove(seedEntity);
            }

            return clusters.OrderByDescending(c => c.DensityScore).ToList();
        }

        private List<Entity> GetEntitiesInRange(Entity center, IEnumerable<Entity> entities)
        {
            var inRange = new List<Entity>();
            var centerPos = center.GridPos;

            foreach (var entity in entities)
            {
                var distance = Vector2.Distance(centerPos, entity.GridPos);
                if (distance <= _maxRadius)
                {
                    inRange.Add(entity);
                }
            }

            return inRange;
        }

        public DensityInfo GetDensityAtPosition(Vector2 position)
        {
            lock (_lock)
            {
                return _densityClusters.Values
                    .FirstOrDefault(d => d.ContainsPosition(position));
            }
        }

        public IEnumerable<DensityInfo> GetAllDensities()
        {
            lock (_lock)
            {
                return _densityClusters.Values.ToList();
            }
        }

        // Allocation-free membership test. The caller ran this per candidate entity via
        // GetAllDensities(), which built a fresh list of every cluster each time.
        public bool IsEntityInAnyCluster(Entity entity)
        {
            lock (_lock)
            {
                foreach (var cluster in _densityClusters.Values)
                {
                    if (cluster.ContainsEntity(entity)) return true;
                }
                return false;
            }
        }

        private bool HasLineOfSight(Vector2 playerPos, Entity entity)
        {
            var cached = _entityScanner?.GetEntityLineOfSight(entity);
            if (cached.HasValue) return cached.Value;

            return _lineOfSight.HasLineOfSight(playerPos, entity.GridPos);
        }

        public DensityInfo GetHighestDensity()
        {
            lock (_lock)
            {
                return _densityClusters.Values
                    .OrderByDescending(d => d.DensityScore)
                    .FirstOrDefault();
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _densityClusters.Clear();
                _lastUpdate = DateTime.MinValue;
            }
        }
    }
}
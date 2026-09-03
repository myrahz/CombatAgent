using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using ExileCore2;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Helpers;
using CombatAgent.Core.Events;
using CombatAgent.Core.Events.Events;
using Graphics = ExileCore2.Graphics;

namespace CombatAgent.Utils
{
    public class LineOfSight
    {
        // Terrain grid plus the dimensions it was built with, held together so the two can
        // never disagree. Published by a single reference swap; never mutated after that.
        private sealed class TerrainSnapshot
        {
            private readonly int[][] _data;
            private readonly int _width;
            private readonly int _height;

            public TerrainSnapshot(int[][] data, int width, int height)
            {
                _data = data;
                _width = width;
                _height = height;
            }

            public bool IsInBounds(int x, int y) =>
                x >= 0 && x < _width && y >= 0 && y < _height;

            // AreaDimensions.X can exceed the actual row length, so the row is bounds
            // checked too. Out of range reads as -1, which the ray walkers treat as
            // "nothing blocking" - the same as the previous out-of-bounds behaviour.
            public int GetValue(int x, int y)
            {
                if (!IsInBounds(x, y)) return -1;
                var row = _data[y];
                return (uint)x < (uint)row.Length ? row[x] : -1;
            }
        }

        private readonly GameController _gameController;
        private const int TARGET_LAYER_VALUE = 4;

        // Retry cadence when the terrain is not readable yet, and how often a persistent
        // failure is allowed to log.
        private const long TERRAIN_RETRY_MS = 250;
        private const long TERRAIN_LOG_INTERVAL_MS = 5_000;

        private volatile TerrainSnapshot _terrain;
        private long _lastLoadAttemptMs;
        private long _lastFailureLogMs;

        private readonly List<(Vector2 Pos, int Value)> _debugPoints = new();
        private readonly List<(Vector2 Start, Vector2 End, bool IsVisible)> _debugRays = new();
        private readonly HashSet<Vector2> _debugVisiblePoints = new();
        private float _lastObserverZ;

        // Mirrors Settings.Render.ShowTerrainDebug, refreshed once per rendered frame.
        // Read per traversed grid cell, so it must not walk the settings tree.
        private bool _traceEnabled;

        public LineOfSight(GameController gameController)
        {
            _gameController = gameController;

            var eventBus = EventBus.Instance;
            eventBus.Subscribe<AreaChangeEvent>(HandleAreaChange);
            eventBus.Subscribe<RenderEvent>(HandleRender);
        }

        private void HandleRender(RenderEvent evt)
        {
            if (!CombatAgent.Instance.Settings.Render.EnableRendering) return;

            var showTerrain = CombatAgent.Instance.Settings.Render.ShowTerrainDebug;
            _traceEnabled = showTerrain;

            if (!showTerrain) return;

            var terrain = _terrain;
            if (terrain == null) return;

            // Bound the trace set to one frame's worth of rays.
            _debugVisiblePoints.Clear();

            UpdateDebugGrid(terrain, _gameController.Player.GridPos);

            foreach (var (pos, value) in _debugPoints)
            {
                var worldPos = new Vector3(pos.GridToWorld(), _lastObserverZ);
                var screenPos = _gameController.IngameState.Camera.WorldToScreen(worldPos);

                Color color;
                if (_debugVisiblePoints.Contains(pos))
                {
                    color = Color.Yellow;
                }
                else
                {
                    color = value switch
                    {
                        0 => Color.FromArgb(128, Color.Green),    // Walkable
                        1 => Color.FromArgb(128, Color.Blue),     // Low obstacle
                        2 => Color.FromArgb(128, Color.Orange),   // Medium obstacle
                        3 => Color.FromArgb(128, Color.Red),      // High obstacle
                        4 => Color.FromArgb(128, Color.Purple),   // Blocking
                        5 => Color.FromArgb(128, Color.Black),    // Special
                        _ => Color.FromArgb(128, Color.Gray)      // Unknown
                    };
                }

                evt.Graphics.DrawText(
                    value.ToString(),
                    screenPos,
                    color,
                    FontAlign.Center
                );
            }
        }

        private void HandleAreaChange(AreaChangeEvent evt) => Invalidate();

        // Drops the cached terrain so the next query reloads it. The reload is lazy on
        // purpose: RawTerrainTargetingData is routinely not populated yet at the moment
        // AreaChange fires, and loading here would leave the plugin blind for the whole
        // zone with no way to recover.
        public void Invalidate()
        {
            _terrain = null;
            _lastLoadAttemptMs = 0;
            _debugPoints.Clear();
            _debugRays.Clear();
            _debugVisiblePoints.Clear();
        }

        // Returns true once a usable terrain grid is available. Retries on a timer while
        // the data is unreadable rather than giving up until the next area change.
        private bool EnsureTerrain(out TerrainSnapshot terrain)
        {
            terrain = _terrain;
            if (terrain != null) return true;

            var now = Environment.TickCount64;
            if (now - _lastLoadAttemptMs < TERRAIN_RETRY_MS) return false;
            _lastLoadAttemptMs = now;

            try
            {
                var data = _gameController?.IngameState?.Data;
                if (data == null) return false;

                var raw = data.RawTerrainTargetingData;
                var dims = data.AreaDimensions;
                if (raw == null || raw.Length == 0) return false;

                var width = (int)dims.X;
                var height = (int)dims.Y;
                if (width <= 0 || height <= 0) return false;

                // Build into a local. A half-populated array must never become visible:
                // rows left null would read as "in bounds" and then throw per cell,
                // which the callers swallow as "no line of sight" for every target.
                var copy = new int[raw.Length][];
                for (var y = 0; y < raw.Length; y++)
                {
                    var row = raw[y];
                    if (row == null) return false;

                    copy[y] = new int[row.Length];
                    Array.Copy(row, copy[y], row.Length);
                }

                // Clamp to what was actually copied so bounds and data always agree.
                if (height > copy.Length) height = copy.Length;

                terrain = new TerrainSnapshot(copy, width, height);
                _terrain = terrain;      // single atomic publish
                return true;
            }
            catch (Exception ex)
            {
                if (now - _lastFailureLogMs >= TERRAIN_LOG_INTERVAL_MS)
                {
                    _lastFailureLogMs = now;
                    DebugWindow.LogError($"[LineOfSight] Terrain load failed, retrying: {ex.Message}");
                }
                return false;
            }
        }

        private void UpdateDebugGrid(TerrainSnapshot terrain, Vector2 center)
        {
            _debugPoints.Clear();

            // Radius in grid cells. This rebuilds every rendered frame, so the cost is
            // (2*size+1)^2 per frame - at the old value of 200 that was ~160,000 cells and
            // a multi-megabyte list every frame, which froze the overlay outright.
            const int size = 40;

            for (var y = -size; y <= size; y++)
                for (var x = -size; x <= size; x++)
                {
                    if (x * x + y * y > size * size) continue;

                    var pos = new Vector2(center.X + x, center.Y + y);
                    var value = terrain.GetValue((int)pos.X, (int)pos.Y);
                    if (value >= 0) _debugPoints.Add((pos, value));
                }

            _lastObserverZ = _gameController.IngameState.Data.GetTerrainHeightAt(center);
        }

        public bool HasLineOfSight(Vector2 start, Vector2 end)
        {
            if (!EnsureTerrain(out var terrain)) return false;
            return HasLineOfSightInternal(terrain, start, end);
        }

        private bool HasLineOfSightInternal(TerrainSnapshot terrain, Vector2 start, Vector2 end)
        {
            var startX = (int)start.X;
            var startY = (int)start.Y;
            var endX = (int)end.X;
            var endY = (int)end.Y;

            if (!terrain.IsInBounds(startX, startY) || !terrain.IsInBounds(endX, endY))
                return false;

            var dx = Math.Abs(endX - startX);
            var dy = Math.Abs(endY - startY);

            if (dx == 0)
                return CheckVerticalLine(terrain, startX, startY, endY);
            if (dy == 0)
                return CheckHorizontalLine(terrain, startY, startX, endX);

            return CheckDiagonalLine(terrain, start, end, dx, dy);
        }

        // NOTE on _traceEnabled below: recording traversed cells runs for every cell of
        // every ray, several thousand times per tick. The set used to be filled
        // unconditionally and never cleared, so it grew for the whole zone whether or not
        // the terrain overlay was on. It is now gated, and cleared once per frame.

        private bool CheckVerticalLine(TerrainSnapshot terrain, int x, int startY, int endY)
        {
            var step = Math.Sign(endY - startY);
            var y = startY;

            while (y != endY)
            {
                y += step;
                var terrainValue = terrain.GetValue(x, y);
                if (_traceEnabled) _debugVisiblePoints.Add(new Vector2(x, y));

                if (terrainValue < TARGET_LAYER_VALUE) continue;
                if (terrainValue <= TARGET_LAYER_VALUE) return false;
            }

            return true;
        }

        private bool CheckHorizontalLine(TerrainSnapshot terrain, int y, int startX, int endX)
        {
            var step = Math.Sign(endX - startX);
            var x = startX;

            while (x != endX)
            {
                x += step;
                var terrainValue = terrain.GetValue(x, y);
                if (_traceEnabled) _debugVisiblePoints.Add(new Vector2(x, y));

                if (terrainValue < TARGET_LAYER_VALUE) continue;
                if (terrainValue <= TARGET_LAYER_VALUE) return false;
            }

            return true;
        }

        private bool CheckDiagonalLine(TerrainSnapshot terrain, Vector2 start, Vector2 end, float dx, float dy)
        {
            var x = (int)start.X;
            var y = (int)start.Y;
            var stepX = Math.Sign(end.X - start.X);
            var stepY = Math.Sign(end.Y - start.Y);

            if (dx >= dy)
            {
                var deltaError = dy / dx;
                var error = 0.0f;

                while (x != (int)end.X)
                {
                    x += stepX;
                    error += deltaError;

                    if (error >= 0.5f)
                    {
                        y += stepY;
                        error -= 1.0f;
                    }

                    var terrainValue = terrain.GetValue(x, y);
                    if (_traceEnabled) _debugVisiblePoints.Add(new Vector2(x, y));

                    if (terrainValue < TARGET_LAYER_VALUE) continue;
                    if (terrainValue <= TARGET_LAYER_VALUE) return false;
                }
            }
            else
            {
                var deltaError = dx / dy;
                var error = 0.0f;

                while (y != (int)end.Y)
                {
                    y += stepY;
                    error += deltaError;

                    if (error >= 0.5f)
                    {
                        x += stepX;
                        error -= 1.0f;
                    }

                    var terrainValue = terrain.GetValue(x, y);
                    if (_traceEnabled) _debugVisiblePoints.Add(new Vector2(x, y));

                    if (terrainValue < TARGET_LAYER_VALUE) continue;
                    if (terrainValue <= TARGET_LAYER_VALUE) return false;
                }
            }

            return true;
        }

        // Clears debug state only. Terrain is deliberately NOT dropped here: this is called
        // from TargetSelector.Clear(), and discarding the grid on a target reset is what
        // used to leave the selector permanently blind. Use Invalidate() for that.
        public void Clear()
        {
            _debugPoints.Clear();
            _debugRays.Clear();
            _debugVisiblePoints.Clear();
        }
    }
}

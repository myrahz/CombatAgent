using ExileCore2;
using CombatAgent.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CombatAgent.Core.Combat;

namespace CombatAgent.Core.Combat
{
    public class CombatRoutineSelector
    {
        private readonly GameController _gameController;
        private readonly Dictionary<string, Type> _routineTypes;

        public CombatRoutineSelector(GameController gameController)
        {
            _gameController = gameController;
            _routineTypes = DiscoverRoutines();
        }

        private Dictionary<string, Type> DiscoverRoutines()
        {
            try
            {
                // Only this assembly. Scanning every loaded assembly meant one
                // ReflectionTypeLoadException from an unrelated plugin emptied the whole
                // dictionary and the plugin refused to load.
                var routines = new Dictionary<string, Type>();

                foreach (var t in Assembly.GetExecutingAssembly().GetTypes())
                {
                    if (t.IsAbstract || t.IsInterface) continue;
                    if (!typeof(RoutineBase).IsAssignableFrom(t)) continue;

                    var name = t.Name.Replace("Routine", "");
                    if (string.IsNullOrEmpty(name)) name = t.Name;

                    // ToDictionary threw on a collision; keep the first and warn instead.
                    if (!routines.TryAdd(name, t))
                        DebugWindow.LogError($"[CombatRoutineSelector] Duplicate routine name '{name}' - ignoring {t.FullName}");
                }

                return routines;
            }
            catch (Exception ex)
            {
                DebugWindow.LogError($"[CombatRoutineSelector] Error discovering routines: {ex.Message}");
                return new Dictionary<string, Type>();
            }
        }

        public List<string> GetAvailableRoutines()
        {
            return _routineTypes.Keys.ToList();
        }

        public RoutineBase GetRoutine()
        {
            try
            {
                var routineName = CombatAgent.Instance.Settings.Combat.AvailableStrategies.Value;
                if (string.IsNullOrEmpty(routineName))
                {
                    DebugWindow.LogError("[CombatRoutineSelector] No routine selected");
                    return null;
                }

                if (!_routineTypes.TryGetValue(routineName, out var routineType))
                {
                    DebugWindow.LogError($"[CombatRoutineSelector] Could not find routine type: {routineName}");
                    return null;
                }

                var instance = (RoutineBase)Activator.CreateInstance(
                    routineType,
                    new object[] { _gameController }
                );

                return instance;
            }
            catch (MissingMethodException ex)
            {
                DebugWindow.LogError($"[CombatRoutineSelector] Missing constructor for routine: {ex.Message}");
                DebugWindow.LogError($"[CombatRoutineSelector] Make sure the routine has a constructor that takes (GameController)");
                return null;
            }
            catch (Exception ex)
            {
                DebugWindow.LogError($"[CombatRoutineSelector] Error creating routine: {ex.Message}");
                if (ex.InnerException != null)
                {
                    DebugWindow.LogError($"[CombatRoutineSelector] Inner exception: {ex.InnerException.Message}");
                }
                return null;
            }
        }
    }
}
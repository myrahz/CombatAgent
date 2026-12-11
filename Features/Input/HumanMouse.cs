using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;

namespace CombatAgent.Features.Input;

/// <summary>
/// Moves the cursor the way a hand does: a fast ballistic flick that brakes hard as it arrives
/// (ease-out), along a slightly curved path (quadratic Bezier), landing a little off target, then a
/// short slow correction onto the exact point. Duration follows Fitts's law. Positions come from
/// elapsed time, so a slow frame or a coarse timer only means fewer steps, never a slower path.
///
/// The routines re-aim every tick at monsters that keep moving, so a move is not awaited: it runs
/// in the background and later calls retarget it. A small change of target (the monster walked a
/// few pixels) bends the running move onto the new point; a big one (another monster) starts a new
/// flick from wherever the cursor is. Only one move is ever live.
/// </summary>
public static class HumanMouse
{
    private const float FittsA = 60f;            // ms, base motor time
    private const float FittsB = 75f;            // ms per bit of difficulty
    private const float CorrectionShare = 0.25f; // share of the move spent on the final correction
    private const float MinCorrectiveDist = 60f; // shorter moves are one smooth motion
    private const float MaxDurationMs = 1500f;
    private const int StepMs = 5;                // requested; Windows timers usually give ~15 ms

    // A new target closer than this to the running move's target is followed, not restarted.
    private const float RetargetMinPx = 40f;
    private const float RetargetShare = 0.25f;   // ... or this share of the move's distance

    // A hand does not chase a target that moved a few pixels: within this the cursor stays put.
    // Scales with the target size, between these bounds.
    private const float DeadzoneShare = 0.2f;
    private const float DeadzoneMinPx = 3f;
    private const float DeadzoneMaxPx = 8f;

    // Share of long moves that land clean, with no miss and no correction.
    private const float CleanLandChance = 0.3f;

    // After a long flick settles, a short random pause before a skill may be pressed: the eye
    // confirms the cursor is on the target before the finger goes down.
    private const float SettlePauseMinMs = 10f;
    private const float SettlePauseMaxMs = 30f;

    private static readonly object Gate = new();
    private static int _generation;
    private static bool _moving;
    private static float _moveDist;
    private static Vector2 _liveTarget;
    private static Vector2 _lastSet;
    private static long _settleUntilMs;

    /// <summary>
    /// True when the cursor is within <paramref name="tolerance"/> of <paramref name="pos"/>, no
    /// long flick is still under way and its settle pause is over. Short tracking moves (a monster
    /// drifting) do not count as under way, or a walking target would never let a skill fire.
    /// </summary>
    public static bool IsSettledAt(Vector2 pos, float tolerance)
    {
        lock (Gate)
        {
            if (_moving && _moveDist >= MinCorrectiveDist) return false;
            if (Environment.TickCount64 < _settleUntilMs) return false;
            return Vector2.Distance(_lastSet, pos) <= tolerance;
        }
    }

    /// <summary>Stops the running move where it is.</summary>
    public static void Cancel()
    {
        lock (Gate)
        {
            _generation++;
            _moving = false;
        }
    }

    /// <param name="current">Cursor position now, in the same space setCursor takes.</param>
    /// <param name="setCursor">Sets the cursor (Input.SetCursorPos). Called from a pool thread.</param>
    /// <param name="target">Position to end on, exactly.</param>
    /// <param name="targetSize">Rough size of what is being aimed at, px. Smaller = slower.</param>
    /// <param name="speedPercent">100 = normal; 200 = twice as fast.</param>
    /// <param name="curvePercent">Max sideways bend of the path, % of distance.</param>
    /// <param name="overshootPercent">Max overshoot of the flick, % of distance. 0 = no correction.</param>
    /// <param name="flickPercent">0 = constant speed; 50 = quart ease-out (fast start, hard brake);
    /// 100 = even more front-loaded.</param>
    public static void MoveTo(
        Vector2 current, Action<Vector2> setCursor,
        Vector2 target, float targetSize,
        int speedPercent, int curvePercent, int overshootPercent, int flickPercent = 50)
    {
        Plan plan;
        int gen;
        lock (Gate)
        {
            if (_moving)
            {
                if (Vector2.Distance(target, _liveTarget) <= MathF.Max(RetargetMinPx, _moveDist * RetargetShare))
                {
                    _liveTarget = target;
                    return;
                }
                // A different target: flick on from wherever the running move has got to.
                current = _lastSet;
            }

            gen = ++_generation;
            var dist = Vector2.Distance(current, target);
            var deadzone = Math.Clamp(targetSize * DeadzoneShare, DeadzoneMinPx, DeadzoneMaxPx);
            if (dist <= deadzone)
            {
                // Close enough: leave the cursor where it is.
                _moving = false;
                _lastSet = current;
                return;
            }

            plan = MakePlan(current, target, dist, targetSize, speedPercent, curvePercent, overshootPercent, flickPercent);
            _moving = true;
            _moveDist = dist;
            _liveTarget = target;
            _lastSet = current;
            _settleUntilMs = 0;
        }

        // Returns at its first await; the rest runs on the pool.
        _ = Run(plan, gen, setCursor);
    }

    private readonly struct Plan
    {
        public readonly Vector2 Start, Ctrl, Land, Target;
        public readonly float FlickMs, CorrectMs;
        public readonly float FlickPower;   // ease-out exponent: 1 = linear, 4 = quart
        public readonly float Contrast;     // 0..1, how much the correction eases in and out

        public Plan(Vector2 start, Vector2 ctrl, Vector2 land, Vector2 target, float flickMs, float correctMs,
            float flickPower, float contrast)
        {
            Start = start; Ctrl = ctrl; Land = land; Target = target;
            FlickMs = flickMs; CorrectMs = correctMs;
            FlickPower = flickPower; Contrast = contrast;
        }
    }

    // All randomness is chosen here, once per move.
    private static Plan MakePlan(Vector2 start, Vector2 target, float dist, float targetSize,
        int speedPercent, int curvePercent, int overshootPercent, int flickPercent)
    {
        // 0 -> exponent 1 (constant speed), 50 -> 4 (quart), 100 -> 7.
        var contrast = Math.Clamp(flickPercent, 0, 100) / 100f;
        var flickPower = 1f + 6f * contrast;

        var rng = Random.Shared;
        float Rand(float min, float max) => min + (float)rng.NextDouble() * (max - min);

        var dir = (target - start) / dist;
        var perp = new Vector2(-dir.Y, dir.X);

        // Fitts's law, +-15% so no two moves of the same distance take the same time.
        var id = MathF.Log2(dist / MathF.Max(targetSize, 4f) + 1f);
        var total = (FittsA + FittsB * id) * Rand(0.85f, 1.15f) * 100f / Math.Max(speedPercent, 1);
        total = MathF.Min(total, MaxDurationMs);

        // Where the flick lands. Some long moves land clean. The rest miss: about two in three fall
        // short of the target (the usual human primary movement), the others go past it, with a
        // small sideways miss.
        Vector2 land;
        float flickMs, correctMs;
        if (overshootPercent > 0 && dist > MinCorrectiveDist && rng.NextDouble() >= CleanLandChance)
        {
            var maxOver = overshootPercent / 100f;
            var along = dist * Rand(-maxOver, maxOver * 0.5f);
            var side = Rand(-1f, 1f) * MathF.Min(dist * maxOver * 0.3f, 8f);
            land = target + dir * along + perp * side;
            flickMs = total * (1f - CorrectionShare);
            correctMs = total * CorrectionShare;
        }
        else
        {
            land = target;
            flickMs = total;
            correctMs = 0f;
        }

        // Control point somewhere along the line, pushed to a random side.
        var bend = Rand(-1f, 1f) * curvePercent / 100f * dist;
        var ctrl = Vector2.Lerp(start, land, Rand(0.3f, 0.6f)) + perp * bend;

        return new Plan(start, ctrl, land, target, flickMs, correctMs, flickPower, MathF.Min(contrast * 2f, 1f));
    }

    private static async Task Run(Plan p, int gen, Action<Vector2> setCursor)
    {
        try
        {
            var last = new Vector2(float.NaN);
            var sw = Stopwatch.StartNew();
            while (true)
            {
                var ms = (float)sw.Elapsed.TotalMilliseconds;

                Vector2 live;
                lock (Gate)
                {
                    if (gen != _generation) return;
                    live = _liveTarget;
                }
                if (ms >= p.FlickMs + p.CorrectMs)
                    break;

                // The target may have drifted since the plan was made. The whole path is shifted
                // by that drift, phased in with the flick, so it still ends exactly on it.
                var shift = live - p.Target;
                Vector2 pos;
                if (ms < p.FlickMs)
                {
                    var e = EaseOut(ms / p.FlickMs, p.FlickPower);
                    pos = Bezier(p.Start, p.Ctrl, p.Land, e) + shift * e;
                }
                else
                {
                    var t = (ms - p.FlickMs) / p.CorrectMs;
                    var e = t + (EaseInOutSine(t) - t) * p.Contrast;   // Contrast 0 = linear
                    pos = Vector2.Lerp(p.Land + shift, live, e);
                }

                // Only touch the OS cursor when the pixel actually changes.
                pos = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y));
                if (pos != last)
                {
                    lock (Gate)
                    {
                        // Checked again under the lock so a superseded move never writes after
                        // the move that replaced it.
                        if (gen != _generation) return;
                        setCursor(pos);
                        _lastSet = pos;
                    }
                    last = pos;
                }

                await Task.Delay(StepMs).ConfigureAwait(false);
            }

            lock (Gate)
            {
                if (gen != _generation) return;
                setCursor(_liveTarget);
                _lastSet = _liveTarget;
                _moving = false;
                if (_moveDist >= MinCorrectiveDist)
                    _settleUntilMs = Environment.TickCount64 + (long)(SettlePauseMinMs
                        + Random.Shared.NextDouble() * (SettlePauseMaxMs - SettlePauseMinMs));
            }
        }
        catch
        {
            lock (Gate)
            {
                if (gen == _generation) _moving = false;
            }
        }
    }

    // Fast start, hard brake: the "flick". power 1 = constant speed, 4 = quart, higher = harder brake.
    private static float EaseOut(float t, float power) => 1f - MathF.Pow(1f - t, power);

    // Slow in, slow out: the careful fix-up.
    private static float EaseInOutSine(float t) => -(MathF.Cos(MathF.PI * t) - 1f) / 2f;

    private static Vector2 Bezier(Vector2 a, Vector2 c, Vector2 b, float t)
    {
        var u = 1f - t;
        return u * u * a + 2f * u * t * c + t * t * b;
    }
}

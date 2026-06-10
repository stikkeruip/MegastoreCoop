using System.Reflection;
using HarmonyLib;
using MegastoreCoop.Net.DayCycle;

namespace MegastoreCoop.Game.DayCycle
{
    /// <summary>
    /// The real clock seam — the only day/time code that names TimeManager. (Verified against
    /// Assembly-CSharp by reading IL.)
    ///
    /// (Namespace is DayCycle, NOT Time: a "Time" namespace under MegastoreCoop.Game would shadow
    /// UnityEngine.Time and break every Game-edge file. The type stays TimeBridge.)
    ///
    /// The clock's canonical state is two ints. TimeManager stores them as:
    ///   • dayCount (int)   — the day number;          public getter CurrentDay returns it.
    ///   • quarters (int)   — tenths of a minute since 06:00 (the integer master clock); the
    ///                        coroutine DayRoutine increments it. mins (float) = quarters / 10,
    ///                        and CurrentMin = quarters / 10. So one whole minute == quarters of 10.
    ///
    /// READ is reflection-free (the public getters). APPLY must set the private fields and then
    /// reuse the game's OWN repaint methods (RepaintDay / RepaintHourText / RepaintSun) so the HUD
    /// clock, the day label, and the sun/lighting all update exactly as they do when the host's
    /// clock ticks — the time analog of the money mirror RAISING the event instead of poking a
    /// field and leaving the UI stale. All private members are resolved once via AccessTools.
    /// </summary>
    public sealed class TimeBridge : ITimeBridge
    {
        // Private state + repaint methods on TimeManager, resolved once.
        private static readonly FieldInfo DayCountField = AccessTools.Field(typeof(TimeManager), "dayCount");
        private static readonly FieldInfo QuartersField = AccessTools.Field(typeof(TimeManager), "quarters");
        private static readonly FieldInfo MinsField     = AccessTools.Field(typeof(TimeManager), "mins");
        private static readonly MethodInfo RepaintDayMethod      = AccessTools.Method(typeof(TimeManager), "RepaintDay");
        private static readonly MethodInfo RepaintHourTextMethod = AccessTools.Method(typeof(TimeManager), "RepaintHourText");
        private static readonly MethodInfo RepaintSunMethod      = AccessTools.Method(typeof(TimeManager), "RepaintSun");

        public bool TryReadClock(out int day, out int minute)
        {
            var tm = TimeManager.Instance;
            if (tm == null) { day = 0; minute = 0; return false; }   // menu / loading: no clock
            day = tm.CurrentDay;     // == dayCount
            minute = tm.CurrentMin;  // == quarters / 10 (whole minutes since 06:00)
            return true;
        }

        public void ApplyClock(int day, int minute)
        {
            var tm = TimeManager.Instance;
            if (tm == null) return;

            // Set the canonical state. quarters is the integer master; mins is its /10 mirror.
            DayCountField?.SetValue(tm, day);
            QuartersField?.SetValue(tm, minute * 10);
            MinsField?.SetValue(tm, (float)minute);

            // Repaint via the game's own methods so the result matches single-player exactly:
            //   RepaintDay      -> the "Day N" label (reads dayCount)
            //   RepaintHourText -> the HUD clock     (reads CurrentMin = quarters/10)
            //   RepaintSun      -> sky + lights      (reads mins for the dusk/night blend)
            RepaintDayMethod?.Invoke(tm, null);
            RepaintHourTextMethod?.Invoke(tm, null);
            RepaintSunMethod?.Invoke(tm, null);
        }
    }
}

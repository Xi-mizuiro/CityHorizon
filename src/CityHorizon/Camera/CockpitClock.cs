using System;

namespace CityHorizon
{
    /// <summary>
    /// Single time source for every cockpit clock (centre screen + digital clusters).
    /// Defaults to the player's local PC clock; when ScreenClockGameTime is enabled it follows
    /// the city's displayed game clock, DayNightProperties.m_TimeOfDay. The game computes that
    /// value every frame from SimulationManager.m_currentDayTimeHour with
    /// SimulationManager.Lagrange4 (raw 0 -> 0:00, sunrise 5 -> 6:00, sunset 20 -> 18:00,
    /// 24 -> 24:00), and Play It! displays the same value in its Game clock panel. The raw
    /// m_currentDayTimeHour is only the internal day/night cycle coordinate and differs from the
    /// displayed clock by up to ~2 hours, so it must not be shown directly. m_currentGameTime is
    /// the simulation's calendar DateTime and its time-of-day is unrelated to the visible sky,
    /// so it must not be used here either. Falls back to the local clock whenever the game
    /// clock is not available.
    /// </summary>
    internal static class CockpitClock
    {
        public static bool UseGameTime
        {
            get
            {
                ModSettings s = ModSettings.Current;
                return s != null && s.ScreenClockGameTime;
            }
        }

        public static int MinuteOfDay
        {
            get
            {
                bool unused;
                return SampleMinuteOfDay(out unused);
            }
        }

        /// <summary>
        /// Samples the current time source once: returns minutes since midnight and reports which
        /// source was selected, so callers do not have to look up the settings twice per frame.
        /// </summary>
        public static int SampleMinuteOfDay(out bool gameTime)
        {
            ModSettings s = ModSettings.Current;
            gameTime = s != null && s.ScreenClockGameTime;
            if (gameTime)
            {
                try
                {
                    DayNightProperties dayNight = DayNightProperties.instance;
                    if (dayNight != null)
                    {
                        float hour = dayNight.m_TimeOfDay;
                        if (!float.IsNaN(hour) && !float.IsInfinity(hour))
                        {
                            hour %= 24f;
                            if (hour < 0f) hour += 24f;
                            int total = (int)(hour * 60f);
                            if (total < 0) total = 0;
                            else if (total > 1439) total = 1439;
                            return total;
                        }
                    }
                }
                catch
                {
                    // Keep the local clock if the game clock is not ready yet.
                }
            }
            DateTime now = DateTime.Now;
            return now.Hour * 60 + now.Minute;
        }

        public static void Toggle()
        {
            ModSettings s = ModSettings.Current;
            if (s == null) return;
            s.ScreenClockGameTime = !s.ScreenClockGameTime;
            s.Dirty = true;
        }
    }
}
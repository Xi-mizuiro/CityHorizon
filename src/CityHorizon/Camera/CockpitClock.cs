using System;

namespace CityHorizon
{
    /// <summary>
    /// Single time source for every cockpit clock (centre screen + digital clusters).
    /// Defaults to the player's local PC clock; when ScreenClockGameTime is enabled it follows
    /// the current city's day/night clock (SimulationManager.m_currentDayTimeHour, the clock
    /// that drives sunrise/sunset and street lights). m_currentGameTime is the simulation's
    /// calendar DateTime and its time-of-day is unrelated to the visible sky, so it must not be
    /// used here. Falls back to the local clock whenever the simulation clock is not available.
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
                    SimulationManager sim = SimulationManager.instance;
                    if (sim != null)
                    {
                        float hour = sim.m_currentDayTimeHour;
                        if (!float.IsNaN(hour) && !float.IsInfinity(hour) && hour >= 0f && hour < 24f)
                        {
                            int total = (int)(hour * 60f);
                            if (total < 0) total = 0;
                            else if (total > 1439) total = 1439;
                            return total;
                        }
                    }
                }
                catch
                {
                    // Keep the local clock if the simulation is not ready yet.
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
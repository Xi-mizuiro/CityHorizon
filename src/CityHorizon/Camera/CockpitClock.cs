using System;

namespace CityHorizon
{
    /// <summary>
    /// Single time source for every cockpit clock (centre screen + digital clusters).
    /// Defaults to the player's local PC clock; when ScreenClockGameTime is enabled it follows
    /// the current city's simulation clock instead. Falls back to the local clock whenever the
    /// simulation clock is not available (e.g. while a city is still loading).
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
            DateTime t = DateTime.Now;
            if (gameTime)
            {
                try
                {
                    SimulationManager sim = SimulationManager.instance;
                    if (sim != null)
                    {
                        DateTime game = sim.m_currentGameTime;
                        if (game.Year >= 2) t = game;
                    }
                }
                catch
                {
                    // Keep the local clock if the simulation is not ready yet.
                }
            }
            return t.Hour * 60 + t.Minute;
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
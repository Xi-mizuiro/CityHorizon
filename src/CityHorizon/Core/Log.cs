using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    public static class CHLog
    {
        private static readonly HashSet<string> s_once = new HashSet<string>();

        public static void Info(string msg)
        {
            Debug.Log("[CityHorizon] " + msg);
        }

        public static void Warn(string msg)
        {
            Debug.LogWarning("[CityHorizon] " + msg);
        }

        public static void Error(string msg, Exception e = null)
        {
            if (e == null)
                Debug.LogError("[CityHorizon] " + msg);
            else
                Debug.LogError("[CityHorizon] " + msg + ": " + e);
        }

        /// <summary>Logs an error only the first time a given key is seen (prevents per-frame log spam).</summary>
        public static void ErrorOnce(string key, Exception e)
        {
            if (key == null) key = "err";
            if (!s_once.Add(key)) return;
            Error(key, e);
        }

        public static void WarnOnce(string key, string msg)
        {
            if (key == null) key = "warn";
            if (!s_once.Add(key)) return;
            Warn(msg);
        }
    }
}
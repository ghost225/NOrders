using System.Collections.Generic;
using UnityEngine;

namespace NOrders
{
    // Throttles on the level clock.
    //
    // Time.timeSinceLevelLoad goes back to zero when a mission loads, and a
    // static "next time" kept from the last mission then lies far in the
    // future: the feature behind it did nothing for as long as the last
    // mission had run. A next time further off than its own period can only
    // be one of those, and is due at once.
    public static class Clock
    {
        public static bool Due(ref float next, float period)
        {
            float now = Time.timeSinceLevelLoad;
            if (now < next && next - now <= period + 1f) return false;
            next = now + period;
            return true;
        }

        // A new mission has loaded since the last call: the level clock went
        // back. For state kept by unit id, which restarts with each mission.
        public static bool NewLevel(ref float lastSeen)
        {
            float now = Time.timeSinceLevelLoad;
            bool went = now < lastSeen - 1f;
            lastSeen = now;
            return went;
        }

        // The same per key (a ship, a flight), for work several things do on
        // the same cadence without sharing one timer.
        public static bool Due<K>(Dictionary<K, float> next, K key, float period)
        {
            float now = Time.timeSinceLevelLoad;
            if (next.TryGetValue(key, out float at) && now < at && at - now <= period + 1f) return false;
            Prune.Dead(next, 300);
            next[key] = now + period;
            return true;
        }
    }

    // Per-unit state that outlives its unit.
    //
    // These maps were emptied whole when they passed a count, which dropped
    // the state of everything still alive with it: a G limiter lost its
    // integrator mid-turn, a pull-out was let go half way. Past the count the
    // dead keys go and the living stay; only a map with nothing dead in it
    // and four times over is emptied.
    public static class Prune
    {
        private static readonly List<object> dead = new List<object>();

        public static bool IsDead(object key)
        {
            if (key == null) return true;
            if (key is Unit unit) return unit == null || unit.disabled;
            if (key is Flight flight) return flight.Aircraft == null || flight.Aircraft.disabled;
            if (key is Object thing) return thing == null;
            return false;
        }

        public static void Dead<K, V>(Dictionary<K, V> map, int over)
        {
            if (map == null || map.Count <= over) return;
            dead.Clear();
            foreach (K key in map.Keys) if (IsDead(key)) dead.Add(key);
            foreach (object key in dead) map.Remove((K)key);
            dead.Clear();
            if (map.Count > over * 4) map.Clear();
        }

        public static void Dead<K>(HashSet<K> set, int over)
        {
            if (set == null || set.Count <= over) return;
            set.RemoveWhere(key => IsDead(key));
            if (set.Count > over * 4) set.Clear();
        }
    }
}

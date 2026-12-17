using System.Collections.Generic;
using UnityEngine;

namespace NOrders
{
    // Vehicle depots since the Unity 6 build.
    //
    // A depot used to be a Unit, found in UnitRegistry.allUnits and asked for
    // its faction, position and state like any other. It is now a component
    // on a unit (attachedUnit) -- a building of its own, or part of an
    // airbase (parentAirbase), where it is captured and repaired with the
    // base. The faction keeps its depots in a private list that only the
    // server fills, so they are found in the scene instead, a few times a
    // minute.
    public static class Depots
    {
        private static VehicleDepot[] all = new VehicleDepot[0];
        private static float foundAt = -100f;
        private const float RefreshSeconds = 2f;

        public static VehicleDepot[] All()
        {
            float now = Time.unscaledTime;
            if (now - foundAt > RefreshSeconds || now < foundAt)
            {
                foundAt = now;
                all = Object.FindObjectsByType<VehicleDepot>(FindObjectsSortMode.None);
            }
            return all;
        }

        // Standing and able to turn out vehicles.
        public static bool Working(VehicleDepot depot) =>
            depot != null && depot.attachedUnit != null && !depot.Disabled;

        // The unit's own faction: synchronised, where the depot's HQ is the server's.
        public static FactionHQ HqOf(VehicleDepot depot) =>
            depot != null && depot.attachedUnit != null ? depot.attachedUnit.NetworkHQ : null;

        public static GlobalPosition At(VehicleDepot depot) => depot.transform.GlobalPosition();

        public static string NameOf(VehicleDepot depot)
        {
            if (depot == null) return "depot";
            if (depot.attachedUnit != null && !string.IsNullOrEmpty(depot.attachedUnit.unitName)) return depot.attachedUnit.unitName;
            return depot.name;
        }

        // Every working depot of a faction.
        public static IEnumerable<VehicleDepot> Of(FactionHQ hq)
        {
            foreach (VehicleDepot depot in All())
                if (Working(depot) && HqOf(depot) == hq) yield return depot;
        }

        // The depot a unit carries, if it is one (the old `unit is VehicleDepot`).
        public static bool TryGet(Unit unit, out VehicleDepot depot)
        {
            depot = null;
            return unit != null && unit.TryGetComponent(out depot);
        }
    }
}

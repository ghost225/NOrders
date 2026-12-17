using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NOrders
{
    // Cargo delivery to a chosen place.
    //
    // AIHeloTransportState already knows how to run an approach, pick a
    // touchdown point on ground it can actually use, land, unload, or make a
    // parachute pass -- none of which is worth rewriting. What it will not do
    // is go where it is told: it picks its own destination from the nearest
    // ground enemy or the nearest mission objective.
    //
    // So the state keeps flying the aircraft and its choice is overridden each
    // tick, which is the approach NOCommander takes for the same problem.
    //
    // Unity 6 build (2026-12): the state was rebuilt round transport modes
    // (combat vehicle, repair vehicle, troops, land and naval supply, radar),
    // each choosing its own place once a second in ChooseTransportMode, with a
    // TouchdownPlan that searches for level, unclaimed ground. Its
    // TransportDestination is gone. For one of ours that once-a-second choice
    // is replaced (CargoChoicePatch) and the fields its per-tick flying reads
    // are pinned to our zone (CargoTargetPatch).
    internal static class CargoMissions
    {
        private static readonly Type PlanType =
            AccessTools.Inner(typeof(AIHeloTransportState), "TouchdownPlan");

        private static readonly FieldInfo StateAircraft = AccessTools.Field(typeof(PilotBaseState), "aircraft");
        private static readonly FieldInfo StateDestination = AccessTools.Field(typeof(PilotBaseState), "destination");
        private static readonly FieldInfo TransportMode = AccessTools.Field(typeof(AIHeloTransportState), "transportMode");
        private static readonly FieldInfo Airdrop = AccessTools.Field(typeof(AIHeloTransportState), "airdrop");
        private static readonly FieldInfo TransportPosition = AccessTools.Field(typeof(AIHeloTransportState), "transportPosition");
        private static readonly FieldInfo Plan = AccessTools.Field(typeof(AIHeloTransportState), "touchdownPlan");
        private static readonly FieldInfo TargetDist = AccessTools.Field(typeof(AIHeloTransportState), "targetDist");
        private static readonly FieldInfo TargetAlt = AccessTools.Field(typeof(AIHeloTransportState), "targetAlt");
        private static readonly FieldInfo CargoStation = AccessTools.Field(typeof(AIHeloTransportState), "cargoWeaponStation");
        private static readonly MethodInfo ManageLanding = AccessTools.Method(typeof(AIHeloTransportState), "ManageLanding", new[] { typeof(float) });
        private static readonly MethodInfo DeployCargo = AccessTools.Method(typeof(AIHeloTransportState), "DeployCargo");
        private static readonly FieldInfo PlanTouchdownAt = PlanType != null
            ? AccessTools.Field(PlanType, "touchdownPosition") : null;
        private static readonly FieldInfo PlanTransportAt = PlanType != null
            ? AccessTools.Field(PlanType, "transportPosition") : null;
        private static readonly MethodInfo PlanTouchdown = PlanType != null
            ? AccessTools.Method(PlanType, "PlanTouchdown",
                new[] { typeof(GlobalPosition), typeof(GlobalPosition), typeof(float), typeof(Aircraft) })
            : null;
        private static readonly ConstructorInfo NewPlan = PlanType != null
            ? AccessTools.Constructor(PlanType, new[] { typeof(float) }) : null;

        internal static string Report() =>
            "cargo missions:" +
            Line("AIHeloTransportState.transportMode", TransportMode) +
            Line("AIHeloTransportState.airdrop", Airdrop) +
            Line("AIHeloTransportState.transportPosition", TransportPosition) +
            Line("AIHeloTransportState.touchdownPlan", Plan) +
            Line("AIHeloTransportState.targetDist", TargetDist) +
            Line("AIHeloTransportState.targetAlt", TargetAlt) +
            Line("AIHeloTransportState.cargoWeaponStation", CargoStation) +
            Line("AIHeloTransportState.ManageLanding", ManageLanding) +
            Line("AIHeloTransportState.DeployCargo", DeployCargo) +
            Line("PilotBaseState.destination", StateDestination) +
            Line("TouchdownPlan.touchdownPosition", PlanTouchdownAt) +
            Line("TouchdownPlan.transportPosition", PlanTransportAt) +
            Line("TouchdownPlan.PlanTouchdown", PlanTouchdown) +
            Line("TouchdownPlan..ctor", NewPlan);

        private static string Line(string name, MemberInfo member) =>
            "\n  " + (member != null ? "ok      " : "MISSING ") + name;

        internal static bool Available =>
            StateAircraft != null && StateDestination != null && TransportMode != null && Airdrop != null &&
            TransportPosition != null && Plan != null && TargetDist != null && TargetAlt != null &&
            CargoStation != null && ManageLanding != null && DeployCargo != null &&
            PlanTouchdownAt != null && PlanTransportAt != null && PlanTouchdown != null && NewPlan != null;

        // Can this aircraft actually carry anything?
        internal static bool CanCarry(Aircraft aircraft)
        {
            if (aircraft == null || aircraft.weaponStations == null) return false;
            foreach (WeaponStation station in aircraft.weaponStations)
            {
                if (station == null) continue;
                // The station itself declares it carries cargo -- a container
                // or troops sit on one of these, not on a hook or a ramp, which
                // is why looking only for those missed an aircraft that was
                // plainly loaded.
                if (station.Cargo) return true;
                if (station.Weapons == null) continue;
                foreach (Weapon weapon in station.Weapons)
                    if (weapon is SlingloadHook) return true;
            }
            return aircraft.GetComponentInChildren<CargoRamp>(true) != null;
        }

        // Every physics tick, cheap: what job this is and where, in the
        // fields the state's per-tick flying reads. Its own choice of mode is
        // made on entry and its own choice of place once a second; ours is
        // written over both so nothing it picked is flown even for a tick.
        internal static void Pin(AIHeloTransportState state, Flight flight)
        {
            if (!Available || state == null || flight == null) return;
            Aircraft aircraft = StateAircraft.GetValue(state) as Aircraft;
            if (aircraft == null) return;

            Ship ship = flight.SupplyShip;
            if (ship != null)
            {
                if (ship.disabled) return;
                // The naval-supply mode leads a moving ship, comes over it at
                // 200 m and drops when lined up; all it needs is the place.
                TransportMode.SetValue(state, AIHeloTransportState.TransportMode.NavalSupply);
                Airdrop.SetValue(state, true);
                state.stateDisplayName = "Delivering naval supplies";
                Vector3 drift = ship.rb != null ? ship.rb.linearVelocity : Vector3.zero;
                TransportPosition.SetValue(state, ship.GlobalPosition() + 30f * drift);
                // The container it drops is whatever its current station holds.
                WeaponStation supply = Replenishment.SupplyStation(aircraft);
                if (supply != null && aircraft.weaponManager != null) aircraft.weaponManager.currentWeaponStation = supply;
                return;
            }

            // The combat-vehicle mode is the one with both a landing and a
            // parachute pass; which unit is in the bay makes no difference to
            // how it is flown.
            TransportMode.SetValue(state, AIHeloTransportState.TransportMode.CombatVehicle);
            Airdrop.SetValue(state, flight.Airdrop);
            state.stateDisplayName = flight.Airdrop ? "Airdropping cargo" : "Delivering cargo";
            TransportPosition.SetValue(state, flight.CargoPoint);

            // A new zone starts the touchdown search again from that zone. The
            // state's own plan restarts only when the place moves five
            // kilometres, and until then keeps the ground it found for the old one.
            object plan;
            if (!flight.CargoSeeded)
            {
                Release(state, aircraft);
                plan = NewPlan.Invoke(new object[] { 15f });
                flight.CargoSeeded = true;
                Plan.SetValue(state, plan);
            }
            if (flight.Airdrop)
            {
                // A parachute pass wants the point itself. What the ground is
                // like underneath is the cargo's problem, not the approach's.
                plan = Plan.GetValue(state);
                PlanTouchdownAt.SetValue(plan, flight.CargoPoint);
                PlanTransportAt.SetValue(plan, flight.CargoPoint);
                Plan.SetValue(state, plan);
            }
        }

        // The ground the old plan had claimed with the faction, given back.
        private static void Release(AIHeloTransportState state, Aircraft aircraft)
        {
            object old = Plan.GetValue(state);
            if (old != null && PlanTouchdownAt.GetValue(old) is GlobalPosition claimed && aircraft.NetworkHQ != null)
                aircraft.NetworkHQ.DeregisterDropZone(claimed);
        }

        // Once a second, in place of the state's ChooseTransportMode for one
        // of ours. False when it was handled here; true hands the second back
        // to the state (disabled, or empty: it parks or takes off by itself).
        internal static bool Choose(AIHeloTransportState state, Flight flight)
        {
            if (!Available || state == null || flight == null) return true;
            Aircraft aircraft = StateAircraft.GetValue(state) as Aircraft;
            WeaponStation station = CargoStation.GetValue(state) as WeaponStation;
            if (aircraft == null || aircraft.disabled || station == null || station.Ammo <= 0) return true;

            Pin(state, flight);
            // The supply run and the parachute pass are flown per tick from
            // the pinned fields; there is nothing to choose.
            if (flight.SupplyShip != null || flight.Airdrop) return false;

            // A landing has to be put down on something usable, so the state's
            // own search runs -- but round the ordered point, which is not a
            // guess to be refined: no standoff from the enemy is applied to
            // it. The search settles by itself (satisfied under 3 degrees, and
            // fixed inside a kilometre), and skips ground another aircraft of
            // the faction has claimed. A wing landing together searches only
            // round its own slot.
            //
            // A struct field has to be unboxed, mutated and written back; the
            // methods act on the box, not on the field in place.
            object plan = Plan.GetValue(state);
            PlanTouchdown.Invoke(plan, new object[] { flight.CargoPoint, flight.CargoPoint,
                flight.CargoSearch > 0f ? flight.CargoSearch : 120f, aircraft });
            Plan.SetValue(state, plan);
            GlobalPosition goal = PlanTouchdownAt.GetValue(plan) is GlobalPosition found ? found : flight.CargoPoint;
            StateDestination.SetValue(state, goal);

            Vector3 to = goal - aircraft.GlobalPosition();
            to.y = 0f;
            float range = to.magnitude;
            // Also what the state reads to decide on terrain following.
            TargetDist.SetValue(state, range);
            ManageLanding.Invoke(state, new object[] { range });

            // Never onto a ship's deck it happens to have settled on.
            bool deck = CargoBurst.OnShip(aircraft, out Ship under) &&
                FastMath.Distance(under.GlobalPosition(), flight.CargoPoint) > under.maxRadius + 300f;
            if (aircraft.radarAlt < 5f && !deck && range < 500f)
            {
                // The ramp, on the way down.
                aircraft.weaponManager.currentWeaponStation = station;
                FlightOrders.FirstPilot(aircraft)?.Fire();
            }
            if (aircraft.radarAlt < 0.2f)
            {
                TargetAlt.SetValue(state, -100f);
                DeployCargo.Invoke(state, null);
            }
            return false;
        }
    }

    // The state's once-a-second choice of mode and place, replaced for ours.
    [HarmonyPatch(typeof(AIHeloTransportState), "ChooseTransportMode")]
    internal static class CargoChoicePatch
    {
        private const string Name = "Cargo missions";
        private static readonly FieldInfo StateAircraft = AccessTools.Field(typeof(PilotBaseState), "aircraft");

        private static bool Prefix(AIHeloTransportState __instance)
        {
            if (!Guard.Ok(Name)) return true;
            try
            {
                if (!(StateAircraft?.GetValue(__instance) is Aircraft aircraft)) return true;
                Flight flight = FlightOrders.Of(aircraft);
                if (flight == null || flight.Mode != FlightMode.Cargo) return true;
                return CargoMissions.Choose(__instance, flight);
            }
            catch (Exception ex) { Guard.Failed(Name, ex); return true; }
        }
    }

    [HarmonyPatch(typeof(AIHeloTransportState), "FixedUpdateState")]
    internal static class CargoTargetPatch
    {
        private static readonly FieldInfo StateAircraft = AccessTools.Field(typeof(PilotBaseState), "aircraft");

        // Before the state acts on its own choice, replace it with ours.
        private static void Prefix(AIHeloTransportState __instance)
        {
            if (!Guard.Ok(Name)) return;
            try
            {
                if (!(StateAircraft?.GetValue(__instance) is Aircraft aircraft)) return;
                Flight flight = FlightOrders.Of(aircraft);
                if (flight == null || flight.Mode != FlightMode.Cargo) return;
                CargoMissions.Pin(__instance, flight);
                Trace(aircraft, flight, __instance);
                liftFor = aircraft;
                liftFloor = OverWater(aircraft, flight) && FastMath.Distance(aircraft.GlobalPosition(), flight.CargoPoint) > 3000f ? SeaFloor : 0f;
            }
            catch (Exception ex) { Guard.Failed(Name, ex); }
        }

        // Ibises cruised at 120-138 m/s, 30 m over the sea, pusher at full
        // (the state asks for full forward thrust whenever the landing zone is
        // more than a few hundred metres off). The pusher starved the rotor
        // (see RotorFirstPatch), and the game's autopilot answers a sagging
        // rotor by dropping the collective to nothing -- from 30 m that is the
        // sea. One shed its blades flying straight and level. So the pusher
        // eases to neutral from 60% of top speed and is neutral by 75%, and
        // over open water the transit is flown at 80 m instead of 30.
        private const float SeaFloor = 80f;
        internal static Aircraft liftFor;
        internal static float liftFloor;

        private static void Postfix(AIHeloTransportState __instance)
        {
            Aircraft aircraft = liftFor;
            liftFor = null;
            if (!Guard.Ok(Name) || aircraft == null) return;
            try
            {
                if (!(aircraft.autopilot is AutopilotHelo) || aircraft.radarAlt < 10f || aircraft.speed < 40f || aircraft.IsAutoHoverEnabled()) return;
                AircraftParameters p = aircraft.GetAircraftParameters();
                ControlInputs inputs = aircraft.GetInputs();
                if (p == null || p.maxSpeed <= 0f || inputs == null) return;
                float over = Mathf.InverseLerp(p.maxSpeed * 0.6f, p.maxSpeed * 0.75f, aircraft.speed);
                if (over > 0f) inputs.customAxis1 = Mathf.Min(inputs.customAxis1, Mathf.Lerp(inputs.customAxis1, 0.5f, over));
            }
            catch (Exception ex) { Guard.Failed(Name, ex); }
        }

        // Over water, checked once a second per flight (a linecast).
        private static readonly System.Collections.Generic.Dictionary<Flight, (float at, bool wet)> wetAt = new System.Collections.Generic.Dictionary<Flight, (float, bool)>();
        private static bool OverWater(Aircraft aircraft, Flight flight)
        {
            float now = Time.timeSinceLevelLoad;
            if (wetAt.TryGetValue(flight, out var seen) && now - seen.at < 1f) return seen.wet;
            bool wet = TaskForces.Navigable(aircraft.GlobalPosition(), 1f);
            if (wetAt.Count > 200) wetAt.Clear();
            wetAt[flight] = (now, wet);
            return wet;
        }

        // The rotor's speed against its governed speed, for the trace.
        private static string Rotor(Aircraft aircraft)
        {
            float ratio = RotorFirstPatch.RotorRatio(aircraft);
            return ratio >= 0f ? (ratio * 100f).ToString("0") + "%" : "?";
        }

        // How the game's transport state flies our cargo flights: our own
        // trace stops when it takes over, and Ibises went into the sea under it
        // far from their landing zones. Every four seconds per flight.
        private static readonly System.Collections.Generic.Dictionary<Flight, float> tracedAt = new System.Collections.Generic.Dictionary<Flight, float>();
        private static void Trace(Aircraft aircraft, Flight flight, AIHeloTransportState state)
        {
            if (!Tuning.FlightTrace) return;
            float now = Time.timeSinceLevelLoad;
            if (tracedAt.TryGetValue(flight, out float at) && now - at < 4f) return;
            tracedAt[flight] = now;
            if (tracedAt.Count > 200) tracedAt.Clear();
            ControlInputs inputs = aircraft.GetInputs();
            float sink = aircraft.rb != null ? -aircraft.rb.linearVelocity.y : 0f;
            bool overWater = TaskForces.Navigable(aircraft.GlobalPosition(), 1f);
            Host.LogInfo("[cargo] " + flight.Name + " · " + (state.stateDisplayName ?? "transport") +
                " · alt " + aircraft.radarAlt.ToString("0") + " m · spd " + aircraft.speed.ToString("0") + " · sink " + sink.ToString("0") +
                " · collective " + (inputs != null ? (inputs.throttle * 100f).ToString("0") + "%" : "?") +
                " · pusher " + (inputs != null ? inputs.customAxis1.ToString("0.00") : "?") +
                " · rotor " + Rotor(aircraft) +
                " · top " + (aircraft.GetAircraftParameters()?.maxSpeed.ToString("0") ?? "?") +
                " · LZ " + (FastMath.Distance(aircraft.GlobalPosition(), flight.CargoPoint) / 1000f).ToString("0.0") + " km" +
                (overWater ? " · over water" : "") + " · flight assist " + (aircraft.flightAssist ? "on" : "off"));
        }

        private const string Name = "Cargo missions";
    }

    // The transit height the transport state asks for, raised over open
    // water for our cargo flights (see CargoTargetPatch). The state calls
    // AutoAim from inside its FixedUpdateState, between our prefix and postfix.
    [HarmonyPatch(typeof(AutopilotHelo), nameof(AutopilotHelo.AutoAim),
        new[] { typeof(GlobalPosition), typeof(float), typeof(Vector3), typeof(Vector3), typeof(bool) })]
    internal static class CargoSeaHeightPatch
    {
        private static void Prefix(AutopilotHelo __instance, ref float altitudeHold)
        {
            if (CargoTargetPatch.liftFor == null || __instance.aircraft != CargoTargetPatch.liftFor) return;
            // 200 m is the parachute pass; leave that, and anything already higher.
            if (altitudeHold < CargoTargetPatch.liftFloor) altitudeHold = CargoTargetPatch.liftFloor;
        }
    }
}

namespace NOrders
{
    // The game's transport state answers a missile with chaff and flares and
    // nothing else: a cargo helicopter flew straight on at the shot. Shot at
    // with a radar missile, it notches -- turns across the missile's line,
    // whichever way is nearer its heading, and comes down low into the ground
    // clutter a semi-active radar has to look through -- and picks its
    // delivery up again once the shot is gone. The transport state keeps
    // running throughout; only where it steers changes.
    [HarmonyPatch(typeof(AutopilotHelo), nameof(AutopilotHelo.AutoAim),
        new[] { typeof(GlobalPosition), typeof(float), typeof(Vector3), typeof(Vector3), typeof(bool) })]
    internal static class CargoNotchPatch
    {
        private const string Name = "Cargo notch";
        private const float NotchReach = 1500f;      // bounded, for the helicopter's tilt controller
        private const float NotchHeight = 40f;
        private static readonly System.Collections.Generic.HashSet<Missile> noted = new System.Collections.Generic.HashSet<Missile>();

        private static void Prefix(AutopilotHelo __instance, [HarmonyArgument(0)] ref GlobalPosition destination, ref float altitudeHold)
        {
            if (!Guard.Ok(Name)) return;
            try
            {
                Aircraft aircraft = CargoTargetPatch.liftFor;
                if (aircraft == null || __instance.aircraft != aircraft) return;
                Flight flight = FlightOrders.Of(aircraft);
                Missile missile = flight?.ThreatMissile;
                if (flight == null || flight.Threat != FlightThreat.Missile || flight.ThreatIsInfrared || missile == null || missile.disabled) return;
                GlobalPosition here = aircraft.GlobalPosition();
                Vector3 line = here - missile.GetEvasionPoint();
                line.y = 0f;
                if (line.sqrMagnitude < 1f) return;
                Vector3 beam = Vector3.Cross(line.normalized, Vector3.up);
                Vector3 heading = aircraft.transform.forward; heading.y = 0f;
                if (Vector3.Dot(beam, heading) < 0f) beam = -beam;
                destination = here + beam * NotchReach;
                altitudeHold = Mathf.Min(altitudeHold, NotchHeight);
                if (noted.Add(missile))
                {
                    if (noted.Count > 200) noted.Clear();
                    Tracing.Flight("[cargo] " + flight.Name + " · radar shot at " + UnitConverter.DistanceReading(flight.ThreatRange) + ", notching");
                }
            }
            catch (Exception ex) { Guard.Failed(Name, ex); }
        }
    }
}

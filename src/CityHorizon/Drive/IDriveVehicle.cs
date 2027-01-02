using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Common read-only surface of a player-driven vehicle (road model or rail model), consumed
    /// by the shared camera, renderer, HUD and effects systems.
    /// </summary>
    public interface IDriveVehicle
    {
        VehicleSpec Spec { get; }
        ModSettings Settings { get; }
        Transform Root { get; }
        Vector3 Position { get; }
        Quaternion Rotation { get; }
        float SpeedKmh { get; }
        float ForwardSpeed { get; }
        /// <summary>World displacement multiplier applied to this vehicle (1 = stock mod behaviour,
        /// 2.16 when matching vanilla traffic speed). Dashboard values stay in displayed units.</summary>
        float WorldSpeedScale { get; }
        float LateralAccelSmoothed { get; }
        bool OnRoad { get; }
        /// <summary>True while the vehicle is fully airborne (no wheel touching the ground).</summary>
        bool IsAirborne { get; }
        /// <summary>Water immersion depth below the local water surface in metres (0 when dry).</summary>
        float WaterImmersion { get; }
        float BodyOffsetY { get; }
        float SteerAngle { get; }
        float Rpm { get; }
        string GearText { get; }
        float MaxSpeedNow { get; }
        int WheelCount { get; }
        bool IsRailVehicle { get; }
        float WheelCompression(int index);
        float WheelSpinAngle(int index);
    }
}
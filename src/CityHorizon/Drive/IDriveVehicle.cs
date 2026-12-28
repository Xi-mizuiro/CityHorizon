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
        Transform Root { get; }
        Vector3 Position { get; }
        Quaternion Rotation { get; }
        float SpeedKmh { get; }
        float ForwardSpeed { get; }
        float LateralAccelSmoothed { get; }
        bool OnRoad { get; }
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
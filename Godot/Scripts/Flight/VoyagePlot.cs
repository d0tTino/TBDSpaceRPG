using System;

using Godot;

using OrbitalMechanics;

using SpaceRpg.Simulation;

public partial class VoyagePlot : Control
{
    private (Vector3d Ship, Vector3d Origin, Vector3d Destination)? positions;
    private TransferParameters? parameters;

    public void UpdateVoyage(MissionSimulation simulation)
    {
        parameters = simulation.Core.Snapshot().Voyage?.Transfer;
        positions = parameters == null ? null : simulation.Positions();
        QueueRedraw();
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("#101b2a"));
        if (positions is not { } p || parameters is not { } t) return;
        var center = Size / 2;
        float scale = (float)(Math.Min(Size.X, Size.Y) * 0.43 /
            Math.Max(t.OriginRadiusKm, t.DestinationRadiusKm));
        DrawArc(center, (float)t.OriginRadiusKm * scale, 0, Mathf.Tau, 100, new Color("#529de1"), 1, true);
        DrawArc(center, (float)t.DestinationRadiusKm * scale, 0, Mathf.Tau, 100, new Color("#d98a65"), 1, true);
        DrawCircle(center, 7, new Color("#ffd083"));
        Vector2 Map(Vector3d v) => center + new Vector2((float)(v.x * scale), (float)(-v.y * scale));
        DrawCircle(Map(p.Origin), 5, new Color("#529de1"));
        DrawCircle(Map(p.Destination), 6, new Color("#d98a65"));
        DrawCircle(Map(p.Ship), 3, new Color("#ffffff"));
    }
}

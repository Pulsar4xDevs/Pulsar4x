using System;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// The soldier of the battles (<see cref="Soldier"/>) with joints, for the people inside a vehicle: the same legs, torso, head and helmet, as long and in the same paint, but with arms
/// beside a slimmer torso, so that one fits a seat.
/// </summary>
internal sealed partial class GroundModel3D
{
    /// <summary>How tall the soldier is at size 1. The other lengths here are for that size too.</summary>
    const float SoldierM = 1.87f;
    /// <summary>From the hip to the knee, from there to the sole, to the shoulders and on to the top of the helmet: together all of the soldier.</summary>
    const float ThighLongM = 0.42f, ShinLongM = 0.43f, TorsoLongM = 0.63f, HeadLongM = 0.39f;
    /// <summary>Half as thick as a thigh and as the torso, and from the middle to the outside of an arm.</summary>
    const float ThighM = 0.09f, BackM = 0.16f, ElbowM = 0.25f;

    /// <summary>How somebody is held at the joints: seen from the side, a way ahead and up for each limb.</summary>
    /// <param name="HipM">The height of the hip, with the soles on the floor.</param>
    readonly record struct Pose(Vector2 Torso, Vector2 Head, Vector2 Thigh, Vector2 Shin, Vector2 UpperArm, Vector2 Forearm, float HipM, bool Seated);

    /// <summary>A way at so many degrees over straight ahead.</summary>
    static Vector2 At(float degrees) => new(MathF.Cos(degrees * MathF.PI / 180), MathF.Sin(degrees * MathF.PI / 180));

    /// <param name="posture">Of a crew, with the hands at the controls. Null: on a bench, with the hands on the knees.</param>
    static Pose PoseOf(CrewPosture? posture) => posture switch
    {
        CrewPosture.Reclining => new(At(145), At(108), At(14), At(-15), At(-50), At(28), 0.17f, true),
        CrewPosture.Sitting => new(At(96), At(90), At(28), At(-90), At(-65), At(12), 0.235f, true),
        CrewPosture.Standing => new(At(90), At(90), At(-90), At(-90), At(-76), At(35), ThighLongM + ShinLongM, false),
        _ => new(At(90), At(90), At(15), At(-90), At(-75), At(-17), 0.325f, true),
    };

    /// <summary>One of the crew at a post, looking ahead: on a seat, or standing on a plate. The feet are on the floor of its room, and the room is as long as the figure.</summary>
    /// <param name="personM">How tall the crew are.</param>
    /// <param name="over">How far its room is over what is under it: with more than a gap it stands on a pillar.</param>
    public static GroundModel3D MakeCrew(Vector3 size, CrewPosture posture, float personM, float over = 0)
    {
        var half = size / 2;
        var pose = PoseOf(posture);
        float person = personM / SoldierM;
        // From behind the helmet or the seat to the toes or the hands.
        var (back, front) = posture switch { CrewPosture.Reclining => (-0.84f, 0.92f), CrewPosture.Sitting => (-0.29f, 0.55f), _ => (-0.21f, 0.33f) };
        var hip = new Vector3(-(back + front) / 2 * person, 0, -half.Z + pose.HipM * person);
        var model = Fitting(half.Z);
        model.Box(new(-0.96f * half.X, -0.8f * half.Y, -half.Z), new(0.96f * half.X, 0.8f * half.Y, -half.Z + 0.015f), GroundPaint.SideDark);
        if (over > 0.05f)
            model.Box(new(-0.1f, -0.1f, -half.Z - over), new(0.1f, 0.1f, -half.Z), GroundPaint.Metal);
        if (pose.Seated)
        {
            float pan = hip.Z - ThighM * person, wide = 0.42f * size.Y;
            Vector3 torso = new(pose.Torso.X, 0, pose.Torso.Y), behind = Vector3.Cross(torso, Vector3.UnitY) * (BackM + 0.025f) * person;
            // In front the cushion goes up with the thighs.
            Vector3 rear = new(hip.X - 0.16f * person, 0, pan - 0.02f), edge = new(hip.X + 0.3f * person, 0, pan + (0.3f * pose.Thigh.Y - 0.01f) * person);
            model.Limb(rear, edge, Vector3.UnitY, wide, 0.025f, wide, 0.025f, GroundPaint.Canvas)
                .Limb(hip + behind, hip + behind + 0.6f * person * torso, Vector3.UnitY, wide, 0.025f * person, 0.9f * wide, 0.02f * person, GroundPaint.Canvas);
            foreach (int side in new[] { -1, 1 })
                model.Bar(new(rear.X + 0.05f, side * 0.7f * wide, rear.Z), new(rear.X + 0.05f, side * 0.7f * wide, -half.Z), 0.015f, GroundPaint.Metal).Bar(new(edge.X - 0.05f, side * 0.7f * wide, edge.Z - 0.02f), new(edge.X - 0.05f, side * 0.7f * wide, -half.Z), 0.015f, GroundPaint.Metal);
        }
        return model.Person(hip, Vector3.UnitX, person, MathF.Min(1, size.Y / (2 * ElbowM * person)), pose);
    }

    /// <summary>A soldier in some pose.</summary>
    /// <param name="hip">Between the hips.</param>
    /// <param name="ahead">Where the soldier looks: level, 1 long.</param>
    /// <param name="slim">Of the width, for a narrow seat.</param>
    GroundModel3D Person(Vector3 hip, Vector3 ahead, float size, float slim, Pose pose)
    {
        var left = Vector3.Cross(Vector3.UnitZ, ahead);
        Vector3 Way(Vector2 way) => size * (way.X * ahead + way.Y * Vector3.UnitZ);
        Vector3 Out(float m) => m * slim * size * left;
        void Part(Vector3 from, Vector3 to, float wide, float deep, float wideTo, float deepTo, GroundPaint paint) => Limb(from, to, left, wide * slim * size, deep * size, wideTo * slim * size, deepTo * size, paint);

        Vector3 torso = Way(pose.Torso), head = Way(pose.Head), shoulders = hip + TorsoLongM * torso;
        // The front of the torso, for the belts.
        var chest = Vector3.Cross(Vector3.Normalize(torso), -left) * size;
        foreach (int side in new[] { -1, 1 })
        {
            Vector3 joint = hip + Out(0.1f * side), knee = joint + ThighLongM * Way(pose.Thigh), sole = knee + ShinLongM * Way(pose.Shin), shin = Way(pose.Shin), toes = Vector3.Cross(Vector3.Normalize(shin), left) * size;
            if (Vector3.Dot(toes, ahead) + Vector3.Dot(toes, Vector3.UnitZ) < 0)
                toes = -toes;
            Part(joint, knee + 0.05f * Way(pose.Thigh), 0.085f, ThighM, 0.075f, 0.075f, GroundPaint.SideDark);
            Part(knee, sole - 0.08f * shin, 0.07f, 0.07f, 0.06f, 0.06f, GroundPaint.SideDark);
            // The boot, which goes along the sole.
            Part(sole - 0.05f * shin - 0.08f * toes, sole - 0.05f * shin + 0.16f * toes, 0.065f, 0.05f, 0.06f, 0.04f, GroundPaint.Dark);
            Vector3 shoulder = hip + 0.57f * torso + Out(0.205f * side), elbow = shoulder + 0.27f * Way(pose.UpperArm), hand = elbow + 0.23f * Way(pose.Forearm);
            Part(shoulder, elbow, 0.045f, 0.06f, 0.04f, 0.05f, GroundPaint.Side);
            Part(elbow - 0.03f * Way(pose.Forearm), hand, 0.04f, 0.045f, 0.035f, 0.035f, GroundPaint.Side);
            Part(hand, hand + 0.07f * Way(pose.Forearm), 0.032f, 0.032f, 0.028f, 0.025f, GroundPaint.Skin);
            if (pose.Seated)
                Part(hip + 0.1f * torso + (BackM + 0.002f) * chest + Out(0.075f * side), hip + 0.62f * torso + (BackM - 0.018f) * chest + Out(0.09f * side), 0.018f, 0.008f, 0.018f, 0.008f, GroundPaint.Dark);
        }
        Part(hip - 0.07f * torso, hip + 0.1f * torso, 0.16f, 0.13f, 0.16f, 0.14f, GroundPaint.SideDark);
        Part(hip + 0.08f * torso, shoulders, 0.155f, 0.15f, 0.165f, 0.14f, GroundPaint.Side);
        // As those of the soldier: the face, and the helmet over it, which is narrower at its top.
        Part(shoulders - 0.04f * head, shoulders + 0.17f * head, 0.12f, 0.13f, 0.13f, 0.14f, GroundPaint.Skin);
        Part(shoulders + 0.15f * head, shoulders + 0.27f * head, 0.19f, 0.2f, 0.18f, 0.19f, GroundPaint.Side);
        Part(shoulders + 0.27f * head, shoulders + HeadLongM * head, 0.18f, 0.19f, 0.11f, 0.12f, GroundPaint.Side);
        return this;
    }

    /// <summary>A box from one point to another that can be thicker at one end.</summary>
    /// <param name="across">Square to its way, 1 long: along its width. Its depth is square to both.</param>
    GroundModel3D Limb(Vector3 from, Vector3 to, Vector3 across, float wide, float deep, float wideTo, float deepTo, GroundPaint paint)
    {
        var way = Vector3.Normalize(to - from);
        var over = Vector3.Cross(way, across);
        Vector3 P(bool end, int side, int up) => (end ? to : from) + side * (end ? wideTo : wide) * across + up * (end ? deepTo : deep) * over;
        foreach (int s in new[] { -1, 1 })
        {
            Facing(P(false, s, -1), P(true, s, -1), P(true, s, 1), P(false, s, 1), s * across, paint);
            Facing(P(false, -1, s), P(true, -1, s), P(true, 1, s), P(false, 1, s), s * over, paint);
        }
        Facing(P(false, -1, -1), P(false, 1, -1), P(false, 1, 1), P(false, -1, 1), -way, paint);
        Facing(P(true, -1, -1), P(true, 1, -1), P(true, 1, 1), P(true, -1, 1), way, paint);
        return this;
    }
}

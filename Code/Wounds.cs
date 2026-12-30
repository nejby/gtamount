using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// Where people have been shot: a mark of blood on the part of them that was hit, which goes where that goes.
/// Shots stop at the capsule round them, so what a weapon leaves there of its own accord hangs in front of them.
public sealed partial class Ped
{
	/// The most marks on one of them, how big one is, inches, and how far off it's worth having, metres.
	const int MostWounds = 10;
	const float WoundSize = 5f, WoundsSeen = 60f;

	/// From the middle of a limb out to where a mark's thrown from, and how far it goes in, inches.
	const float WoundOut = 11f, WoundDepth = 13f;

	sealed record Wound( GameObject Object, string Bone, Transform Place );

	readonly List<Wound> wounds = new();
	static List<DecalDefinition> bloodMarks;

	/// The engine's own marks for shots in flesh.
	static List<DecalDefinition> BloodMarks
	{
		get
		{
			if ( bloodMarks is { Count: > 0 } && bloodMarks[0].IsValid ) return bloodMarks;
			return bloodMarks = Enumerable.Range( 1, 7 ).Select( i => ResourceLibrary.Get<DecalDefinition>( $"decals/impact/flesh/decal_impact_flesh_0{i}.decal" ) ).Where( d => d is not null ).ToList();
		}
	}

	/// Shot: where on what's round them, and which way it was going, both as they stand.
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Unreliable )]
	void Wounded( Vector3 at, Vector3 way )
	{
		if ( Application.IsDedicatedServer || !renderer.IsValid() || renderer.Model is not { } body || Scene.Camera is not { } camera ) return;
		if ( (camera.WorldPosition - WorldPosition).Length > WoundsSeen * Metre || BloodMarks is not { Count: > 0 } marks ) return;
		at = WorldTransform.PointToWorld( at );
		way = WorldTransform.NormalToWorld( way ).Normal;

		// The limb the shot goes nearest to the middle of.
		string bone = null;
		Vector3 middle = default;
		float nearest = float.MaxValue;
		foreach ( var end in body.Bones.AllBones )
		{
			if ( end.Parent is not { } start || start.Parent is null || Headless && end.Name == PedModelLoader.Head ) continue;
			if ( !renderer.TryGetBoneTransform( start.Name, out var a ) || !renderer.TryGetBoneTransform( end.Name, out var b ) ) continue;
			for ( int i = 0; i <= 4; i++ )
			{
				var point = Vector3.Lerp( a.Position, b.Position, i / 4f );
				float along = MathF.Max( 0f, (point - at).Dot( way ) ), off = (at + way * along - point).Length;
				if ( off >= nearest ) continue;
				(nearest, bone, middle) = (off, i > 2 ? end.Name : start.Name, at + way * along);
			}
		}
		if ( bone is null || !renderer.TryGetBoneTransform( bone, out var limb ) ) return;

		while ( wounds.Count >= MostWounds ) { wounds[0].Object?.Destroy(); wounds.RemoveAt( 0 ); }
		var go = new GameObject( GameObject, true, "wound" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		var decal = go.Components.Create<Decal>();
		decal.Decals = new() { Random.Shared.FromList( marks ) };
		// The marks are two inches wide.
		decal.Scale = WoundSize / 2f * Random.Shared.Float( 0.8f, 1.25f );
		decal.Rotation = Random.Shared.Float( 0f, 360f );
		decal.Depth = WoundDepth;
		decal.AttenuationAngle = 0.4f;
		decal.Transient = true;
		go.WorldTransform = new Transform( middle - way * WoundOut, Rotation.LookAt( way ) );
		wounds.Add( new Wound( go, bone, limb.WithScale( 1f ).ToLocal( go.WorldTransform ) ) );
	}

	/// Keeps the marks on their limbs.
	void CarryWounds()
	{
		for ( int i = wounds.Count - 1; i >= 0; i-- )
		{
			var wound = wounds[i];
			if ( !wound.Object.IsValid() ) wounds.RemoveAt( i );
			else if ( renderer.TryGetBoneTransform( wound.Bone, out var limb ) ) wound.Object.WorldTransform = limb.WithScale( 1f ).ToWorld( wound.Place );
		}
	}
}

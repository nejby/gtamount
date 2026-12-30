using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// People on the ground, dead or not: nobody bumps into them, but shots and blows do hit them, and they jerk with it, as in the
/// game. What's round them standing up is off by then, and shots would go on into the road and leave their mark there.
public sealed partial class Ped
{
	/// Movements that leave them lying. Each has one of its own for being hit after it.
	internal static readonly string[] Falls = { "shot_front", "shot_chest", "shot_face", "shot_stomach", "shot_behind", "fall_front", "fall_back", "down_front", "down_back" };

	internal const string Jolted = "jolt_";

	/// Their limbs: from which bone to which, and how thick, inches.
	static readonly (string From, string To, float Thick)[] LimbBones =
	{
		("swaist", "storso", 7f), ("storso", "shead", 6.5f),
		("supperarmr", "slowerarmr", 3.5f), ("slowerarmr", "srhand", 3.5f), ("supperarml", "slowerarml", 3.5f), ("slowerarml", "slhand", 3.5f),
		("supperlegr", "slowerlegr", 5f), ("slowerlegr", "sfootr", 4f), ("supperlegl", "slowerlegl", 5f), ("slowerlegl", "sfootl", 4f),
	};

	sealed class Limb
	{
		public GameObject Object;
		public string Bone;
		public Vector3 Middle;
		public bool Flesh;
	}

	/// Off their feet, for shots to find them down there.
	[Sync( SyncFlags.FromHost )] public bool Lying { get; private set; }

	List<Limb> limbs;
	float playedAt;

	/// Has their limbs there to be hit for as long as they're on the ground. Every computer's: each player's shots are traced on their own.
	void CarryLimbs()
	{
		if ( Networking.IsHost ) Lying = doing is Doing.Thrown or Doing.Down or Doing.Rise or Doing.Dead && !overboard;
		if ( !Lying )
		{
			if ( limbs is null ) return;
			foreach ( var limb in limbs ) limb.Object?.Destroy();
			limbs = null;
			return;
		}
		limbs ??= MakeLimbs();
		foreach ( var limb in limbs )
		{
			if ( !limb.Object.IsValid() || !renderer.TryGetBoneTransform( limb.Bone, out var bone ) ) continue;
			bone = bone.WithScale( 1f );
			var was = limb.Object.WorldTransform;
			if ( (was.Position - bone.Position).Length > 0.1f || was.Rotation.Distance( bone.Rotation ) > 0.5f ) limb.Object.WorldTransform = bone;
			else if ( !limb.Flesh ) limb.Flesh = MakeFlesh( limb );
		}
	}

	List<Limb> MakeLimbs()
	{
		var made = new List<Limb>();
		if ( !renderer.IsValid() || renderer.Model is not { } body ) return made;
		string Named( string name ) => body.Bones.AllBones.FirstOrDefault( b => b.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )?.Name;
		foreach ( var (from, to, thick) in LimbBones )
		{
			if ( Named( from ) is not { } start || Named( to ) is not { } end || !renderer.TryGetBoneTransform( start, out var a ) || !renderer.TryGetBoneTransform( end, out var b ) ) continue;
			// Bones only turn: where the next one is in this one's space stays the same.
			var along = a.WithScale( 1f ).PointToLocal( b.Position );
			// As far as the top of the head.
			if ( to == "shead" && !Headless ) along += along.Normal * model.HeadSize * 1.4f;
			var go = new GameObject( GameObject, true, "limb" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.WorldTransform = a.WithScale( 1f );
			var box = go.AddComponent<ManualHitbox>( false );
			box.Target = GameObject;
			box.Shape = ManualHitbox.HitboxShape.Capsule;
			box.Radius = thick;
			box.CenterB = along;
			box.Enabled = true;
			made.Add( new Limb { Object = go, Bone = start, Middle = along * 0.5f } );
		}
		return made;
	}

	/// Limbs start out as nothing in particular, which shots leave marks in as in concrete, and only a trace gets at what they're
	/// made of. False if it's not there to be found yet.
	bool MakeFlesh( Limb limb )
	{
		var middle = limb.Object.WorldTransform.PointToWorld( limb.Middle );
		bool found = false;
		foreach ( var hit in Scene.Trace.Ray( middle + Vector3.Up * 20f, middle ).UseHitboxes().RunAll() )
		{
			if ( hit.Hitbox is not { Body: { } body } box || box.GameObject != GameObject ) continue;
			foreach ( var shape in body.Shapes ) shape.Surface = Flesh;
			found |= (body.Position - limb.Object.WorldPosition).Length < 1f;
		}
		return found;
	}

	/// Hit on the ground: a jerk, and back to how they lay. Not while they're still falling, or getting up.
	void Jolt()
	{
		if ( playing is null ) return;
		var fall = playing.StartsWith( Jolted ) ? playing[Jolted.Length..] : playing;
		if ( !Falls.Contains( fall ) || !model.Lengths.ContainsKey( Jolted + fall ) ) return;
		if ( playing == fall && Time.Now < playedAt + Length( fall ) * 0.95f ) return;
		Play( Jolted + fall, 1f, true );
	}

	/// A corpse's been hit: nothing left to hurt, but it bleeds.
	void HitDead( in DamageInfo damage )
	{
		if ( damage.Tags is { } tags && (tags.Has( "impact" ) || tags.Has( "burn" ) || tags.Has( "explosion" )) ) return;
		var who = Culprit.Of( damage.Attacker );
		bool shot = damage.Tags?.Has( "bullet" ) == true;
		var struck = damage.Position == default ? WorldPosition + Vector3.Up * 6f : damage.Position;
		var eye = damage.Origin != default ? damage.Origin : who.IsValid() ? who.WorldPosition + Vector3.Up * 64f : struck + Vector3.Up * 40f;
		var way = (struck - eye).Length > 1f ? (struck - eye).Normal : Vector3.Down;
		Everyone.See( Sight.Blood, struck, -way, 1 );
		if ( GameWeapon.Of( damage.Weapon ) == "bat" ) Everyone.Hear( "bat_hit_left", struck, 0.9f, Random.Shared.Float( 0.95f, 1.05f ), 30f );
		if ( shot ) Wounded( WorldTransform.PointToLocal( struck ), WorldTransform.NormalToLocal( way ) );
		Jolt();
	}
}

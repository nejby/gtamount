using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// The army tank's gun, for a player who drives it. The turret comes round to where they look, at the game's pace; the
/// left mouse button fires a shell, straight ahead of the barrel and up or down only to meet a car it's all but pointing
/// at, that goes off where it lands, or 60 metres on. And cars it runs into blow up. As in the game, the army's own
/// drivers never shoot with it.
[Title( "GTA III Tank Gun" ), Category( "GTA III" ), Icon( "target" )]
public sealed class TankGun : Component, Component.ICollisionListener
{
	const float Metre = DffModelLoader.Scale;

	/// The turret's part of the car: the game made do with the windscreen's name for it.
	internal const string Turret = "windscreen";

	/// From what the turret turns on to the end of the barrel: ahead, and up from the middle of the tank, metres.
	const float Barrel = 3.207f, MuzzleHeight = 1.979f;

	/// How far a shell goes, how far its blast reaches, and within what everything on wheels is done for, metres.
	const float Range = 60f, Reach = 10f, Ruin = 5f;
	const float Damage = 200f;

	/// Between shots, seconds.
	const float Reload = 0.8f;

	/// How fast the turret turns, degrees a second.
	const float TurnSpeed = 43f;

	/// What a shot does to the tank itself: back and up, metres a second.
	const float Kick = 3f, Lift = 2.5f;

	/// Cars it hits faster than this blow up, metres a second.
	const float CrushSpeed = 5f;

	/// Which way the gun's to point, degrees to the left of straight ahead.
	[Sync( SyncFlags.FromHost )] float Aim { get; set; }

	/// Which way it does.
	internal float Angle { get; private set; }

	GameObject turret;
	BaseChair seat;
	CarBody shell;
	Rigidbody body;
	float told, speed;
	TimeSince sinceTold = 1f, sinceShot = 10f, sinceFired = 10f;
	readonly List<CarBody> crushed = new();
	readonly SfxVoice turning = new( "tank_turret", 40f, 12f );

	protected override void OnStart()
	{
		turret = GameObject.Children.Find( c => c.Name == $"part_{Turret}" );
		seat = GetComponent<BaseChair>();
		shell = GetComponent<CarBody>();
		body = GetComponent<Rigidbody>();
	}

	protected override void OnDisabled() => turning.Stop();

	PlayerController Gunner => seat.IsValid() && shell.IsValid() && !shell.Exploded ? seat.GetOccupant() : null;

	protected override void OnUpdate()
	{
		if ( !turret.IsValid() ) return;
		float to = Aim;
		if ( Gunner is { IsProxy: false } && Scene.Camera is { } camera )
		{
			// At what's in the middle of the picture, some way off: the camera's behind the tank, not in the turret.
			var view = camera.View;
			var look = WorldTransform.PointToLocal( view.Position + view.Rotation.Forward * Range * Metre ) - turret.LocalPosition;
			to = MathF.Atan2( look.y, look.x ).RadianToDegree();
			if ( sinceTold > 0.08f && MathF.Abs( Between( told, to ) ) > 0.5f )
			{
				(told, sinceTold) = (to, 0);
				Point( to );
			}
			if ( Input.Pressed( "attack1" ) && sinceShot > Reload )
			{
				sinceShot = 0;
				Fire( Angle );
			}
		}

		float most = TurnSpeed * Time.Delta, turn = Math.Clamp( Between( Angle, to ), -most, most );
		Angle = Between( 0f, Angle + turn );
		turret.LocalRotation = Rotation.FromYaw( Angle );
		// Higher the faster it goes round.
		float pace = Time.Delta > 0f ? MathF.Abs( turn ) / Time.Delta / TurnSpeed : 0f;
		turning.Update( turret.WorldPosition, pace > 0.05f ? 0.35f + 0.2f * pace : 0f, 0.8f + 0.25f * pace );
	}

	/// How far round it is from one to the other, the short way: more to the left, less to the right.
	static float Between( float from, float to )
	{
		float turn = (to - from) % 360f;
		return turn > 180f ? turn - 360f : turn < -180f ? turn + 360f : turn;
	}

	bool IsGunner( Connection who ) => Gunner is { } gunner && (gunner.Network.Owner is { } owner ? owner == who : !gunner.IsProxy);

	[Rpc.Host( NetFlags.Unreliable )]
	void Point( float to )
	{
		if ( IsGunner( Rpc.Caller ) && float.IsFinite( to ) ) Aim = to;
	}

	[Rpc.Host]
	void Fire( float angle )
	{
		if ( !IsGunner( Rpc.Caller ) || !float.IsFinite( angle ) || sinceFired < Reload * 0.8f ) return;
		sinceFired = 0;
		Shoot( angle );
	}

	/// The host's: a shell, that way.
	internal void Shoot( float angle )
	{
		var by = Gunner?.GameObject;
		var ahead = Rotation.FromYaw( angle ).Forward;
		var middle = turret.LocalPosition.WithZ( MuzzleHeight * Metre );
		var pivot = WorldTransform.PointToWorld( middle );
		var muzzle = WorldTransform.PointToWorld( middle + ahead * Barrel * Metre );
		var way = WorldRotation * ahead;
		var to = Meet( muzzle, way );

		// From the turret, not the end of the barrel, which may be through a wall.
		SceneTraceResult Trace( Vector3 from, Vector3 there ) => Scene.Trace.Ray( from, there ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "water", "debris" ).Run();
		var hit = Trace( pivot, muzzle );
		if ( !hit.Hit ) hit = Trace( muzzle, to );
		var at = hit.Hit ? hit.HitPosition - (hit.HitPosition - muzzle) * 0.04f : to;

		if ( body.IsValid() ) body.Velocity += (Vector3.Up * Lift - way * Kick) * Metre;
		Everyone.See( Sight.Shell, muzzle, at - muzzle, 0 );
		Blast.Make( GameObject, at, Reach * Metre, Damage, by: by );
		foreach ( var car in Scene.GetAllComponents<CarBody>().ToList() )
			if ( car != shell && (car.Nearest( at ) - at).Length < Ruin * Metre ) car.Ruin( by );
		foreach ( var crowd in Scene.GetAllComponents<MapPeds>() ) crowd.Explosion( at );
	}

	/// Where it's going: level with the tank, but for a car that's all but in the way.
	Vector3 Meet( Vector3 muzzle, Vector3 way )
	{
		var to = muzzle + way * Range * Metre;
		var flat = way.WithZ( 0 ).Normal;
		CarBody best = null;
		float nearest = Range * Metre;
		foreach ( var car in Scene.GetAllComponents<CarBody>() )
		{
			if ( car == shell || car.Exploded ) continue;
			var off = car.WorldPosition - muzzle;
			float along = off.WithZ( 0 ).Dot( flat ), beside = (off.WithZ( 0 ) - flat * along).Length;
			float wide = (car.GetComponent<ModelRenderer>()?.Model?.Bounds.Size.Length ?? 200f) * 0.5f;
			// Not one that's far up or down.
			if ( along < Metre || along >= nearest || beside > wide || MathF.Abs( off.z - way.z * along ) * 3f > along ) continue;
			(best, nearest) = (car, along);
		}
		return best is null ? to : to.WithZ( muzzle.z + (best.WorldPosition.z + 0.3f * Metre - muzzle.z) * (Range * Metre * way.WithZ( 0 ).Length / nearest) );
	}

	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( !Networking.IsHost || MathF.Max( speed, body.IsValid() ? body.Velocity.Length : 0f ) < CrushSpeed * Metre ) return;
		if ( collision.Other.GameObject?.GetComponentInParent<CarBody>() is { Exploded: false } car && car != shell && !crushed.Contains( car ) ) crushed.Add( car );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		// Not while the engine's in the middle of telling who's touched whom.
		foreach ( var car in crushed )
		{
			if ( !car.IsValid() || car.GetComponent<TankGun>() is not null ) continue;
			car.Ruin( Gunner?.GameObject );
			car.Explode();
		}
		crushed.Clear();
		speed = body.IsValid() ? body.Velocity.Length : 0f;
	}
}

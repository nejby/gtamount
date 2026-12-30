using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// How the police drive after somebody. By road until they're close; then straight at them, to get in front, or, the
/// more stars there are the more often, into them.
public sealed partial class TrafficCar
{
	/// From how near they leave the road for whoever they're after, and how far off they give that up, metres.
	const float CloseIn = 30f, FallBack = 50f;

	/// How often they ram rather than block, by the stars; and how fast they go, metres a second.
	static readonly float[] Rams = { 0f, 0f, 0.25f, 0.5f, 0.75f, 0.75f, 0.75f };
	static readonly float[] Fastest = { 0f, 20.8f, 28f, 31f, 33f, 35f, 36f };

	bool closing, ram;
	float hidden, heldUp, slowFor, veer;

	/// The car whoever they're after is in, or null.
	GameObject TheirCar => Mission is { For: Callout.Kind.Chase, Suspect: { } who } ? PassengerSeat.RideOf( who ) : null;

	/// In a car that's getting away: no use in getting out.
	bool Riding => TheirCar.IsValid() && slowFor < 1f;

	/// How fast to go after them: slower close by, for a star or two, slower still if they're on foot.
	float PaceFor( int stars, bool riding, float distance ) => stars switch
	{
		<= 0 => 12f,
		1 when riding => distance < 10f ? 15f : distance < 20f ? 18.5f : 20.8f,
		1 => distance < 20f ? 6f : distance < 40f ? 11f : 20.8f,
		2 when riding => distance < 10f ? 22.5f : distance < 20f ? 25f : 28f,
		2 => distance < 20f ? 6f : distance < 40f ? 15f : 28f,
		_ => riding || distance > 40f ? Fastest[Math.Min( stars, 6 )] : distance > 20f ? 17f : 8f,
	};

	/// Keeps an eye on what they're doing, every tick of the chase.
	void Watch( float dt )
	{
		if ( Mission is not { For: Callout.Kind.Chase } mission || !mission.Suspect.IsValid() ) return;
		int stars = MapWanted.LevelOf( mission.Suspect );
		var car = TheirCar;
		bool still = car.IsValid() && ((car.GetComponent<Rigidbody>()?.Velocity.Length ?? 0f) < 2.5f * Metre || car.WorldRotation.Up.z < 0.2f);
		slowFor = still ? slowFor + dt : 0f;
		float distance = (mission.Suspect.WorldPosition - WorldPosition).WithZ( 0 ).Length / Metre;
		// On foot, they may be well off the road: it's where that comes nearest that it stops.
		if ( !car.IsValid() && distance < AsNear ) distance = MathF.Min( distance, ToNearest( mission ) );
		cruise = PaceFor( stars, car.IsValid(), distance );
		// One star isn't worth waking the neighbours for.
		if ( sounds.IsValid() && sounds.Siren != stars > 1 ) sounds.Siren = stars > 1;
	}

	/// Straight after a car that's near. False if it's to go by the road.
	bool Pursue( float speed, float dt, bool look )
	{
		if ( parked || TheirCar is not { } car || !car.IsValid() || MapWanted.IsBusted( Mission.Suspect ) ) { closing = false; return false; }
		var to = car.WorldPosition - WorldPosition;
		float distance = to.WithZ( 0 ).Length / Metre;
		// They've been brought to a stop: the rest is on foot.
		if ( !Riding && distance < Mission.Near ) { closing = false; return false; }
		if ( look )
		{
			bool open = MathF.Abs( to.z ) < 5f * Metre && Open( car );
			hidden = open ? 0f : hidden + dt * 5f;
			if ( !closing && open && distance < CloseIn )
			{
				closing = true;
				ram = Random.Shared.Float() < Rams[Math.Clamp( MapWanted.LevelOf( Mission.Suspect ), 0, 6 )];
				reversing = heldUp = 0f;
			}
		}
		if ( closing && (distance > FallBack || hidden > 1.5f) ) { closing = false; Rejoin(); }
		// Not off the end of the lift bridge.
		if ( !closing || LiftBridge.Closed && LiftBridge.IsOn( WorldPosition + WorldRotation.Forward * 12f * Metre, 8f ) ) return false;

		var theirs = car.GetComponent<Rigidbody>()?.Velocity.WithZ( 0 ) ?? Vector3.Zero;
		float their = theirs.Length / Metre;
		var box = car.GetComponent<ModelRenderer>()?.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 150f );
		float room = (halfLength + box.Size.x * 0.5f) / Metre;
		var way = their > 1f ? theirs.Normal : car.WorldRotation.Forward.WithZ( 0 ).Normal;
		// Where they'll be by the time it gets there; to block them, a length or so further on.
		var goal = car.WorldPosition + theirs * Math.Clamp( distance / MathF.Max( 8f, speed + 4f ), 0f, 1.2f );
		if ( !ram && their > 2f ) goal += way * (room + 2f) * Metre;

		if ( look ) veer = Clearest( (goal - WorldPosition).WithZ( 0 ).Normal, car, speed );
		var heading = Rotation.FromYaw( veer ) * (goal - WorldPosition).WithZ( 0 );
		var local = WorldRotation.Inverse * heading.WithZ( 0 );
		local.x += halfLength * 0.6f;
		float across = -local.y, square = local.x * local.x + across * across;
		float radius = MathF.Abs( across ) < 0.5f ? 10000f : square / (2f * MathF.Abs( across )) / Metre;
		float steer = MathF.Abs( across ) < 0.5f ? 0f : steeringFor( square / (2f * across) );
		if ( local.x < 0 ) steer = across < 0 ? -1f : 1f;

		float top = MathF.Min( cruise, MathF.Max( 5f, MathF.Sqrt( 8f * radius ) ) );
		if ( local.x < 0 ) top = MathF.Min( top, 6f );
		float ahead = to.WithZ( 0 ).Dot( way ) / Metre;
		// In front of them: slows down, for them to have to.
		if ( !ram && ahead < -room * 0.5f && ahead > -14f && MathF.Abs( to.Dot( way.Cross( Vector3.Up ) ) ) < 3.5f * Metre ) top = MathF.Min( top, MathF.Max( 0f, their - 5f ) );
		// They've stopped: alongside, and out.
		else if ( slowFor > 0.4f ) top = MathF.Min( top, MathF.Sqrt( 2f * 6f * MathF.Max( 0f, distance - room - 1.5f ) ) );
		target = top;
		why = ram ? "ramming" : "blocking";

		heldUp = target > 3f && MathF.Abs( speed ) < 0.8f && reversing <= 0f ? heldUp + dt : 0f;
		if ( heldUp > 1.6f ) { reversing = 1.4f; heldUp = 0f; }
		if ( reversing > 0f )
		{
			reversing -= dt;
			setInput( 0f, speed > -5f ? 0.8f : 0f, -steer, false, false );
			Wake( speed );
			drive();
			return true;
		}
		float error = target - speed;
		if ( error > 0.15f )
		{
			Wake( speed );
			setInput( Math.Clamp( 0.25f + error * 0.25f, 0f, 1f ), 0f, steer, false, false );
		}
		else setInput( 0f, error < -1f && speed > 0.5f ? Math.Clamp( -error * 0.25f, 0.1f, 1f ) : 0f, steer, false, false );
		drive();
		return true;
	}

	/// Whether there's nothing but the odd car between it and them.
	bool Open( GameObject car )
	{
		var up = Vector3.Up * 45f;
		return !Scene.Trace.Ray( WorldPosition + up, car.WorldPosition + up ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().Run().Hit;
	}

	/// The way nearest to straight there that isn't into something: degrees to one side.
	float Clearest( Vector3 straight, GameObject car, float speed )
	{
		float reach = Math.Clamp( 4f + MathF.Abs( speed ) * 0.7f, 6f, 16f ) * Metre + halfLength;
		var from = WorldPosition + Vector3.Up * 32f;
		foreach ( float angle in new[] { 0f, 18f, -18f, 38f, -38f, 65f, -65f } )
		{
			var hit = Scene.Trace.Sphere( 22f, from, from + Rotation.FromYaw( angle ) * straight * reach ).IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( car ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).Run();
			if ( !hit.Hit || hit.Normal.z > 0.6f || (hit.HitPosition - WorldPosition).Length > (car.WorldPosition - WorldPosition).Length ) return angle;
		}
		return 0f;
	}
}

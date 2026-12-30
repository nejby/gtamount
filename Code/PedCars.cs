using System;
using Sandbox;

namespace GTA3;

/// Getting out of cars and into them, with the game's own animations. Those start or end sitting, off to one side
/// of where the person stands by the door: lined up with the seat, the rest follows.
public sealed partial class Ped
{
	/// How long they take to line themselves up with the door, seconds.
	const float Align = 0.3f;

	GameObject ride;
	string rideUse;
	Vector3 rideAt, rideBase, rideGround, rideStart;
	Rotation rideTurn;
	float rideFrom;
	bool rideFree;
	Action rideThen;

	/// On their way in or out of a car.
	internal bool Boarding => doing is Doing.Exit or Doing.Enter;

	/// The side of the car they belong on.
	internal bool LeftHand { get; private set; } = true;

	/// Which side that is, without having got out at a door.
	internal void Sit( bool left ) => LeftHand = left;

	/// Out of a car, from where they sit in it (where their feet would be, standing), and then whatever they do next.
	/// False if there's no such animation.
	internal bool GetOut( GameObject car, Vector3 seat, string use, bool left, Action then )
	{
		if ( !car.IsValid() || !model.Shifts.TryGetValue( use, out var shift ) ) return false;
		Take( car, seat - Rotation.FromYaw( car.WorldRotation.Yaw() ) * shift.Start, use, left, then );
		doing = Doing.Exit;
		rideFrom = Time.Now;
		Play( use, 1f, true );
		FollowRide( 0f );
		return true;
	}

	/// Into a car, to sit there, and then <paramref name="done"/>.
	internal bool Board( GameObject car, Vector3 seat, string use, bool left, Action done )
	{
		if ( !OnFeet || !car.IsValid() || !model.Shifts.TryGetValue( use, out var shift ) ) return false;
		Take( car, seat - Rotation.FromYaw( car.WorldRotation.Yaw() ) * shift.End, use, left, done );
		doing = Doing.Enter;
		rideFrom = Time.Now + Align;
		rideStart = WorldPosition;
		Play( "walk" );
		return true;
	}

	void Take( GameObject car, Vector3 place, string use, bool left, Action then )
	{
		enemy = null;
		watched = null;
		alarm = null;
		Holster();
		ride = car;
		rideUse = use;
		rideThen = then;
		rideFree = false;
		rideTurn = Rotation.FromYaw( car.WorldRotation.Yaw() );
		rideAt = rideTurn.Inverse * (place - car.WorldPosition);
		LeftHand = left;
		Solid( false );
	}

	/// Keeps by the car, between the height of its seat (0) and the ground (1).
	void FollowRide( float down )
	{
		if ( !rideFree )
		{
			if ( ride.IsValid() ) rideTurn = Rotation.FromYaw( ride.WorldRotation.Yaw() );
			if ( ride.IsValid() ) rideBase = ride.WorldPosition + rideTurn * rideAt;
			else rideFree = true;
			rideGround = Ground( Scene, rideBase + Vector3.Up * 40f ) ?? rideBase;
		}
		WorldRotation = rideTurn;
		WorldPosition = rideBase.WithZ( MathX.Lerp( rideBase.z, rideGround.z, down ) );
	}

	void Exiting()
	{
		float gone = Time.Now - rideFrom, length = Length( rideUse );
		bool thrown = rideUse.StartsWith( "car_jacked" );
		// Once they're on the ground it can drive off without them.
		if ( thrown && gone > 0.55f ) rideFree = true;
		FollowRide( rideUse == "car_crawl" ? 1f : Math.Clamp( gone / (thrown ? 0.8f : length), 0f, 1f ) );
		if ( gone < length ) return;

		var left = ride;
		ride = null;
		WorldPosition = rideGround;
		if ( thrown )
		{
			// Lying where that left them: up again.
			if ( model.Shifts.TryGetValue( rideUse, out var lies ) && model.Shifts.TryGetValue( "up_front", out var up ) )
			{
				var by = WorldRotation * (lies.End - up.Start).WithZ( 0 );
				var next = WorldPosition + by * Room( by );
				WorldPosition = Ground( Scene, next + Vector3.Up * 24f ) ?? next;
			}
			doing = Doing.Rise;
			until = Time.Now + Length( "up_front" );
			Play( "up_front" );
			return;
		}
		// Not in the way of anything until they're clear of it: a car that's being pushed off somebody moves.
		leaving = left;
		leftAt = Time.Now;
		if ( !leaving.IsValid() ) Solid( true );
		Then();
	}

	/// The car they've just got out of, while they're still up against it.
	GameObject leaving;
	float leftAt;

	/// Whether that's this one, which can't run them over yet.
	internal bool JustLeft( GameObject car ) => leaving.IsValid() && leaving == car;

	/// Close by a car of their own, which isn't to be pushed about.
	internal void Pass( GameObject car )
	{
		leaving = car;
		leftAt = Time.Now;
		if ( collider.Enabled ) Solid( false );
	}

	void ClearOf()
	{
		var box = leaving.GetComponent<ModelRenderer>()?.Model?.Bounds ?? default;
		var at = leaving.WorldTransform.PointToLocal( WorldPosition );
		if ( Time.Now < leftAt + 4f && at.x > box.Mins.x - 16f && at.x < box.Maxs.x + 16f && at.y > box.Mins.y - 16f && at.y < box.Maxs.y + 16f ) return;
		leaving = null;
		if ( OnFeet ) Solid( true );
	}

	/// A step, along the side of a car rather than into it: they'd push it about.
	Vector3 RoundCars( Vector3 by )
	{
		var flat = by.WithZ( 0 );
		float length = flat.Length;
		if ( length < 0.01f ) return by;
		var from = WorldPosition + Vector3.Up * 30f;
		var hit = Scene.Trace.Sphere( 12f, from, from + flat / length * (length + 4f) ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", "trigger", "water", "debris", Tag ).Run();
		if ( !hit.Hit || hit.GameObject?.GetComponentInParent<CarBody>() is not { } car ) return by;
		// Up against it already: only away from it.
		var normal = hit.StartedSolid ? OutOf( car ) : hit.Normal.WithZ( 0 ).Normal;
		float into = flat.Dot( normal );
		return into >= 0 ? by : by - normal * into;
	}

	/// The nearest way out from the side of a car.
	Vector3 OutOf( CarBody car )
	{
		var at = car.WorldTransform.PointToLocal( WorldPosition );
		var half = (car.GetComponent<ModelRenderer>()?.Model?.Bounds.Size ?? new Vector3( 160f, 70f, 50f )) * 0.5f;
		return MathF.Abs( at.x ) / half.x > MathF.Abs( at.y ) / half.y ? car.WorldRotation.Forward * MathF.Sign( at.x ) : car.WorldRotation.Left * (at.y >= 0 ? 1f : -1f);
	}

	void Entering( float dt )
	{
		if ( !ride.IsValid() ) { Settle(); Resume(); return; }
		if ( Time.Now < rideFrom )
		{
			float t = 1f - (rideFrom - Time.Now) / Align;
			var turned = WorldRotation;
			FollowRide( 1f );
			WorldPosition = Vector3.Lerp( rideStart, WorldPosition, t );
			WorldRotation = Rotation.Slerp( turned, rideTurn, Math.Clamp( dt * 12f, 0f, 1f ) );
			return;
		}
		if ( playing != rideUse ) Play( rideUse, 1f, true );
		float gone = (Time.Now - rideFrom) / Length( rideUse );
		FollowRide( 1f - Math.Clamp( gone, 0f, 1f ) );
		if ( gone >= 1f ) Then();
	}

	/// On with what they got out, or in, for.
	void Then()
	{
		var then = rideThen;
		rideThen = null;
		ride = null;
		doing = Doing.Stand;
		until = Time.Now;
		if ( then is null ) Resume();
		else then();
	}

	/// Interrupted half way in or out: standing by the car.
	void Settle()
	{
		if ( !Boarding ) return;
		ride = null;
		rideThen = null;
		WorldPosition = rideGround;
		doing = Doing.Stand;
		until = Time.Now;
		Solid( true );
	}
}

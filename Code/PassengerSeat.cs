using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using NVector3 = System.Numerics.Vector3;

namespace GTA3;

/// A seat in a car other than the driver's, for another player. Made when somebody gets in and gone when they've got
/// out. It isn't part of the car but goes along with it: whatever's joined to a car hands its controls to whoever sat
/// down first, and puts away the guns of everyone in it. This way the driver keeps the wheel and the others their guns,
/// which they fire out of the window on their own side.
[Hide]
public sealed class PassengerSeat : Component
{
	const float Scale = DffModelLoader.Scale;

	/// How far over the middle of a passenger's seat the Sandbox game's camera turns, inches: that has to clear the roof, or they'd hit their own car.
	const float CameraHeight = 40f;

	/// The car it's in, which of its seats it is (1 beside the driver, 2 and 3 behind, left first), and who it was made for.
	[Sync( SyncFlags.FromHost )] public GameObject Car { get; private set; }
	[Sync( SyncFlags.FromHost )] public int Place { get; private set; }
	[Sync( SyncFlags.FromHost )] public GameObject For { get; private set; }

	/// Where it is in the car, from the car's own middle.
	[Property] public Vector3 Origin { get; set; }

	/// Where they sit and look from, inside, and look from with a gun out of the window; from the seat.
	[Property] public Vector3 Inside { get; set; }
	[Property] public Vector3 Outside { get; set; }
	[Property] public Vector3 Sitting { get; set; }

	/// Where they get out: on their own side, unless there's something there.
	[Property] public GameObject Near { get; set; }
	[Property] public GameObject Opposite { get; set; }
	[Property] public GameObject Behind { get; set; }

	BaseChair chair;
	IDisposable hook, fixedHook, aimHook;
	bool asked, taken;
	bool leaning;
	float lean, leanUntil;
	TimeSince sinceUsed = 0;

	public PlayerController Occupant => chair.IsValid() ? chair.GetOccupant() : null;

	/// Which side it's on: 1 on the left, -1 on the right.
	float Side => Place % 2 == 0 ? 1f : -1f;

	/// Those in a car.
	public static IEnumerable<PassengerSeat> Of( GameObject car ) =>
		car.IsValid() ? car.Scene.GetAllComponents<PassengerSeat>().Where( s => s.Car == car ) : Enumerable.Empty<PassengerSeat>();

	public static bool Any( GameObject car ) => Of( car ).Any();

	/// The car somebody's in, at the wheel or not, or null.
	public static CarBody CarOf( GameObject who )
	{
		if ( !who.IsValid() ) return null;
		if ( who.GetComponentInParent<PassengerSeat>() is { } seat ) return seat.Car.IsValid() ? seat.Car.GetComponent<CarBody>() : null;
		return who.GetComponentInParent<CarBody>();
	}

	/// The car, boat or whatever else somebody's in, or null if they're on their feet.
	public static GameObject RideOf( GameObject who )
	{
		if ( !who.IsValid() || !who.Parent.IsValid() || who.Parent == who.Scene ) return null;
		return who.GetComponentInParent<PassengerSeat>() is { } seat ? seat.Car : who.Root;
	}

	/// The host's: makes a seat for somebody, who gets into it by themselves once it's there on their computer.
	internal static void Make( CarBody car, int place, GameObject who )
	{
		if ( GTA3Mount.Current?.CarLayoutOf( car.Car ) is not { } layout || place < 1 || place >= layout.Seats ) return;
		float side = place % 2 == 0 ? 1f : -1f;
		var at = layout.Place( place );
		float room = layout.Room( place ) * Scale;
		var hips = CarModelLoader.ToSbox( at );
		var origin = new Vector3( hips.x, 0f, MathF.Max( 0f, layout.Max.Z * Scale + 12f - CameraHeight ) );

		var go = new GameObject( false, "GTA III passenger seat" );
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldTransform = car.WorldTransform.ToWorld( new Transform( origin ) );

		var sit = new GameObject( go, true, "sit" );
		CarPrefabLoader.SitDown( sit, hips - origin, room, 7f, 0f );
		var eye = new GameObject( go, true, "eye" );
		eye.LocalPosition = hips - origin + Vector3.Up * Math.Min( 28f, room - 5f );

		float ground = layout.Wheels.Min( w => w.Z ) - layout.WheelRadius;
		GameObject Exit( string name, NVector3 there )
		{
			var exit = new GameObject( go, true, name );
			exit.LocalPosition = CarModelLoader.ToSbox( there ) - origin;
			return exit;
		}
		var left = Exit( "left", new NVector3( layout.Min.X - 0.8f, at.Y, ground ) );
		var right = Exit( "right", new NVector3( layout.Max.X + 0.8f, at.Y, ground ) );
		var back = Exit( "back", new NVector3( 0, layout.Min.Y - 1.2f, ground ) );

		var chair = go.AddComponent<BaseChair>();
		chair.SeatPosition = sit;
		chair.EyePosition = eye;
		chair.ExitPoints = new[] { side > 0 ? left : right };
		chair.SitPose = BaseChair.AnimatorSitPose.Chair;
		chair.AllowWeapons = true;

		var seat = go.AddComponent<PassengerSeat>();
		(seat.Car, seat.Place, seat.For) = (car.GameObject, place, who);
		(seat.Near, seat.Opposite, seat.Behind) = side > 0 ? (left, right, back) : (right, left, back);
		seat.Origin = origin;
		seat.Sitting = sit.LocalPosition;
		seat.Inside = CarPrefabLoader.BlindEye( car.Car, layout ) is { } front ? front - origin : eye.LocalPosition;
		// Past the side of the car, so as not to shoot it.
		seat.Outside = eye.LocalPosition.WithY( side * (MathF.Max( MathF.Abs( layout.Min.X ), layout.Max.X ) * Scale + 7f) );
		go.Enabled = true;
		if ( Networking.IsActive ) go.NetworkSpawn( new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host, Flags = NetworkFlags.NoTransformSync } );
	}

	protected override void OnEnabled()
	{
		chair = GetComponent<BaseChair>();
		// Wherever the car's drawn, in between ticks too, and where it is within one.
		hook = Scene.AddHook( GameObjectSystem.Stage.Interpolation, 1000, Follow, nameof( PassengerSeat ), "Keeps a passenger's seat in its car" );
		fixedHook = Scene.AddHook( GameObjectSystem.Stage.StartFixedUpdate, -1000, Follow, nameof( PassengerSeat ), "Keeps a passenger's seat in its car" );
		aimHook = Scene.AddHook( GameObjectSystem.Stage.StartUpdate, -1000, Aim, nameof( PassengerSeat ), "Leans a passenger out to shoot" );
		Follow();
	}

	protected override void OnDisabled()
	{
		hook?.Dispose();
		fixedHook?.Dispose();
		aimHook?.Dispose();
		hook = fixedHook = aimHook = null;
	}

	void Follow()
	{
		if ( Car.IsValid() ) WorldTransform = Car.WorldTransform.ToWorld( new Transform( Origin ) );
	}

	protected override void OnUpdate()
	{
		var who = Occupant;
		if ( !asked && For.IsValid() && For.GetComponent<PlayerController>() is { IsProxy: false } me )
		{
			asked = true;
			Follow();
			chair.Press( new IPressable.Event( me ) );
		}

		if ( who.IsValid() != taken )
		{
			taken = who.IsValid();
			if ( Car.IsValid() ) Car.GetComponent<CarBody>()?.UseDoor( Place );
		}

		if ( taken && Near.IsValid() )
		{
			var from = WorldTransform.PointToWorld( Inside );
			bool blocked = Scene.Trace.Ray( from, Near.WorldPosition + Vector3.Up * 40f ).WithoutTags( "player", "trigger", "water", "debris" ).IgnoreGameObjectHierarchy( Car ).IgnoreGameObjectHierarchy( GameObject ).Run().Hit;
			if ( blocked != chair.ExitPoints.Length > 1 ) chair.ExitPoints = blocked ? new[] { Opposite, Behind } : new[] { Near };
		}

		if ( !taken ) leaning = false;
		lean = lean.Approach( leaning ? 1f : 0f, Time.Delta * (leaning ? 7f : 4f) );
		Pose();
	}

	/// They sit in the car like anyone else, and lean out of their window to aim or shoot, for as long as they do and a moment more.
	/// Before their gun's looked at, so that not even the first shot goes into the car.
	void Aim()
	{
		if ( Occupant is not { IsProxy: false } who || !who.IsValid() ) return;
		bool shoots = Input.Down( "attack1" );
		if ( (shoots || Input.Down( "attack2" )) && Culprit.GunOf( who.GameObject ).IsValid() ) leanUntil = Time.Now + 1.5f;
		bool now = Time.Now < leanUntil;
		if ( now != leaning ) Lean( now );
		if ( !shoots || !now || lean >= 1f ) return;
		lean = 1f;
		Pose();
	}

	[Rpc.Broadcast( NetFlags.Reliable )]
	void Lean( bool now ) => leaning = now;

	void Pose()
	{
		float eased = lean * lean * (3f - 2f * lean);
		if ( chair.SeatPosition.IsValid() ) chair.SeatPosition.LocalPosition = Sitting + Vector3.Left * (Side * 6f * eased);
		if ( chair.EyePosition.IsValid() ) chair.EyePosition.LocalPosition = Vector3.Lerp( Inside, Outside, eased );
		// And can't turn it on the others.
		chair.YawRange = !leaning ? new Vector2( -120f, 120f ) : Side > 0 ? new Vector2( -8f, 172f ) : new Vector2( -172f, 8f );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		var who = Occupant;
		if ( who.IsValid() ) sinceUsed = 0;
		if ( Car.IsValid() && Car.GetComponent<CarBody>() is { Exploded: false } )
		{
			// They've got out, or never got in.
			if ( sinceUsed > (taken || !asked && For.IsValid() ? 4f : 1f) ) GameObject.Destroy();
			return;
		}
		if ( who.IsValid() ) LetOut();
		else GameObject.Destroy();
	}

	/// Puts whoever's in it out. Another player's own computer has to do that for them.
	internal void LetOut()
	{
		if ( Occupant is not { } who || !who.IsValid() ) return;
		if ( who.IsProxy ) chair.AskToLeave( who );
		else chair.Eject( who );
	}
}

public sealed partial class CarBody
{
	/// How many it seats, driver included.
	int Seats => GTA3Mount.Current?.CarLayoutOf( Car )?.Seats ?? 1;

	/// Whether somebody's in one of its passengers' seats: a player, or one of whoever's driving it.
	bool IsTaken( int place ) => PassengerSeat.Of( GameObject ).Any( s => s.Place == place ) || GetComponent<TrafficCar>() is { Taken: false } traffic && traffic.Mates >= place;

	/// The free passenger's seat nearest to where they're looking from, or 0.
	int FreePlace( Vector3 from )
	{
		if ( Exploded || GTA3Mount.Current?.CarLayoutOf( Car ) is not { } layout ) return 0;
		var at = WorldTransform.PointToLocal( from );
		var free = Enumerable.Range( 1, Math.Max( 0, layout.Seats - 1 ) ).Where( i => !IsTaken( i ) ).ToList();
		return free.Count == 0 ? 0 : free.MinBy( i => (CarModelLoader.ToSbox( layout.Place( i ) ) - at).WithZ( 0 ).Length );
	}

	/// The passenger's seat they'd get into, or 0: when there's a driver already, or with Walk held down.
	int RideFor( IPressable.Event e )
	{
		if ( !e.Source.IsValid() || PassengerSeat.RideOf( e.Source.GameObject ).IsValid() ) return 0;
		if ( !Input.Down( "Walk" ) && !(seat.IsValid() && seat.IsOccupied) ) return 0;
		return FreePlace( e.Ray?.Position ?? e.Source.WorldPosition );
	}

	/// Somebody wants to ride along.
	[Rpc.Host]
	void AskToRide( int place )
	{
		var who = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.Network.Owner is { } owner ? owner == Rpc.Caller : !p.IsProxy );
		if ( !who.IsValid() || PassengerSeat.RideOf( who.GameObject ).IsValid() || (who.WorldPosition - WorldPosition).Length > 10f * DffModelLoader.Scale ) return;
		// Somebody else was quicker.
		if ( place < 1 || place >= Seats || IsTaken( place ) ) place = FreePlace( who.WorldPosition );
		if ( place > 0 && !Exploded ) PassengerSeat.Make( this, place, who.GameObject );
	}

	/// The door by a seat swings open and shut, for somebody getting in or out.
	internal void UseDoor( int place )
	{
		bool left = place % 2 == 0;
		var door = panels.Find( p => p.Name == (left ? "door_lr" : "door_rr") && place > 1 && !p.ByHand ) ?? panels.Find( p => p.Name == (left ? "door_lf" : "door_rf") );
		GetComponent<CarSounds>()?.UseDoor();
		if ( door is null || door.Gone ) return;
		door.Target = door.Max;
		door.CloseAt = Time.Now + 0.4f;
	}
}

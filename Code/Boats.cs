using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

using NVector3 = System.Numerics.Vector3;

/// A boat for the spawn menu: its model with a body, a seat at the wheel, and <see cref="Boat"/> to float and drive it.
sealed class BoatPrefabLoader : ResourceLoader<GTA3Mount>
{
	readonly CarDefinition boat;
	readonly CarModelLoader model;
	PrefabFile built;

	public BoatPrefabLoader( CarDefinition boat, CarModelLoader model )
	{
		this.boat = boat;
		this.model = model;
	}

	protected override object Load()
	{
		GTA3Mount.ExposeTypes();
		var handling = Host.HandlingOf( boat );
		var frames = Dff.FramePositions( Host.FindModel( boat.Name ).ReadData() );
		var place = frames.GetValueOrDefault( "ped_frontseat", new NVector3( 0.4f, 0.5f, 1f ) );
		var seatAt = CarModelLoader.ToSbox( place );
		var layout = new CarLayout();
		layout.FindSteering( Dff.Read( Host.FindModel( boat.Name ).ReadData() ), place, 0.9f );
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", Host.CarTitle( boat ) );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, boat.Name );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "boat" );
			var renderer = root.AddComponent<ModelRenderer>();
			renderer.Model = Model.Load( model.Path );
			var bounds = renderer.Model.Bounds;
			root.AddComponent<ModelCollider>().Model = renderer.Model;
			var body = root.AddComponent<Rigidbody>();
			body.MassOverride = handling?.Mass ?? 2200f;
			body.MassCenterOverride = new Vector3( bounds.Center.x, 0f, bounds.Mins.z + 20f );

			var sit = new GameObject( root, true, "sit" );
			// Only the Speeder has a seat. In the others they stand at the wheel, which is hardly higher than their hips; and
			// near enough to it to reach.
			var helm = CarModelLoader.ToSbox( layout.Steering );
			bool stands = helm.z - seatAt.z < 0.35f * DffModelLoader.Scale;
			float nearer = Math.Clamp( helm.x - seatAt.x - 16f, 0f, 13f );
			sit.LocalPosition = seatAt + new Vector3( nearer, 0f, stands ? -38f : -18f );
			var eye = new GameObject( root, true, "eye" );
			eye.LocalPosition = seatAt + Vector3.Up * 28f;
			GameObject Exit( string name, Vector3 at )
			{
				var go = new GameObject( root, true, name );
				go.LocalPosition = at;
				return go;
			}
			var chair = root.AddComponent<BaseChair>();
			chair.SeatPosition = sit;
			chair.EyePosition = eye;
			chair.ExitPoints = new[]
			{
				Exit( "exit_deck", seatAt + new Vector3( -70f, 0f, 12f ) ),
				Exit( "exit_left", new Vector3( seatAt.x, bounds.Maxs.y + 24f, seatAt.z ) ),
				Exit( "exit_right", new Vector3( seatAt.x, bounds.Mins.y - 24f, seatAt.z ) ),
			};
			chair.SitPose = stands ? BaseChair.AnimatorSitPose.Standing : BaseChair.AnimatorSitPose.Chair;
			// Both hands are for the wheel, as in the cars.
			chair.AllowWeapons = false;
			chair.TooltipTitle = "Drive";
			chair.TooltipIcon = "directions_boat";

			var drive = root.AddComponent<Boat>();
			if ( layout.HasSteering )
			{
				float rim = layout.SteeringRadius * DffModelLoader.Scale + 1f;
				// The wrists are behind the rim, on the wheel's own slant.
				var slant = Rotation.LookAt( -CarModelLoader.Direction( layout.SteeringFace ) );
				drive.WheelTurn = slant;
				drive.LeftHand = helm + slant * new Vector3( -3f, rim, -0.5f );
				drive.RightHand = helm + slant * new Vector3( -3f, -rim, -0.5f );
			}
			drive.Kind = boat.Name;
			drive.TopSpeed = (handling?.MaxVelocity ?? 190f) / 3.6f * (boat.Name == "reefer" ? 0.3f : 0.55f);
			drive.Acceleration = Math.Clamp( (handling?.Acceleration ?? 1.7f) * 4f, 3f, 10f );
			root.AddComponent<CarPaintJob>().Car = boat.Name;
		}
		built = builder.Create();
		return built;
	}

	protected override void Shutdown()
	{
		if ( built is not null ) PrefabBuilder.Destroy( built );
		built = null;
		base.Shutdown();
	}
}

/// Floats at the water's level and drives like the game's boats: it lifts its nose with speed, leans into turns,
/// and slides sideways a little. Forward, back, left and right.
[Title( "GTA III Boat" ), Category( "GTA III" ), Icon( "directions_boat" )]
public sealed class Boat : Component, ICameraModifier
{
	/// The boat's model name (speeder).
	[Property] public string Kind { get; set; }

	/// Metres a second.
	[Property] public float TopSpeed { get; set; } = 28f;

	/// Metres a second, each second.
	[Property] public float Acceleration { get; set; } = 7f;

	/// How deep it sits, metres.
	[Property] public float Draught { get; set; } = 0.55f;

	/// Where the driver's wrists go to hold the wheel, on the boat; none if they're both zero.
	[Property] public Vector3 LeftHand { get; set; }
	[Property] public Vector3 RightHand { get; set; }

	/// How the wheel's turned from the boat: tipped back.
	[Property] public Rotation WheelTurn { get; set; } = Rotation.Identity;

	const float Metre = DffModelLoader.Scale;

	/// Whoever's hands are on the wheel.
	SkinnedModelRenderer holding;

	void HoldWheel( PlayerController driver )
	{
		var who = driver.IsValid() && LeftHand != RightHand ? driver.Renderer : null;
		if ( who != holding ) LetGo();
		if ( !who.IsValid() ) return;
		holding = who;
		var turn = WorldRotation * WheelTurn * CarPrefabLoader.HandTurn;
		Reach( "hand_left", LeftHand );
		Reach( "hand_right", RightHand );

		// The way the Sandbox game's vehicles do it: the player's animations take no notice of SetIk.
		void Reach( string hand, Vector3 at )
		{
			who.Animation.Parameters.TrySet( $"ik.{hand}", who.WorldTransform.ToLocal( new Transform( WorldTransform.PointToWorld( at ), turn ) ) );
			who.Animation.Parameters.TrySet( $"ik.{hand}.enabled", true );
		}
	}

	void LetGo()
	{
		if ( holding.IsValid() )
			foreach ( var hand in new[] { "hand_left", "hand_right" } ) holding.Animation.Parameters.TrySet( $"ik.{hand}.enabled", false );
		holding = null;
	}

	Rigidbody body;
	BaseChair seat;
	MapWater water;
	BBox bounds;
	bool afloat;
	float throttle, wheel, settle;

	/// The engine, for its sound: the host's, who moves it.
	[Sync( SyncFlags.FromHost )] float Power { get; set; }
	[Sync( SyncFlags.FromHost )] bool Afloat { get; set; }
	Vector3 orders, lastAt;
	float speedNow;

	/// What somebody of the city's at the wheel does, forward and left (<see cref="BoatPilot"/>); null for nobody. The host's.
	internal Vector3? Orders;
	BoatPilot pilot;

	/// Another player's keys.
	[Rpc.Host( NetFlags.Unreliable )]
	void Steer( Vector3 move )
	{
		if ( Driver is { } driver && driver.IsValid() && driver.Network.Owner == Rpc.Caller ) orders = move;
	}
	readonly SfxVoice idle = new( null, 45f ), engine = new( "police_boat_accel", 90f ), wash = new( "boat_water_loop", 60f, 3f );
	TimeSince sinceSpray;

	protected override void OnStart()
	{
		body = GetComponent<Rigidbody>();
		seat = GetComponent<BaseChair>();
		bounds = GetComponent<ModelRenderer>()?.Model?.Bounds ?? default;
	}

	IDisposable beforeBones;

	/// Hands are placed after the player's own update and before the bones are worked out, as the Sandbox game does its drivers'.
	protected override void OnEnabled()
	{
		beforeBones?.Dispose();
		beforeBones = Scene.AddHook( GameObjectSystem.Stage.UpdateBones, -1000, () => { if ( this.IsValid() ) HoldWheel( Driver ); }, nameof( Boat ), "The driver's hands on the wheel" );
	}

	protected override void OnDisabled()
	{
		beforeBones?.Dispose();
		beforeBones = null;
		LetGo();
		idle.Stop();
		engine.Stop();
		wash.Stop();
	}

	PlayerController Driver => seat.IsValid() ? seat.GetOccupant() : null;

	protected override void OnFixedUpdate()
	{
		if ( !body.IsValid() ) return;
		var driver = Driver;
		bool mine = driver.IsValid() && !driver.IsProxy;
		// The host moves it, as it does the cars.
		if ( !Networking.IsHost ) { if ( mine ) Steer( Input.AnalogMove ); return; }
		if ( !driver.IsValid() ) orders = Vector3.Zero;

		var move = driver.IsValid() ? mine ? Input.AnalogMove : orders : Orders ?? Vector3.Zero;
		if ( MathF.Abs( Power - throttle ) > 0.05f ) Power = throttle;
		if ( Afloat != afloat ) Afloat = afloat;
		throttle = throttle.Approach( driver.IsValid() || Orders is not null ? Math.Clamp( move.x, -0.35f, 1f ) : 0f, Time.Delta * 1.6f );
		wheel = wheel.Approach( Math.Clamp( move.y, -1f, 1f ), Time.Delta * 2.4f );

		water ??= Scene.GetAllComponents<MapWater>().FirstOrDefault();
		var level = water?.LevelAt( WorldPosition );
		float bottom = WorldPosition.z + bounds.Mins.z * WorldScale.z;
		afloat = level is { } l && bottom < l * Metre + 4f;
		if ( !afloat ) { settle = 0f; return; }

		float dt = Time.Delta, now = Time.Now;
		var velocity = body.Velocity;
		var forward = WorldRotation.Forward.WithZ( 0 ).Normal;
		var side = WorldRotation.Right.WithZ( 0 ).Normal;
		float ahead = velocity.Dot( forward ), across = velocity.Dot( side ), fast = Math.Clamp( ahead / (TopSpeed * Metre), -0.5f, 1.2f );

		// Up and down: pushed back to where it floats, bobbing on the swell.
		float swell = MathF.Sin( now * 1.1f + WorldPosition.x * 0.004f ) * 1.6f + MathF.Sin( now * 1.9f + WorldPosition.y * 0.006f ) * 0.9f;
		float target = level.Value * Metre - Draught * Metre + swell + MathF.Max( 0f, fast ) * 9f;
		// The engine's own water pushes at it too: what that comes to is learnt, and taken off.
		settle = Math.Clamp( settle + (target - bottom) * 9f * dt, -1500f, 700f );
		float push = Math.Clamp( (target - bottom) * 14f - velocity.z * 4.5f + settle, -1800f, 1400f );
		// Out of the water, off a wave or a ramp, it falls.
		if ( bottom > target + 14f ) push = 0f;
		velocity.z += (push + (push != 0f ? -Scene.PhysicsWorld.Gravity.z : 0f)) * dt;

		// The propeller only bites under water, and the hull holds its line.
		if ( bottom < target + 14f )
		{
			float drag = Acceleration / MathF.Max( TopSpeed, 1f ) / MathF.Max( TopSpeed, 1f );
			float v = ahead / Metre;
			v += (throttle * Acceleration - MathF.Sign( v ) * v * v * drag - v * 0.03f) * dt;
			velocity += forward * (v * Metre - ahead) - side * across * (1f - MathF.Exp( -1.7f * dt ));
		}
		body.Velocity = velocity;

		float turn = wheel * Math.Clamp( ahead / (7f * Metre), -1f, 1f ) * 52f * (1f - 0.35f * MathF.Max( 0f, fast ));
		var wanted = Rotation.FromYaw( WorldRotation.Yaw() ) * new Angles( -7f * MathF.Max( 0f, fast ) - throttle * 2.5f + MathF.Sin( now * 0.9f ) * 0.7f, 0f, -turn * 0.24f * MathF.Abs( fast ) + MathF.Sin( now * 1.3f + 1f ) * 0.9f ).ToRotation();
		var off = wanted * WorldRotation.Inverse;
		if ( off.w < 0 ) off = new Rotation( -off.x, -off.y, -off.z, -off.w );
		var spin = body.AngularVelocity;
		var correct = new Vector3( off.x, off.y, off.z ) * 2f;
		spin.x += (correct.x * 22f - spin.x * 6f) * dt;
		spin.y += (correct.y * 22f - spin.y * 6f) * dt;
		spin.z = spin.z.LerpTo( turn.DegreeToRadian(), 1f - MathF.Exp( -3.5f * dt ) );
		body.AngularVelocity = spin;
	}

	protected override void OnUpdate()
	{
		var driver = Driver;
		pilot ??= GetComponent<BoatPilot>();
		bool on = driver.IsValid() || pilot is { Aboard: true };
		if ( !IsProxy ) speedNow = body.IsValid() ? body.Velocity.Length / Metre : 0f;
		else speedNow = speedNow.LerpTo( MathF.Min( 60f, (WorldPosition - lastAt).Length / Metre / MathF.Max( Time.Delta, 0.001f ) ), 0.15f );
		lastAt = WorldPosition;
		float speed = speedNow, fast = Math.Clamp( speed / MathF.Max( 1f, TopSpeed ), 0f, 1.1f );
		var at = WorldPosition + Vector3.Up * 20f;
		idle.Update( at, on ? 0.45f * (1f - fast) : 0f, 0.9f + fast * 0.6f, Kind == "reefer" ? "fishing_boat_idle" : "police_boat_idle" );
		engine.Update( at, on && Kind != "reefer" ? MathF.Max( MathF.Abs( Power ), fast * 0.5f ) * 0.55f : 0f, 0.6f + fast * 0.6f );
		wash.Update( at, Afloat ? Math.Clamp( fast * 0.7f, 0f, 0.55f ) : 0f, 0.85f + fast * 0.3f );

		if ( Afloat && speed > 5f && sinceSpray > 0.045f )
		{
			sinceSpray = 0;
			MapParticles.Current?.Wake( WorldTransform.PointToWorld( new Vector3( bounds.Mins.x * 0.92f, bounds.Mins.y * Random.Shared.Float( -0.6f, 0.6f ), bounds.Mins.z + Draught * Metre + 6f ) ), -WorldRotation.Forward * speed * 9f, fast );
		}
	}

	// The view from behind, for whoever's driving in third person.
	int ICameraModifier.CameraOrder => 100;
	Angles look;
	float yaw;
	bool watching;
	TimeSince sinceLook;

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( Scene.Camera != camera ) return;
		var driver = Driver;
		if ( !driver.IsValid() || driver.IsProxy || !driver.ThirdPerson ) { watching = false; return; }
		float facing = WorldRotation.Yaw(), length = bounds.Size.x;
		if ( !watching ) { watching = true; yaw = facing; look = default; sinceLook = 10f; }
		yaw += MathX.DeltaDegrees( yaw, facing ) * (1f - MathF.Exp( -3.5f * Time.Delta ));
		if ( Input.AnalogLook.yaw != 0 || Input.AnalogLook.pitch != 0 )
		{
			look.yaw = MathX.DeltaDegrees( 0, look.yaw + Input.AnalogLook.yaw );
			look.pitch = (look.pitch + Input.AnalogLook.pitch).Clamp( -15f, 60f );
			sinceLook = 0;
		}
		else if ( sinceLook > 3f ) look = Angles.Lerp( look, default, 1.5f * Time.Delta );
		driver.EyeAngles = new Angles( look.pitch, look.yaw.Clamp( -90f, 90f ), 0f );
		var pivot = WorldPosition + Vector3.Up * (bounds.Maxs.z * 0.4f + 50f);
		var back = Rotation.From( 14f + look.pitch, yaw + look.yaw, 0f ).Backward * (length * 0.75f + 170f);
		var hit = Scene.Trace.Sphere( 8f, pivot, pivot + back ).WithTag( "world" ).IgnoreGameObjectHierarchy( GameObject ).Run();
		view.Position = hit.EndPosition;
		view.Rotation = Rotation.LookAt( pivot - view.Position );
	}
}

/// The Dodo's flying. It takes off by itself with enough of a run (Forward), and in the air it's Forward for power,
/// left and right to turn, Jump to climb and Duck to dive. Too slow and it comes down.
[Title( "GTA III Plane" ), Category( "GTA III" ), Icon( "flight" )]
public sealed class PlaneWings : Component
{
	const float Metre = DffModelLoader.Scale;

	/// Metres a second: when it leaves the ground, when it can't stay up, and how fast it gets.
	const float Takeoff = 24f, Stall = 13f, Top = 48f;

	Rigidbody body;
	BaseChair seat;
	bool flying;
	TimeSince sinceTakeoff;
	/// Its velocity in the air. The car underneath it drags and pulls at the body; only a knock counts.
	Vector3 air;
	readonly SfxVoice engine = new( "cesna_rev", 140f, 4f );

	/// Off the ground.
	public bool Flying => flying;

	/// What the pilot does: power, turn left, climb. The driver's keys, unless someone sets it.
	internal Vector3? Orders;
	Vector3 told, lastAt;
	float speedNow;

	/// Another player's keys.
	[Rpc.Host( NetFlags.Unreliable )]
	void Steer( Vector3 keys )
	{
		if ( seat.IsValid() && seat.GetOccupant() is { } driver && driver.IsValid() && driver.Network.Owner == Rpc.Caller ) told = keys;
	}

	protected override void OnStart()
	{
		body = GetComponent<Rigidbody>();
		seat = GetComponent<BaseChair>();
	}

	protected override void OnDisabled() => engine.Stop();

	protected override void OnFixedUpdate()
	{
		if ( !body.IsValid() ) return;
		var driver = seat.IsValid() ? seat.GetOccupant() : null;
		bool mine = driver.IsValid() && !driver.IsProxy;
		var keys = mine ? Input.AnalogMove.WithZ( (Input.Down( "jump" ) ? 1f : 0f) - (Input.Down( "duck" ) ? 1f : 0f) ) : Vector3.Zero;
		if ( !Networking.IsHost ) { if ( mine ) Steer( keys ); return; }
		if ( !driver.IsValid() ) told = Vector3.Zero;
		var orders = Orders ?? (mine ? keys : told);
		bool piloted = Orders is not null || driver.IsValid();

		float dt = Time.Delta;
		var velocity = body.Velocity;
		if ( flying && (velocity - air).Length < 5f * Metre ) velocity = air;
		float speed = velocity.Dot( WorldRotation.Forward ) / Metre;
		var ground = Scene.Trace.Ray( WorldPosition, WorldPosition + Vector3.Down * 2.6f * Metre ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "player", "debris", Ped.Tag ).Run();
		float lift = Math.Clamp( (speed - Stall) / (Takeoff - Stall), 0f, 1f );

		if ( !flying )
		{
			if ( !piloted || speed < Takeoff * 0.75f || WorldRotation.Up.z < 0.7f ) return;
			// The wings take the weight as it gathers speed, and then lift it.
			if ( lift < 1f || orders.x <= 0f ) body.Velocity = velocity + Vector3.Up * lift * 0.8f * 9.81f * Metre * dt;
			// The springs would hold it down: it goes up at a steady rate instead.
			else body.Velocity = velocity.WithZ( MathF.Max( velocity.z, 3.5f * Metre ) );
			if ( !ground.Hit ) { flying = true; sinceTakeoff = 0; air = body.Velocity; }
			return;
		}

		if ( ground.Hit && (velocity.z <= 0f && (speed < Takeoff || orders.z < 0f || velocity.z < -1.5f * Metre)) || WorldRotation.Up.z < 0.1f ) { flying = false; return; }

		float steer = piloted ? orders.y : 0f, climb = piloted ? orders.z : 0f;
		if ( sinceTakeoff < 3f && climb == 0f ) climb = 0.45f;
		if ( lift < 1f ) climb = MathF.Min( climb, lift * 2f - 1f );
		speed = velocity.Length / Metre;
		speed += (MathF.Max( piloted ? orders.x : 0f, piloted ? -0.5f : 0f ) * 9f - speed * speed * (9f / (Top * Top)) - WorldRotation.Forward.z * 7f) * dt;

		// It comes round to where it's pointing, and whatever the wings don't carry falls.
		var next = Vector3.Lerp( velocity.Normal, WorldRotation.Forward, 1f - MathF.Exp( -2.6f * lift * dt ) ).Normal * MathF.Max( speed, 0f ) * Metre;
		next.z -= 9.81f * Metre * (1f - lift) * dt;
		body.Velocity = air = next;

		float turn = steer * 34f * lift;
		var wanted = Rotation.FromYaw( WorldRotation.Yaw() ) * new Angles( -climb * 19f, 0f, -steer * 34f ).ToRotation();
		var off = wanted * WorldRotation.Inverse;
		if ( off.w < 0 ) off = new Rotation( -off.x, -off.y, -off.z, -off.w );
		var spin = body.AngularVelocity;
		float ease = 1f - MathF.Exp( -5f * dt );
		spin.x = spin.x.LerpTo( off.x * 5f, ease );
		spin.y = spin.y.LerpTo( off.y * 5f, ease );
		spin.z = spin.z.LerpTo( turn.DegreeToRadian(), ease );
		body.AngularVelocity = spin;
	}

	protected override void OnUpdate()
	{
		bool on = Orders is not null || seat.IsValid() && seat.IsOccupied;
		if ( !IsProxy ) speedNow = body.IsValid() ? body.Velocity.Length / Metre : 0f;
		else speedNow = speedNow.LerpTo( MathF.Min( 90f, (WorldPosition - lastAt).Length / Metre / MathF.Max( Time.Delta, 0.001f ) ), 0.15f );
		lastAt = WorldPosition;
		float speed = speedNow;
		engine.Update( WorldPosition, on ? 0.35f + 0.3f * Math.Clamp( speed / Top, 0f, 1f ) : 0f, 0.75f + 0.5f * Math.Clamp( speed / Top, 0f, 1f ) );
	}
}

/// A car, boat or plane the script leaves parked somewhere: metres, and the way it faces, degrees.
readonly record struct ParkedCar( Vector3 At, float Heading, int Model )
{
	/// Create-car-generator (014B: place, heading, model, colours and odds), but for those switched off to start with (014C).
	public static List<ParkedCar> Read( byte[] scm )
	{
		var result = new List<(int Variable, ParkedCar Car)>();
		var allowed = new Dictionary<int, int>();
		for ( int at = 0; at + 40 < scm.Length; at++ )
		{
			if ( scm[at + 1] != 0x01 || scm[at] != 0x4B && scm[at] != 0x4C ) continue;
			int i = at + 2;
			float? Number()
			{
				switch ( scm[i] )
				{
					case 1: i += 5; return BitConverter.ToInt32( scm, i - 4 );
					case 4: i += 2; return (sbyte)scm[i - 1];
					case 5: i += 3; return BitConverter.ToInt16( scm, i - 2 );
					case 6: i += 3; return BitConverter.ToInt16( scm, i - 2 ) / 16f;
					default: return null;
				}
			}
			if ( scm[at] == 0x4C )
			{
				if ( scm[i] != 2 ) continue;
				int variable = BitConverter.ToUInt16( scm, i + 1 );
				i += 3;
				if ( Number() is { } count ) allowed.TryAdd( variable, (int)count );
				continue;
			}
			var n = new float[12];
			bool good = scm[i] == 6;
			for ( int k = 0; k < 12 && good; k++ )
			{
				if ( Number() is { } value ) n[k] = value;
				else good = false;
			}
			if ( !good || scm[i] != 2 || n[4] < 90 || n[4] > 150 ) continue;
			result.Add( (BitConverter.ToUInt16( scm, i + 1 ), new ParkedCar( new Vector3( n[0], n[1], n[2] ), n[3], (int)n[4] )) );
		}
		return result.Where( r => allowed.GetValueOrDefault( r.Variable, 1 ) != 0 ).Select( r => r.Car ).ToList();
	}
}

/// Parked cars, the boats at the docks and the Dodos at the airport, there while a player's near. The host's, for everyone.
[Title( "GTA III Parked Cars" ), Category( "GTA III" ), Icon( "local_parking" )]
public sealed class ParkedCars : Component
{
	/// How near they appear, and how far they go, metres.
	[Property] public float Near { get; set; } = 110f;
	[Property] public float Far { get; set; } = 170f;

	[ConVar( "gta3_parked", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: the cars, boats and planes that stand about the city, for everyone; the host's to set" )]
	public static bool ParkedOn { get; set; } = true;

	const float Metre = DffModelLoader.Scale;

	List<ParkedCar> places;
	GameObject[] there;
	float[] again;
	TimeSince sinceLook;
	bool making;

	protected override void OnStart()
	{
		if ( GTA3Mount.Current is not { } host ) { Enabled = false; return; }
		places = ParkedCar.Read( host.ReadBytes( "data/main.scm" ) );
		there = new GameObject[places.Count];
		again = new float[places.Count];
	}

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost || places is null || making || sinceLook < 0.4f || Time.Now < 3f ) return;
		sinceLook = 0;
		if ( !ParkedOn ) { PutAway(); return; }
		var viewers = Viewers.Of( Scene );
		if ( viewers.Count == 0 ) return;
		for ( int i = 0; i < places.Count; i++ )
		{
			float distance = viewers.Min( v => (places[i].At - v.Eye / Metre).WithZ( 0 ).Length );
			var go = there[i];
			if ( go.IsValid() )
			{
				// Taken for a drive: it's theirs, and there'll be another in a while.
				if ( (go.WorldPosition / Metre - places[i].At).WithZ( 0 ).Length > 12f ) { there[i] = null; again[i] = Time.Now + 90f; }
				else if ( distance > Far && !(go.GetComponent<BaseChair>()?.IsOccupied ?? false) && !PassengerSeat.Any( go ) ) { go.Destroy(); there[i] = null; }
				continue;
			}
			if ( go is not null ) { there[i] = null; again[i] = Time.Now + 60f; continue; }
			if ( distance > Near || Time.Now < again[i] ) continue;
			_ = Park( i );
			return;
		}
	}

	/// Takes them all away, but for those somebody's sitting in or has driven off; when they're wanted again they're back at once.
	void PutAway()
	{
		for ( int i = 0; i < places.Count; i++ )
		{
			again[i] = 0f;
			if ( there[i].IsValid() && !(there[i].GetComponent<BaseChair>()?.IsOccupied ?? false) && !PassengerSeat.Any( there[i] ) && (there[i].WorldPosition / Metre - places[i].At).WithZ( 0 ).Length <= 12f ) there[i].Destroy();
			there[i] = null;
		}
	}

	async Task Park( int i )
	{
		making = true;
		try
		{
			var place = places[i];
			again[i] = Time.Now + 20f;
			if ( GTA3Mount.Current is not { } host || host.CarPrefab( place.Model ) is not { } path ) return;
			var prefab = ResourceLibrary.Get<PrefabFile>( path ) ?? await ResourceLibrary.LoadAsync<PrefabFile>( path );
			if ( prefab is null || !this.IsValid() || !Active || !ParkedOn ) return;
			var at = place.At * Metre;
			bool boat = host.IsBoat( place.Model );
			if ( boat ) at.z = 0f;
			else
			{
				// The script says -100 for "on the ground".
				float from = place.At.z < -50f ? 100f : place.At.z + 2f;
				var hit = Scene.Trace.Ray( at.WithZ( from * Metre ), at.WithZ( from * Metre - (place.At.z < -50f ? 130f : 8f) * Metre ) ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).Run();
				if ( !hit.Hit || hit.StartedSolid || hit.Body.IsValid() && hit.GameObject.GetComponentInParent<CarBody>() is not null ) return;
				at = hit.HitPosition + Vector3.Up * host.RestingHeight( place.Model );
			}
			// Somebody's standing there.
			if ( Scene.GetAllComponents<CarBody>().Any( c => (c.WorldPosition - at).WithZ( 0 ).Length < 3.5f * Metre ) ) return;
			var go = GameObject.Clone( prefab, new CloneConfig { Transform = new Transform( at, Rotation.FromYaw( place.Heading + 90f ) ), StartEnabled = true, Name = prefab.ResourceName } );
			go.Flags |= GameObjectFlags.NotSaved;
			if ( Networking.IsActive ) go.NetworkSpawn();
			there[i] = go;
		}
		catch ( Exception e ) { Log.Warning( $"GTA III parked cars: {e.Message}" ); }
		finally { making = false; }
	}
}

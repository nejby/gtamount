using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// A car's row in the game's vehicle sound table (in gta3.exe; one per car, from model 90 on):
/// its engine, which horn at what rate, its siren (or alarm) at what rate, and its kind of doors
/// (0 old, 1 new, 2 truck, 3 bus).
public readonly record struct CarSoundData( int EngineSample, int Bank, int Horn, int HornRate, int Siren, int SirenRate, int Doors )
{
	public const int FirstModel = 90, Cars = 61;
	const int Row = 28, FirstEngine = 284;

	/// The engine's number in the bank: car_rev_N, car_idle_N, car_accel_N ...
	public int Engine => Math.Clamp( EngineSample - FirstEngine + 1, 1, 8 );

	/// Whether what the table names is a siren, or the ice cream van's tune: the rest have the common car alarm.
	public bool HasSiren => Siren is 21 or 23 || HasTune;

	/// The ice cream van's: its horn key does nothing but start and stop the tune.
	public bool HasTune => Siren == 25;

	/// Finds the table in gta3.exe by its first row (the Landstalker's); empty if it isn't there.
	public static CarSoundData[] Read( ReadOnlySpan<byte> exe )
	{
		var first = new byte[16];
		int[] start = { 285, 2, 0, 26513 };
		for ( int i = 0; i < 4; i++ ) BitConverter.TryWriteBytes( first.AsSpan( i * 4 ), start[i] );
		int at = exe.IndexOf( first );
		if ( at < 0 || at + Cars * Row > exe.Length ) return Array.Empty<CarSoundData>();

		var result = new CarSoundData[Cars];
		for ( int i = 0; i < Cars; i++ )
		{
			int o = at + i * Row;
			result[i] = new CarSoundData( Rw.I32( exe, o ), Rw.I32( exe, o + 4 ), Rw.I32( exe, o + 8 ), Rw.I32( exe, o + 12 ), Rw.I32( exe, o + 16 ), Rw.I32( exe, o + 20 ), Rw.I32( exe, o + 24 ) );
		}
		return result;
	}
}

/// What the Sandbox game's vehicle is doing, read by name since this assembly doesn't reference the game.
sealed class VehicleState
{
	readonly Component vehicle, sounds;
	readonly Func<bool> engineOn, throttle, reversing, horn;
	readonly Func<float> rpm, speed, skid, brake;
	readonly Func<int> gear;
	readonly Func<int, float> suspension;

	public readonly float MaxRpm = 6000f;

	/// The top speed, inches a second.
	public readonly float MaxSpeed = 1500f;

	public bool EngineOn => engineOn?.Invoke() ?? false;
	public bool Throttle => throttle?.Invoke() ?? false;
	public bool Reversing => reversing?.Invoke() ?? false;
	public bool Horn => horn?.Invoke() ?? false;
	public float Rpm => rpm?.Invoke() ?? 0f;
	public float Speed => speed?.Invoke() ?? 0f;
	public float Skid => skid?.Invoke() ?? 0f;
	public float Brake => brake?.Invoke() ?? 0f;
	public int Gear => gear?.Invoke() ?? 0;
	public float Suspension( int wheel ) => suspension?.Invoke( wheel ) ?? 0f;
	public bool IsValid => vehicle.IsValid();

	VehicleState( Component vehicle, Component sounds )
	{
		this.vehicle = vehicle;
		this.sounds = sounds;
		engineOn = GameApi.Getter<bool>( vehicle, "IsEngineOn" );
		throttle = GameApi.Getter<bool>( vehicle, "ThrottleDown" );
		reversing = GameApi.Getter<bool>( vehicle, "Reversing" );
		horn = GameApi.Getter<bool>( sounds, "HornDown" );
		rpm = GameApi.Getter<float>( vehicle, "SoundRpm" );
		speed = GameApi.Getter<float>( vehicle, "Speed" );
		skid = GameApi.Getter<float>( vehicle, "SkidSpeed" );
		brake = GameApi.Getter<float>( vehicle, "BrakeInput" );
		gear = GameApi.Getter<int>( vehicle, "Gear" );
		suspension = GameApi.Method<Func<int, float>>( vehicle, "SuspensionSpeed" );

		if ( GameApi.Get( vehicle, "Engine" ) is { } engine )
		{
			MaxRpm = Number( engine, "MaxRpm", MaxRpm );
			MaxSpeed = MathF.Max( 1f, Number( engine, "MaxSpeed", 85f ) * 17.6f );
		}
	}

	static float Number( object target, string name, float otherwise )
	{
		try { return Convert.ToSingle( GameApi.Get( target, name ) ?? otherwise ); }
		catch ( Exception ) { return otherwise; }
	}

	/// The vehicle on an object, or null.
	public static VehicleState Of( GameObject go )
	{
		Component vehicle = null, sounds = null;
		foreach ( var c in go.Components.GetAll() )
		{
			if ( c.GetType().Name == "FourWheelVehicle" ) vehicle = c;
			else if ( c.GetType().Name == "VehicleSounds" ) sounds = c;
		}
		return vehicle is null ? null : new VehicleState( vehicle, sounds );
	}

	/// Whether its springs and wheels are worked out at all.
	public bool Working { set { if ( vehicle.IsValid() && vehicle.Enabled != value ) vehicle.Enabled = value; } }

	/// Calls back with every knock's speed (inches a second) and place.
	public void OnImpact( Action<float, Vector3> action, bool listen )
	{
		// The event's own field: what += and -= change.
		var e = vehicle.IsValid() ? GameApi.Field( vehicle, "Impacted" ) : null;
		if ( e is null || e.FieldType != typeof( Action<float, Vector3> ) ) return;
		var listeners = e.GetValue( vehicle ) as Action<float, Vector3>;
		e.SetValue( vehicle, listen ? listeners + action : listeners - action );
	}
}

/// A car's own GTA III sounds: its engine (pulling away through the gears, cruising, coasting,
/// idling), horn, doors, skidding, knocks, and for the emergency services and the ice cream van
/// their siren or tune, switched by tapping the horn. Which samples go with which car is the
/// game's own table (<see cref="CarSoundData"/>). Plays for everyone, from what the vehicle syncs.
[Title( "GTA III Car Sounds" ), Category( "GTA III" ), Icon( "volume_up" )]
public sealed class CarSounds : Component
{
	/// The car's model name (kuruma).
	[Property] public string Car { get; set; }

	/// How loud engines are. The game plays its recordings all but as loud as they are, with nothing lost over the
	/// first ten metres, so the camera behind a car hears it in full; that's what 1 comes to here (measured).
	[Property, Range( 0, 2 )] public float EngineVolume { get; set; } = 1f;

	/// How far off engines are heard, metres: as in the game.
	const float EngineRange = 50f;

	/// A tap on the horn shorter than this switches the siren, seconds.
	const float SirenTap = 0.3f;

	CarSoundData data;
	VehicleState vehicle;
	BaseChair seat;
	CarBody shell;

	readonly SfxVoice idle = new( null, EngineRange ), rev = new( null, EngineRange ), cruise = new( null, EngineRange, 12f );
	readonly SfxVoice skid = new( "skid", 60f, 14f ), road = new( "road_noise", 25f, 3f ), reverse = new( "reverse_gear", 25f, 6f );
	readonly SfxVoice horn = new( null, 80f, 40f ), siren = new( null, 110f, 20f );

	SoundHandle pull, coast;
	bool wasOn, wasThrottle, wasOccupied, wasHorn;
	int lastGear;
	float pullPitch = 1f, hornRate = 1f, sirenRate = 1f, doorAt = -1f;
	TimeSince sinceHorn, sinceKnock, sinceBump, sincePull, sinceWarning, sinceThrottle = 10f;
	float lastKnock;

	protected override void OnStart()
	{
		vehicle = VehicleState.Of( GameObject );
		seat = GetComponent<BaseChair>();
		shell = GetComponent<CarBody>();
		var host = GTA3Mount.Current;
		if ( vehicle is null || host is null ) { Enabled = false; return; }

		data = host.CarSoundsOf( Car );
		hornRate = host.SampleRate( SfxBank.NameOf( data.Horn ) ) is var h and > 0 ? data.HornRate / (float)h : 1f;
		sirenRate = host.SampleRate( SfxBank.NameOf( data.Siren ) ) is var s and > 0 ? data.SirenRate / (float)s : 1f;
	}

	protected override void OnDisabled()
	{
		foreach ( var voice in new[] { idle, rev, cruise, skid, road, reverse, horn, siren } ) voice.Stop();
		pull?.Stop( 0.1f );
		coast?.Stop( 0.1f );
		pull = coast = null;
		wasOn = false;
	}

	protected override void OnUpdate()
	{
		if ( vehicle is null || !vehicle.IsValid ) return;
		var at = WorldPosition + Vector3.Up * 20f;
		UpdateDoors( at );
		UpdateEngine( at );
		UpdateHorn( at );

		// Tyres: skidding, and the wheels being knocked up over kerbs and on landing.
		float slide = vehicle.Skid;
		bool skidding = vehicle.EngineOn && slide > MathF.Max( 45f, MathF.Abs( vehicle.Speed ) * 0.15f );
		skid.Update( at, skidding ? Math.Clamp( slide / 350f, 0.15f, 0.6f ) : 0f, 0.9f + Math.Clamp( slide / 1500f, 0f, 0.25f ) );

		if ( sinceBump > 0.25f )
		{
			float hardest = 0;
			for ( int i = 0; i < 4; i++ ) hardest = MathF.Max( hardest, vehicle.Suspension( i ) );
			if ( hardest > 60f )
			{
				sinceBump = 0;
				Sfx.Play( hardest > 160f ? "suspension_fast_move" : "tyre_bump", at, Math.Clamp( hardest / 300f, 0.1f, 0.6f ), Random.Shared.Float( 0.9f, 1.1f ), 30f );
			}
		}
	}

	bool doorUsed;

	/// A passenger's getting in or out.
	internal void UseDoor() => doorUsed = true;

	void UpdateDoors( Vector3 at )
	{
		bool occupied = seat.IsValid() && seat.IsOccupied;
		var (open, close) = data.Doors switch
		{
			0 => ("old_car_door_open", "old_car_door_close"),
			2 => ("truck_door_open", "truck_door_close"),
			3 => ("air_brakes", "air_brakes"),
			_ => ("new_car_door_open", "new_car_door_close"),
		};
		if ( occupied != wasOccupied || doorUsed )
		{
			wasOccupied = occupied;
			doorUsed = false;
			Sfx.Play( open, at, 0.6f, 1f, 30f );
			doorAt = Time.Now + 0.55f;
		}
		if ( doorAt >= 0 && Time.Now >= doorAt )
		{
			doorAt = -1f;
			if ( data.Doors != 3 ) Sfx.Play( close, at, 0.6f, 1f, 30f );
		}
	}

	/// Which engine it is, and what the recordings of it that go round are called.
	int named = -1;
	string afterAccel, revving, idling;

	/// Under throttle: the engine's long recording of pulling away, taken up again a little further
	/// on and higher at each gear, and once it runs out its cruising loop. Off it: the overrun
	/// recording, over the revs dying down to the idle.
	void UpdateEngine( Vector3 at )
	{
		if ( named != data.Engine )
		{
			named = data.Engine;
			(afterAccel, revving, idling) = ($"car_after_accel_{named}", $"car_rev_{named}", $"car_idle_{named}");
		}
		// A throttle that flickers (a trigger barely held) counts as held, or the recording starts over each time.
		if ( vehicle.Throttle ) sinceThrottle = 0;
		bool on = vehicle.EngineOn, throttle = on && sinceThrottle < 0.15f;
		int n = data.Engine, gear = Math.Max( 0, vehicle.Gear );
		float revs = Math.Clamp( vehicle.Rpm / vehicle.MaxRpm, 0f, 1.1f );
		float fast = Math.Clamp( MathF.Abs( vehicle.Speed ) / vehicle.MaxSpeed, 0f, 1.1f );
		bool backwards = vehicle.Reversing;

		if ( on && !wasOn ) Sfx.Play( "car_starter", at, 0.5f, 1f, 30f );
		wasOn = on;

		if ( throttle && !backwards )
		{
			bool shifted = gear > lastGear && sincePull > 0.8f;
			if ( !wasThrottle || shifted )
			{
				coast?.Stop( 0.1f );
				coast = null;
				pull?.Stop( 0.08f );
				pullPitch = 0.95f + 0.05f * Math.Min( gear, 5 );
				pull = Sfx.Play( $"car_accel_{n}", at, EngineVolume, pullPitch, EngineRange );
				// Already rolling: skip the start, as far as the speed is from a standstill.
				float skip = Math.Clamp( shifted ? 0.3f : fast * 0.6f, 0f, 0.7f );
				if ( pull.IsValid() && skip > 0f ) pull.Time = (GTA3Mount.Current?.SampleLength( $"car_accel_{n}" ) ?? 0f) * skip;
				sincePull = 0;
			}
		}
		else if ( pull is not null )
		{
			pull.Stop( 0.12f );
			pull = null;
			if ( on && fast > 0.12f ) coast = Sfx.Play( $"car_finger_off_accel_{n}", at, EngineVolume * 0.75f, 0.75f + 0.35f * fast, EngineRange );
		}
		lastGear = gear;
		wasThrottle = throttle && !backwards;

		if ( pull is not null && !(pull.IsValid() && pull.IsPlaying) && sincePull > 0.3f ) pull = null;
		if ( coast is not null && !(coast.IsValid() && coast.IsPlaying) ) coast = null;
		if ( pull.IsValid() )
		{
			pull.Volume = EngineVolume;
			pull.Position = at;
			pull.Pitch = pullPitch;
		}
		if ( coast.IsValid() ) coast.Position = at;

		bool pulling = pull is not null, coasting = coast is not null;
		cruise.Update( at, wasThrottle && !pulling ? EngineVolume : 0f, 0.8f + 0.35f * MathF.Max( fast, revs * 0.8f ), afterAccel );

		float moving = Math.Clamp( fast * 6f, 0f, 1f );
		float over = !on || wasThrottle ? 0f : MathF.Max( moving, backwards && throttle ? 1f : 0f ) * (coasting ? 0.35f : 0.7f);
		rev.Update( at, over * EngineVolume, 0.55f + 0.75f * MathF.Max( revs, fast ), revving );
		idle.Update( at, on && !wasThrottle ? EngineVolume * 0.7f * (1f - moving) : 0f, 1f + 0.4f * revs, idling );
		road.Update( at, on ? Math.Clamp( (fast - 0.25f) * 0.35f, 0f, 0.25f ) : 0f, 0.7f + 0.5f * fast );
		reverse.Update( at, on && backwards && fast > 0.01f ? 0.18f : 0f, 0.7f + fast * 2f );

		// Lorries and buses warn when reversing.
		if ( on && backwards && data.Doors >= 2 && sinceWarning > 1.05f )
		{
			sinceWarning = 0;
			Sfx.Play( "reverse_warning", at, 0.35f, 1f, 50f );
		}
	}

	float honkUntil;

	/// The siren: by a tap of the horn, or for whoever's driving it to a callout. Or the ice cream van's tune.
	[Sync( SyncFlags.FromHost )] public bool Siren { get; internal set; }

	/// The siren or the tune is going: not from a wreck, whatever it was doing before.
	public bool Wailing => Siren && !Wrecked;
	bool Wrecked => shell.IsValid() && shell.Exploded;

	/// Whether the horn's going, whoever's leaning on it.
	public bool Honking => !Wrecked && !data.HasTune && (vehicle?.Horn == true || Time.Now < honkUntil);

	/// Leans on the horn for a while, for whoever's driving it in the traffic.
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Unreliable )]
	public void Honk( float seconds ) => honkUntil = Time.Now + seconds;

	void UpdateHorn( Vector3 at )
	{
		bool down = vehicle.Horn && !Wrecked, wailing = Wailing;
		if ( down && !wasHorn ) sinceHorn = 0;
		if ( Networking.IsHost )
		{
			if ( Wrecked ) Siren = false;
			// The tune changes as soon as the key's down, however long it's held.
			else if ( data.HasTune ? down && !wasHorn : data.HasSiren && !down && wasHorn && sinceHorn < SirenTap ) Siren = !Siren;
		}
		wasHorn = down;

		// With the siren going, the horn makes it wail faster, as in the game.
		bool police = data.Siren == 21, fastWail = wailing && police && down && sinceHorn > SirenTap;
		horn.Update( at, Honking && !wailing ? 0.7f : 0f, hornRate, SfxBank.NameOf( data.Horn ) );
		siren.Update( at, wailing ? 0.6f : 0f, fastWail ? 1f : sirenRate, fastWail ? "siren_fast" : SfxBank.NameOf( data.Siren ) );
	}

	/// A knock at a speed, inches a second (told by <see cref="CarBody"/>).
	internal void Knocked( float speed, Vector3 at )
	{
		if ( speed < 70f || (sinceKnock < 0.15f && speed <= lastKnock) ) return;
		sinceKnock = 0;
		lastKnock = speed;
		Clang( speed, at );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Unreliable )]
	public void Clang( float speed, Vector3 at )
	{
		float volume = Math.Clamp( speed / 700f, 0.15f, 1f ), pitch = Random.Shared.Float( 0.92f, 1.08f );
		if ( speed < 250f ) Sfx.Play( Sfx.Take( "col_car_panel", 6 ), at, volume, pitch, 40f );
		else Sfx.Play( Sfx.Take( "col_car", 5 ), at, volume, pitch, 80f );
		if ( speed > 160f ) MapParticles.Current?.Sparks( at, Vector3.Up, (int)Math.Clamp( speed / 70f, 2f, 12f ) );
		if ( speed > 600f ) Sfx.Play( "glass_crack", at, 0.6f, 1f, 40f );
	}
}

/// The car's colours: one of its pairs in carcols.dat, by the object's id, so each car spawned
/// draws its own and everyone in the game sees the same.
[Title( "GTA III Car Paint" ), Category( "GTA III" ), Icon( "palette" )]
public sealed class CarPaintJob : Component
{
	/// The car's model name (kuruma).
	[Property] public string Car { get; set; }

	protected override void OnStart()
	{
		var renderer = GetComponent<ModelRenderer>();
		if ( !renderer.IsValid() || GTA3Mount.Current is not { } host || host.CarPaints( Car ) is not { Count: > 1 } paints ) return;
		if ( Networking.IsHost && Coat < 0 ) Coat = (int)((uint)GameObject.Id.GetHashCode() % paints.Count);
		else Coated();
	}

	/// Which of its colours.
	[Sync( SyncFlags.FromHost ), Change( nameof( CoatTold ) )] public int Coat { get; private set; } = -1;

	void CoatTold( int was, int now ) => Coated();

	void Coated()
	{
		if ( Coat < 0 || GetComponent<ModelRenderer>() is not { } renderer || GTA3Mount.Current is not { } host || host.CarPaints( Car ) is not { Count: > 1 } paints ) return;
		Paint( host, renderer, paints[Coat % paints.Count] );
	}

	/// Another of its colours.
	internal void Respray()
	{
		if ( GTA3Mount.Current?.CarPaints( Car ) is { Count: > 1 } paints ) Coat = (Math.Max( Coat, 0 ) + Random.Shared.Next( 1, paints.Count )) % paints.Count;
	}

	void Paint( GTA3Mount host, ModelRenderer renderer, CarPaint paint )
	{
		host.Paint( renderer, Car, paint );
		foreach ( var part in GameObject.Children )
			if ( part.Name.StartsWith( "part_" ) && part.GetComponent<ModelRenderer>( true ) is { } r ) host.Paint( r, Car, paint );
	}

	/// Gives a renderer another's paint, for the same model.
	internal static void Copy( ModelRenderer from, ModelRenderer to )
	{
		for ( int i = 0; i < to.Materials.Count && i < from.Materials.Count; i++ )
			if ( from.Materials.GetOverride( i ) is { } material ) to.Materials.SetOverride( i, material );
	}
}

/// The car's lights, at its .dff's light dummies: headlights from dusk to dawn while it's driven,
/// tail lights with them, brake lights and reversing lights whenever they're used.
[Title( "GTA III Car Lights" ), Category( "GTA III" ), Icon( "highlight" )]
public sealed class CarLights : Component
{
	/// The left-hand lamps' places on the car, inches; the right-hand ones mirror them.
	[Property] public Vector3 Headlight { get; set; }
	[Property] public Vector3 Taillight { get; set; }

	[Property] public float Brightness { get; set; } = 30f;

	[Property] public string CoronaTexture { get; set; } = "mount://gta3/models/txd/particle.txd/coronastar.vtex";

	VehicleState vehicle;
	GameObject root;
	SpotLight beam;
	readonly SpriteRenderer[] glows = new SpriteRenderer[4];

	// The lights on the roof of the emergency services' cars: red one side, blue or white the other.
	CarSounds sounds;
	readonly SpriteRenderer[] beacons = new SpriteRenderer[2];
	PointLight beaconLight;
	Color otherSide;

	protected override void OnStart()
	{
		vehicle = VehicleState.Of( GameObject );
		if ( vehicle is null ) { Enabled = false; return; }

		root = new GameObject( GameObject, true, "lights" );
		root.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;

		var lamp = new GameObject( root, false, "headlights" );
		lamp.LocalPosition = Headlight.WithY( 0 ) + Vector3.Forward * 6f;
		lamp.LocalRotation = Rotation.FromPitch( 6f );
		beam = lamp.Components.Create<SpotLight>();
		beam.Radius = 1600f;
		beam.ConeOuter = 38f;
		beam.ConeInner = 14f;
		beam.Shadows = false;

		var texture = Texture.Load( CoronaTexture );
		var sprite = texture is not null && texture.IsValid ? Sprite.FromTexture( texture ) : null;
		for ( int i = 0; i < 4; i++ )
		{
			var place = i < 2 ? Headlight : Taillight;
			var go = new GameObject( root, false, i < 2 ? "headlight" : "tail light" );
			go.LocalPosition = place.WithY( i % 2 == 0 ? place.y : -place.y ) + Vector3.Forward * (i < 2 ? 4f : -4f);
			var r = glows[i] = go.Components.Create<SpriteRenderer>();
			if ( sprite is not null ) r.Sprite = sprite;
			r.Additive = true;
			r.Lighting = false;
			r.Shadows = false;
			r.Billboard = SpriteRenderer.BillboardMode.Always;
			r.DepthFeather = 6f;
		}

		sounds = GetComponent<CarSounds>();
		if ( sounds?.Car is not ("police" or "enforcer" or "fbicar" or "ambulan" or "firetruk") || GetComponent<ModelRenderer>()?.Model is not { } model ) return;
		otherSide = sounds.Car is "ambulan" or "firetruk" ? new Color( 1f, 0.9f, 0.8f ) : new Color( 0.1f, 0.25f, 1f );
		var roof = new Vector3( model.Bounds.Center.x + (sounds.Car is "police" or "fbicar" ? -4f : model.Bounds.Size.x * 0.3f), 0f, model.Bounds.Maxs.z + 1f );
		for ( int i = 0; i < 2; i++ )
		{
			var go = new GameObject( root, false, "beacon" );
			go.LocalPosition = roof.WithY( model.Bounds.Size.y * (i == 0 ? 0.22f : -0.22f) );
			var r = beacons[i] = go.Components.Create<SpriteRenderer>();
			if ( sprite is not null ) r.Sprite = sprite;
			r.Additive = true;
			r.Lighting = false;
			r.Shadows = false;
			r.Billboard = SpriteRenderer.BillboardMode.Always;
			r.DepthFeather = 6f;
			r.Size = new Vector2( 52f, 52f );
		}
		var lamp2 = new GameObject( root, false, "beacon light" );
		lamp2.LocalPosition = roof + Vector3.Up * 14f;
		beaconLight = lamp2.Components.Create<PointLight>();
		beaconLight.Shadows = false;
		beaconLight.Radius = 420f;
	}

	void Flash()
	{
		if ( !beaconLight.IsValid() ) return;
		bool on = sounds.IsValid() && sounds.Wailing;
		int side = (int)(Time.Now * 5f) & 1;
		for ( int i = 0; i < 2; i++ )
		{
			bool lit = on && i == side;
			if ( beacons[i].GameObject.Enabled != lit ) beacons[i].GameObject.Enabled = lit;
			beacons[i].Color = i == 0 ? new Color( 1f, 0.08f, 0.05f ) : otherSide;
		}
		if ( beaconLight.GameObject.Enabled != on ) beaconLight.GameObject.Enabled = on;
		beaconLight.LightColor = (side == 0 ? new Color( 1f, 0.08f, 0.05f ) : otherSide) * 5f;
	}

	protected override void OnDestroy() => root?.Destroy();

	protected override void OnUpdate()
	{
		if ( vehicle is null || !vehicle.IsValid || !root.IsValid() ) return;
		Flash();

		bool on = vehicle.EngineOn, night = on && MapLights.Darkness( MapLights.Now ) > 0.2f;
		bool braking = on && vehicle.Brake > 0.05f && !vehicle.Reversing;
		beam.LightColor = new Color( 1f, 0.95f, 0.8f ) * Brightness;
		if ( beam.GameObject.Enabled != night ) beam.GameObject.Enabled = night;

		var eye = Scene.Camera?.WorldPosition ?? WorldPosition;
		for ( int i = 0; i < 4; i++ )
		{
			bool front = i < 2;
			Color colour = front ? night ? new Color( 1f, 0.95f, 0.8f ) : Color.Black
				: vehicle.Reversing && on ? new Color( 0.7f, 0.7f, 0.65f )
				: braking ? new Color( 1f, 0.05f, 0.03f ) : night ? new Color( 0.45f, 0.02f, 0.01f ) : Color.Black;

			// Only from the side they face.
			var glow = glows[i];
			var toEye = (eye - glow.WorldPosition).Normal;
			float facing = Math.Clamp( toEye.Dot( WorldRotation.Forward ) * (front ? 1f : -1f) * 2f, 0f, 1f );
			bool show = facing > 0f && colour != Color.Black;
			if ( glow.GameObject.Enabled != show ) glow.GameObject.Enabled = show;
			if ( !show ) continue;
			glow.Color = new Color( colour.r * facing, colour.g * facing, colour.b * facing, 1f );
			float size = front ? 46f : braking ? 34f : 24f;
			glow.Size = new Vector2( size, size );
		}
	}
}

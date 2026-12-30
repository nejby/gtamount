using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

using NVector3 = System.Numerics.Vector3;

/// The police helicopter's model in pieces: the hull, and what comes off it when it's shot down (the rotors, the tail
/// and the skids), each round its own middle.
sealed class ChopperModelLoader : ResourceLoader<GTA3Mount>
{
	public const string Body = "body", Top = "toprotor", Tail = "backrotor", Boom = "tail", LeftSkid = "skid_left", RightSkid = "skid_right";

	public static readonly string[] Parts = { Body, Top, Tail, Boom, LeftSkid, RightSkid };

	/// Which of them a piece of the game's model belongs to.
	static string PartOf( string frame ) => Parts.FirstOrDefault( p => p.Equals( frame, StringComparison.OrdinalIgnoreCase ) ) ?? Body;

	/// Where one of them goes, in the game's coordinates.
	public static NVector3 Home( string part ) => GTA3Mount.Current?.ChopperFrames.GetValueOrDefault( part ) ?? default;

	readonly CarDefinition craft;
	readonly string part;

	public ChopperModelLoader( CarDefinition craft, string part )
	{
		this.craft = craft;
		this.part = part;
	}

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		var data = Host.FindModel( craft.Name ).ReadData();
		var frames = Dff.FramePositions( data );
		var axle = part == Body ? default : frames.GetValueOrDefault( part );
		var maker = new CarModelLoader( craft );
		Vector3 Place( NVector3 p ) => CarModelLoader.ToSbox( p - axle );
		var pieces = Dff.Read( data ).Where( m => PartOf( m.FrameName ) == part ).ToList();
		// The rotors are flat, and to be seen from below as well.
		bool rotor = part is Top or Tail;
		if ( rotor ) pieces.AddRange( pieces.Select( m => new DffMesh { FrameName = m.FrameName, Positions = m.Positions, Normals = m.Normals?.Select( n => -n ).ToArray(), Uvs = m.Uvs, Colours = m.Colours, Indices = Enumerable.Reverse( m.Indices ).ToArray(), TriangleMaterials = Enumerable.Reverse( m.TriangleMaterials ).ToArray(), Materials = m.Materials } ).ToList() );
		builder.AddBone( "root", Vector3.Zero, Rotation.Identity, null );
		var meshes = pieces.SelectMany( m => maker.CreateMeshes( Host, m, Host.TxdOf( craft.Name ), Host.CarPaintOf( craft.Name ), 0, Place, CarModelLoader.Direction ) ).ToArray();
		if ( meshes.Length > 0 ) builder.AddMeshes( meshes );
		var points = CarModelLoader.HullPoints( pieces.SelectMany( m => m.Positions ).Select( Place ).ToList() );
		if ( rotor && points.Count > 0 )
		{
			// Too thin to be solid as it is.
			var thick = part == Top ? Vector3.Up * 2f : Vector3.Left * 2f;
			points = points.SelectMany( p => new[] { p + thick, p - thick } ).ToList();
		}
		if ( points.Count >= 4 ) builder.AddCollisionHull( points );
		return builder.Create();
	}
}

/// The police helicopter that comes with three stars, and another with five. Keeps over whoever it's after, a little
/// above the roofs, with its light on where they were a moment ago: once that's stayed on them long enough, it opens
/// fire. Shot at enough it comes down as in the game: round and round, its tail blown off on the way, and blows up when it
/// hits something. The host flies it; everyone sees and hears it for themselves.
[Hide]
public sealed class PoliceHelicopter : Component, Component.IDamageable
{
	const float Metre = DffModelLoader.Scale;

	/// What it can take, and what a bullet of its does.
	const float Toughness = 700f, Bullet = 20f;

	/// How fast it comes from how far off, metres a second, and how quickly it gets there, a second squared.
	const float FarSpeed = 50f, MiddleSpeed = 35f, NearSpeed = 20f, Push = 7f;

	/// How far round its light reaches, how near it has to be kept, and from how far off it's any use: metres.
	const float LightRadius = 6f, LightOn = 7f, LightFar = 60f;

	/// How far behind them the light is, seconds.
	const float LightLag = 1.6f;

	/// One of these is behind a corona at the tail; it goes on and off this often, seconds.
	const float Blink = 0.512f;

	[Sync( SyncFlags.FromHost )] Vector3 LitPlace { get; set; }
	[Sync( SyncFlags.FromHost )] bool Lit { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Falling { get; private set; }

	/// On its way down its tail's been blown off, and it burns.
	[Sync( SyncFlags.FromHost )] bool TailLost { get; set; }

	/// How long after it's shot down the tail goes, and how long before it blows up if it's hit nothing, seconds.
	const float TailAfter = 3f, BlowsAfter = 10f;

	/// How fast it sinks and slides on its way down, metres a second.
	const float SinkSpeed = 2.5f, SlideSpeed = 7.5f;

	internal GameObject Suspect { get; private set; }

	/// Which of them this is to whoever it's after, 0 or 1: the second keeps higher and further off.
	internal int Number { get; private set; }

	GameObject top, tail, boom, lamp, back;
	CarFire fire;
	CarSmoke smoke;
	SpotLight beam;
	PointLight blinker;
	readonly SfxVoice blades = new( "heli_1", 230f, 3f );

	Vector3 velocity;
	readonly Queue<(float When, Vector3 At)> trail = new();
	float health = Toughness, turning, onThem, nextShot, nextCall, fellAt, sideways, sidewaysUntil;
	bool chasing = true, leaving, sees;
	TimeSince sinceLook, sinceRoof;
	float roof;
	GameObject hurtBy;

	public override string ToString() => $"helicopter {Number} after {Suspect?.Name}: {(Falling ? "falling" : leaving ? "leaving" : chasing ? "chasing" : "hovering")} at {WorldPosition / Metre:0}, {velocity.Length / Metre:0} m/s, {(Suspect.IsValid() ? (Suspect.WorldPosition - WorldPosition).WithZ( 0 ).Length / Metre : 0):0} m off, {(sees ? "sees" : "doesn't see")}, light on them {onThem:0.0}s, health {health:0}";

	internal static PoliceHelicopter Send( Scene scene, GameObject suspect, int number )
	{
		var way = Rotation.FromYaw( Random.Shared.Float( 0f, 360f ) ).Forward;
		var go = new GameObject( true, "Police helicopter" );
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldPosition = suspect.WorldPosition + way * 230f * Metre + Vector3.Up * 60f * Metre;
		go.WorldRotation = Rotation.LookAt( -way );
		var craft = go.Components.Create<PoliceHelicopter>();
		craft.Suspect = suspect;
		craft.Number = number;
		craft.velocity = -way * 20f * Metre;
		craft.LitPlace = suspect.WorldPosition;
		if ( Networking.IsActive ) go.NetworkSpawn();
		return craft;
	}

	protected override void OnStart()
	{
		var body = Model.Load( GTA3Mount.Current?.ChopperPart( ChopperModelLoader.Body ) );
		Components.GetOrCreate<ModelRenderer>().Model = body;
		Components.GetOrCreate<ModelCollider>().Model = body;
		GameObject Part( string name, NVector3 at, string model = null )
		{
			var go = new GameObject( GameObject, true, name );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.LocalPosition = CarModelLoader.ToSbox( at );
			if ( model is not null ) go.Components.Create<ModelRenderer>().Model = Model.Load( GTA3Mount.Current?.ChopperPart( model ) );
			// The tail and the skids are to be hit as well.
			if ( model is ChopperModelLoader.Boom or ChopperModelLoader.LeftSkid or ChopperModelLoader.RightSkid )
				go.Components.Create<ModelCollider>().Model = go.GetComponent<ModelRenderer>().Model;
			return go;
		}
		GameObject Own( string part ) => Part( part, ChopperModelLoader.Home( part ), part );
		top = Own( ChopperModelLoader.Top );
		tail = Own( ChopperModelLoader.Tail );
		boom = Own( ChopperModelLoader.Boom );
		Own( ChopperModelLoader.LeftSkid );
		Own( ChopperModelLoader.RightSkid );
		lamp = Part( "searchlight", new NVector3( 0f, 3f, -2.6f ) );
		beam = lamp.Components.Create<SpotLight>();
		beam.LightColor = new Color( 0.95f, 0.97f, 1f ) * 22f;
		beam.Radius = 90f * Metre;
		beam.Shadows = true;
		beam.Enabled = false;
		back = Part( "tail light", new NVector3( 0f, -9f, 0.6f ) );
		blinker = back.Components.Create<PointLight>();
		blinker.LightColor = new Color( 1f, 0.05f, 0.03f ) * 6f;
		blinker.Radius = 7f * Metre;
		blinker.Shadows = false;
	}

	protected override void OnDisabled()
	{
		blades.Stop();
		fire?.Destroy();
		smoke?.Destroy();
		fire = null;
		smoke = null;
	}

	/// Every computer has its own bits of it flying about.
	void LoseTail()
	{
		foreach ( var part in new[] { tail, boom } )
		{
			part.Enabled = false;
			Throw( part.WorldTransform, WorldRotation, IsProxy ? Vector3.Zero : velocity, part.Name );
		}
		back.Enabled = false;
		foreach ( var part in GetComponentsInChildren<ModelRenderer>() ) part.Tint = PlaneWreck.Burnt;
		fire = new CarFire( GameObject, CarModelLoader.ToSbox( new NVector3( 0f, -3f, 0.8f ) ), 30f );
		smoke = new CarSmoke( GameObject, CarModelLoader.ToSbox( new NVector3( 0f, -3f, 1f ) ), PlaneWreck.HelicopterSmoke );
	}

	/// A part comes off, burnt, turning the way the game has each of them turn.
	internal static void Throw( Transform from, Rotation craft, Vector3 velocity, string part )
	{
		if ( !CarPiece.Room || Model.Load( GTA3Mount.Current?.ChopperPart( part ) ) is not { } model ) return;
		var piece = new GameObject( true, $"helicopter {part}" );
		piece.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		piece.Tags.Add( "debris" );
		// Off the hull before it's solid.
		var out_ = part switch
		{
			ChopperModelLoader.Top => craft.Up,
			ChopperModelLoader.LeftSkid => craft.Left - craft.Up,
			ChopperModelLoader.RightSkid => craft.Right - craft.Up,
			_ => craft.Backward,
		};
		piece.WorldTransform = from.Add( out_ * 14f, true );
		var renderer = piece.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.Tint = PlaneWreck.Burnt;
		piece.AddComponent<ModelCollider>().Model = model;
		var body = piece.AddComponent<Rigidbody>();
		body.MassOverride = 40f;
		body.Velocity = velocity.WithZ( 0 ) + (out_ * 3f + Vector3.Up * 2f + Vector3.Random) * Metre;
		body.AngularVelocity = part switch
		{
			ChopperModelLoader.Tail => craft.Left * 20f,
			ChopperModelLoader.Top => craft.Up * 20f,
			_ => craft.Forward * Random.Shared.Float( 3f, 6f ) + craft.Left * Random.Shared.Float( -2f, 2f ),
		};
		piece.AddComponent<CarPiece>();
	}

	protected override void OnUpdate()
	{
		if ( !top.IsValid() ) return;
		if ( TailLost && boom.Enabled ) LoseTail();
		fire?.Update( 1.3f );
		smoke?.Update( true, true );
		float spin = Falling ? 0.5f : 1f;
		top.LocalRotation = Rotation.FromYaw( Time.Now * 830f * spin % 360f );
		tail.LocalRotation = Rotation.FromPitch( Time.Now * 1300f * spin % 360f );
		blades.Update( WorldPosition, 0.9f, Falling ? 0.75f : 1f );
		blinker.Enabled = Time.Now % Blink < Blink * 0.5f;
		beam.Enabled = Lit && !Falling;
		if ( !beam.Enabled ) return;
		var to = LitPlace - lamp.WorldPosition;
		lamp.WorldRotation = Rotation.LookAt( to );
		beam.ConeOuter = MathF.Atan2( LightRadius * Metre, MathF.Max( to.Length, 1f ) ).RadianToDegree();
		beam.ConeInner = beam.ConeOuter * 0.8f;
	}

	float Roof( Vector3 at )
	{
		var hit = Scene.Trace.Ray( at.WithZ( 260f * Metre ), at.WithZ( -10f * Metre ) ).WithoutTags( "player", "trigger", "debris", Ped.Tag ).IgnoreGameObjectHierarchy( GameObject ).IgnoreDynamic().Run();
		return hit.Hit ? hit.HitPosition.z / Metre : 0f;
	}

	bool Clear( Vector3 to ) => !Scene.Trace.Ray( WorldPosition + Vector3.Down * 2f * Metre, to ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreGameObjectHierarchy( GameObject ).IgnoreDynamic().Run().Hit;

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		float dt = Time.Delta;
		if ( Falling ) { Fall( dt ); return; }

		leaving = !Suspect.IsValid() || MapWanted.HelicoptersFor( Suspect ) <= Number || MapWanted.IsBusted( Suspect );
		var here = WorldPosition;
		if ( leaving )
		{
			Lit = false;
			onThem = 0f;
			var off = Suspect.IsValid() ? (here - Suspect.WorldPosition).WithZ( 0 ).Normal : WorldRotation.Forward.WithZ( 0 ).Normal;
			Fly( off * 35f * Metre, here.z + 40f * Metre, WorldRotation.Yaw() + 0f, off, dt );
			if ( Viewers.Distance( Scene, here ) > 320f * Metre ) GameObject.Destroy();
			return;
		}

		var target = Suspect.WorldPosition;
		var to = (target - here).WithZ( 0 );
		float distance = to.Length / Metre;
		if ( sinceLook > 0.2f )
		{
			sinceLook = 0;
			sees = Clear( target + Vector3.Up * 50f );
			trail.Enqueue( (Time.Now, target) );
		}

		if ( chasing ) { if ( distance < 1f || distance < 30f - Number * 7.5f && sees ) chasing = false; }
		else if ( distance > 40f - Number * 10f ) chasing = true;

		// No faster than it can stop from by the time it's there.
		float pace = MathF.Min( distance > 100f ? FarSpeed : distance > 75f ? MiddleSpeed : NearSpeed, 4f + MathF.Sqrt( 1.5f * Push * MathF.Max( 0f, distance - 15f ) ) );
		var wanted = to.Normal * (pace * Metre);
		if ( !chasing )
		{
			// Something's between them: round it, one way or the other.
			if ( sees ) sidewaysUntil = 0f;
			else if ( Time.Now > sidewaysUntil ) { sidewaysUntil = Time.Now + 6f; sideways = Random.Shared.Float() < 0.5f ? -1f : 1f; }
			wanted = sees ? Vector3.Zero : to.Normal.Cross( Vector3.Up ) * (sideways * 8f * Metre);
		}

		if ( sinceRoof > 0.25f )
		{
			sinceRoof = 0;
			// What it's over, and what it will be.
			roof = MathF.Max( Roof( here ), Roof( here + velocity.WithZ( 0 ) * 1.2f ) );
		}
		float height = MathF.Max( roof, target.z / Metre ) + (chasing ? 12f : 8f) + Number * 5f + MathF.Sin( Time.Now * MathF.Tau / 2.048f ) * 1f;
		Fly( wanted, height * Metre, 0f, to.Normal, dt );
		Search( target, distance, dt );
	}

	void Fly( Vector3 wanted, float height, float _, Vector3 facing, float dt )
	{
		var flat = velocity.WithZ( 0 );
		flat += (wanted - flat).ClampLength( Push * Metre * dt );
		float climb = Math.Clamp( (height - WorldPosition.z) * 0.5f, -15f * Metre, 15f * Metre );
		velocity = flat.WithZ( velocity.z.Approach( climb, 11f * Metre * dt ) );
		WorldPosition += velocity * dt;

		float yaw = WorldRotation.Yaw();
		float turn = facing.Length > 0.1f ? MathX.DeltaDegrees( yaw, Rotation.LookAt( facing ).Yaw() ) : 0f;
		turning = turning.Approach( Math.Clamp( turn * 1.2f, -70f, 70f ), 90f * dt );
		yaw += turning * dt;
		var local = Rotation.FromYaw( yaw ).Inverse * flat / Metre;
		var lean = new Angles( Math.Clamp( local.x * 0.55f, -18f, 22f ), yaw, Math.Clamp( -local.y * 0.7f + turning * 0.08f, -22f, 22f ) );
		WorldRotation = Rotation.Slerp( WorldRotation, lean.ToRotation(), 1f - MathF.Exp( -4f * dt ) );
	}

	/// The light goes over the ground after them, and what comes of its finding them.
	void Search( Vector3 target, float distance, float dt )
	{
		while ( trail.Count > 1 && Time.Now - trail.Peek().When > LightLag ) trail.Dequeue();
		var then = trail.Count > 0 ? trail.Peek().At : target;
		var velocityThen = (PassengerSeat.RideOf( Suspect ) ?? Suspect).GetComponent<Rigidbody>()?.Velocity ?? Vector3.Zero;
		var goal = then + velocityThen.WithZ( 0 ) * 0.6f;
		LitPlace += (goal - LitPlace) * (1f - MathF.Exp( -2.5f * dt ));
		Lit = distance < LightFar && sees;

		int stars = MapWanted.LevelOf( Suspect );
		onThem = Lit && (LitPlace - target).Length < LightOn * Metre ? onThem + dt : 0f;
		if ( onThem <= 0f ) return;
		if ( Time.Now > nextCall )
		{
			nextCall = Time.Now + Random.Shared.Float( 4.5f, 8.6f );
			Everyone.Hear( SfxBank.NameOf( FirstCall + Random.Shared.Next( Calls ) ), WorldPosition, 1f, 1f, 110f );
		}
		if ( onThem < stars switch { <= 3 => 10f, 4 => 5f, 5 => 3.5f, _ => 2f } || Time.Now < nextShot ) return;
		nextShot = Time.Now + 0.2f;
		Shoot( target );
	}

	/// What's shouted from it: 29 of the bank's voices, from this one.
	const int FirstCall = 566, Calls = 29;

	void Shoot( Vector3 target )
	{
		var muzzle = WorldTransform.PointToWorld( CarModelLoader.ToSbox( new NVector3( 0f, 3f, -1.6f ) ) );
		var aim = target + Vector3.Up * 40f + new Vector3( Random.Shared.Float( -2.5f, 2.5f ), Random.Shared.Float( -2.5f, 2.5f ), Random.Shared.Float( -0.6f, 0.6f ) ) * Metre;
		var direction = (aim - muzzle).Normal;
		Everyone.Hear( "uzi_left", muzzle, 1f, Random.Shared.Float( 0.85f, 0.95f ), 180f );
		Everyone.See( Sight.Flash, muzzle, direction, 1 );
		var hit = Scene.Trace.Ray( muzzle, muzzle + direction * 120f * Metre ).WithoutTags( "trigger", "water", "debris" ).IgnoreGameObjectHierarchy( GameObject ).Run();
		if ( !hit.Hit || !hit.GameObject.IsValid() ) return;
		bool player = hit.GameObject.GetComponentInParent<PlayerController>() is not null;
		if ( player ) Everyone.See( Sight.Blood, hit.HitPosition, direction, 1 );
		else Everyone.See( Sight.Sparks, hit.HitPosition, hit.Normal, 3 );
		Everyone.Hear( player ? "bullet_ped" : Sfx.Take( "bullet_wall", 3 ), hit.HitPosition, 0.6f, 1f, 35f );
		if ( hit.GameObject.GetComponentInParent<IDamageable>() is not { } victim || victim is Ped ) return;
		var damage = new DamageInfo( Bullet, GameObject, GameObject ) { Origin = muzzle, Position = hit.HitPosition };
		damage.Tags.Add( "bullet" );
		victim.OnDamage( damage );
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || Falling || damage.Tags?.Has( "impact" ) == true ) return;
		if ( Culprit.Of( damage.Attacker ) is { } who && who.IsValid() ) hurtBy = who;
		health -= damage.Damage;
		if ( health > 0f ) return;
		Falling = true;
		fellAt = Time.Now;
		turning = Random.Shared.Float() < 0.5f ? -143f : 143f;
		sideways = Random.Shared.Float() < 0.5f ? -1f : 1f;
		slide = (Suspect.IsValid() ? Suspect.WorldPosition - WorldPosition : WorldRotation.Forward).WithZ( 0 ).Normal.Cross( Vector3.Up );
		if ( Culprit.IsPlayer( hurtBy ) ) MapWanted.Commit( hurtBy, Crime.ShootHeli, GameObject, seen: true );
		MapWanted.HelicopterLost( Suspect );
	}

	Vector3 slide;

	/// Round and round and down, by the game's rules: it sinks and slides off to one side, or the other if there's
	/// something there. After three seconds its tail blows off, and it spins the other way, faster and faster. When it hits
	/// something, or after ten seconds, it blows up; what's left of it falls to the ground.
	void Fall( float dt )
	{
		float since = Time.Now - fellAt;
		if ( !TailLost && since > TailAfter )
		{
			TailLost = true;
			turning *= -2.5f;
			Bang( WorldPosition + WorldRotation.Backward * 2.5f * Metre );
		}
		turning = TailLost ? Math.Clamp( turning * MathF.Pow( 1.9f, dt ), -720f, 720f ) : turning * MathF.Pow( 0.78f, dt );
		if ( Hits( WorldPosition + slide * (sideways * 4f * Metre), 2f ) ) sideways = -sideways;
		var flat = velocity.WithZ( 0 );
		flat += (slide * (sideways * SlideSpeed * Metre) - flat).ClampLength( 5f * Metre * dt );
		velocity = flat.WithZ( velocity.z.Approach( -SinkSpeed * Metre, 2.5f * Metre * dt ) );
		WorldPosition += velocity * dt;
		// It leans into the way it slides, and wobbles more once the tail's gone.
		var upright = new Vector3( velocity.x, velocity.y, 0f ) / Metre * 0.02f + Vector3.Up;
		if ( TailLost ) upright += WorldRotation.Forward.WithZ( 0 ) * 0.22f;
		WorldRotation = Rotation.FromYaw( turning * dt ) * WorldRotation;
		WorldRotation = Rotation.Slerp( WorldRotation, Rotation.LookAt( WorldRotation.Forward - upright.Normal * WorldRotation.Forward.Dot( upright.Normal ), upright ), 1f - MathF.Exp( -2f * dt ) );

		var nose = WorldRotation.Forward * 1.5f * Metre;
		water ??= Scene.GetAllComponents<MapWater>().FirstOrDefault();
		bool wet = water?.LevelAt( WorldPosition ) is { } level && WorldPosition.z < (level + 1.5f) * Metre;
		if ( since < BlowsAfter && !wet && !Hits( WorldPosition + nose, 2f ) && !Hits( WorldPosition - nose, 2f ) && WorldPosition.z > -5f * Metre ) return;
		// The wreck isn't to start inside it.
		foreach ( var solid in GetComponentsInChildren<ModelCollider>() ) solid.Enabled = false;
		PlaneWreck.MakeHelicopter( GameObject, GetComponent<ModelRenderer>().Model, velocity, turning, !TailLost );
		GameObject.Destroy();
	}

	MapWater water;

	bool Hits( Vector3 at, float radius ) => Scene.Trace.Sphere( radius * Metre, at, at + Vector3.Down ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreGameObjectHierarchy( GameObject ).IgnoreDynamic().Run().Hit;

	void Bang( Vector3 at )
	{
		Blast.Make( GameObject, at, 9f * Metre, 130f );
		foreach ( var crowd in Scene.GetAllComponents<MapPeds>() ) crowd.Explosion( at );
	}
}

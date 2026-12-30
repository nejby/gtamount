using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;
using NVector3 = System.Numerics.Vector3;

namespace GTA3;

/// A piece of a car's body that opens, dents or comes off: a door, the bonnet, the boot, a bumper,
/// a wing, the windscreen. The .dff has each twice, whole and damaged (door_lf_hi_ok,
/// door_lf_hi_dam), at a dummy (door_lf_dummy) that's its hinge.
sealed class CarPart
{
	public string Name;

	/// Where it's hinged, in the car's space, metres.
	public NVector3 Hinge;
	public readonly List<DffMesh> Whole = new(), Damaged = new();

	static readonly string[] Names =
	{
		"door_lf", "door_rf", "door_lr", "door_rr", "bonnet", "boot", "bump_front", "bump_rear",
		"wing_lf", "wing_rf", "wing_lr", "wing_rr", "windscreen",
	};

	/// Which part a frame belongs to and whether it's the damaged one; null for the chassis and extras.
	public static string NameOf( string frame, out bool damaged )
	{
		frame = frame.ToLowerInvariant();
		damaged = false;
		int at = frame.IndexOf( "_hi_", StringComparison.Ordinal );
		if ( at < 0 ) return null;
		var name = frame[..at];
		// A couple are spelt bump_front_hi_dama.
		damaged = frame[(at + 4)..].StartsWith( "dam" );
		return Array.IndexOf( Names, name ) >= 0 ? name : null;
	}

	/// The car's parts, from its meshes with the damaged ones, and the frames' places.
	public static List<CarPart> Find( IEnumerable<DffMesh> meshes, Dictionary<string, NVector3> frames )
	{
		var result = new Dictionary<string, CarPart>();
		foreach ( var mesh in meshes )
		{
			if ( NameOf( mesh.FrameName, out var damaged ) is not { } name ) continue;
			if ( !result.TryGetValue( name, out var part ) )
				result[name] = part = new CarPart { Name = name, Hinge = frames.GetValueOrDefault( name + "_dummy" ) };
			(damaged ? part.Damaged : part.Whole).Add( mesh );
		}
		return result.Values.Where( p => p.Whole.Count > 0 ).ToList();
	}
}

/// A car part as a model of its own, about its hinge: body group "state" is 0 whole, 1 damaged.
sealed class CarPartLoader : ResourceLoader<GTA3Mount>
{
	readonly CarModelLoader car;
	readonly string part;

	public CarPartLoader( CarModelLoader car, string part )
	{
		this.car = car;
		this.part = part;
	}

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		var source = Host.CarLayout( car.Car )?.Parts.Find( p => p.Name == part );
		if ( source is null ) return builder.Create();

		var txd = Host.TxdOf( car.Car.Name );
		var paint = Host.CarPaintOf( car.Car.Name );
		builder.AddBone( "root", Vector3.Zero, Rotation.Identity, null );
		Vector3 Place( NVector3 p ) => CarModelLoader.ToSbox( p - source.Hinge );

		foreach ( var (meshes, state) in new[] { (source.Whole, 0), (source.Damaged.Count > 0 ? source.Damaged : source.Whole, 1) } )
			foreach ( var mesh in meshes.SelectMany( m => car.CreateMeshes( Host, m, txd, paint, 0, Place, CarModelLoader.Direction ) ) )
				builder.AddMesh( mesh, "state", state );

		var points = CarModelLoader.HullPoints( source.Whole.SelectMany( m => m.Positions ).Select( Place ).ToList() );
		if ( points.Count >= 4 ) builder.AddCollisionHull( points );
		return builder.Create();
	}
}

/// A car's doors, bonnet, boot and the rest of its panels. The driver's door opens as someone gets in or out, and
/// the bonnet and boot can be opened by hand if the host allows it (gta3_bonnets). Knocks dent whatever they land near, then break its latch (it swings
/// with the car and flaps in the wind), then tear it off. A badly damaged car smokes, then burns, then blows up.
/// The host works out the damage; the others are told how each part is, and dent, swing and drop them themselves.
[Title( "GTA III Car Body" ), Category( "GTA III" ), Icon( "car_repair" )]
public sealed partial class CarBody : Component, Component.IPressable, Component.IDamageable
{
	/// The car's model name (kuruma).
	[Property] public string Car { get; set; }

	/// How easily it's damaged.
	[Property, Range( 0, 3 )] public float DamageScale { get; set; } = 1f;

	/// 1000 when new, as in the game; below 400 it smokes.
	[Sync( SyncFlags.FromHost )] public float Health { get; private set; } = MaxHealth;

	const float MaxHealth = 1000f, SmokeHealth = 400f, BlackSmokeHealth = 200f, FireHealth = 120f;

	/// From the engine catching fire to the bang, seconds: time to get out.
	const float Fuse = 5.5f;

	/// The bang: how far it reaches, inches, and what it does up close.
	const float BlastRadius = 330f, BlastDamage = 160f;

	/// How long the wreck burns and smokes, and when it's cleared away once nobody's looking, seconds.
	const float WreckFire = 14f, WreckSmoke = 30f, WreckLife = 60f;

	/// On fire, about to blow.
	public bool Burning => Alight && !Exploded;
	[Sync( SyncFlags.FromHost )] bool Alight { get; set; }

	/// Blown up: a burnt-out wreck.
	[Sync( SyncFlags.FromHost ), Change( nameof( BlownUp ) )] public bool Exploded { get; private set; }

	/// The fire brigade's been.
	[Sync( SyncFlags.FromHost )] internal bool Doused { get; private set; }
	[Sync( SyncFlags.FromHost )] float BurnsFor { get; set; } = WreckFire;

	/// How each part is: '0', and 1 more if it's dented, 2 if its latch has gone, 4 if it's off.
	[Sync( SyncFlags.FromHost ), Change( nameof( PanelsTold ) )] string Panels { get; set; } = "";


	/// Which parts are being held open, by hand or by whoever's got out: a bit each.
	[Sync( SyncFlags.FromHost ), Change( nameof( OpenedTold ) )] int Opened { get; set; }

	/// Keeps a wreck alight until there's somebody there to put it out.
	internal void KeepBurning( float seconds ) => BurnsFor = MathF.Max( BurnsFor, seconds );

	internal void Douse()
	{
		Doused = true;
		BurnsFor = 0f;
	}

	/// Just before it blows up.
	internal event Action Exploding;

	float blowAt = -1f;
	TimeSince sinceBlast;
	internal float BurntFor => sinceBlast;

	/// There's a fire here, before it's blown up or after.
	internal bool OnFire => Burning || Exploded && !Doused && sinceBlast < BurnsFor;
	CarFire fire;

	/// Knocks slower than this do nothing, inches a second (about 15 km/h).
	const float SafeSpeed = 170f;

	/// How much a part has to take before it's dented, its latch goes, and it comes off.
	const float Dented = 0.3f, Unlatched = 0.9f, TornOff = 1.9f;

	const float DoorAngle = 65f, LidAngle = 62f, OpeningSpeed = 260f;

	enum Hinge { None, Door, Lid }

	sealed class Panel
	{
		/// Opened by hand from outside: a bonnet, a boot, a van's back doors.
		public bool ByHand;
		public string Name;
		public GameObject Object;
		public ModelRenderer Renderer;
		public Vector3 Home, Reach;
		public BBox Bounds;
		public Hinge Kind;
		/// The axis it turns about, so that a positive angle opens it.
		public Vector3 Axis;
		public float Max, Angle, Speed, Hurt, Target, CloseAt = -1f, SinceWideOpen;
		/// The latch is broken: it swings freely.
		public bool Loose;
		/// Being opened, held or shut, rather than swinging.
		public bool Held => !Loose || Target > 0 || CloseAt >= 0;
		public bool Gone;
	}

	readonly List<Panel> panels = new();
	Rigidbody body;
	BaseChair seat;
	VehicleState vehicle;
	bool wasOccupied;
	Vector3 lastVelocity, lastAt, pull;
	TimeSince sinceImpact = 10f;
	CarSmoke smoke;

	protected override void OnStart()
	{
		body = GetComponent<Rigidbody>();
		seat = GetComponent<BaseChair>();
		wasOccupied = seat.IsValid() && seat.IsOccupied;
		FindPanels();
		vehicle = VehicleState.Of( GameObject );
		vehicle?.OnImpact( Impact, true );
		lastAt = WorldPosition;
		if ( Networking.IsHost ) return;
		// Joined, or it came into being, with all this done already.
		if ( Exploded ) Blacken();
		ShowPanels( quiet: true );
		OpenedTold( 0, Opened );
	}

	/// The host's: how the parts are, for the others.
	void TellPanels()
	{
		Span<char> now = stackalloc char[panels.Count];
		for ( int i = 0; i < panels.Count; i++ ) now[i] = (char)('0' + (panels[i].Hurt >= Dented ? 1 : 0) + (panels[i].Loose ? 2 : 0) + (panels[i].Gone ? 4 : 0));
		if ( !now.SequenceEqual( Panels ) ) Panels = new string( now );
	}

	void PanelsTold( string was, string now )
	{
		if ( !Networking.IsHost ) ShowPanels( quiet: false );
	}

	void ShowPanels( bool quiet )
	{
		var told = Panels ?? "";
		for ( int i = 0; i < panels.Count && i < told.Length; i++ )
		{
			var p = panels[i];
			if ( !p.Object.IsValid() ) continue;
			int state = told[i] - '0';
			p.Renderer.SetBodyGroup( "state", state & 1 );
			bool loose = (state & 2) != 0, gone = (state & 4) != 0;
			if ( loose && !p.Loose ) { p.Target = 0; p.CloseAt = -1f; p.Speed = quiet ? 0f : 120f; }
			p.Loose = loose;
			if ( gone && !p.Gone )
			{
				if ( quiet ) { p.Gone = true; p.Renderer.Enabled = false; }
				else TearOff( p, Exploded ? 2.2f : 1f );
			}
			else if ( !gone && p.Gone ) { p.Gone = false; p.Renderer.Enabled = true; }
		}
	}

	void OpenedTold( int was, int now )
	{
		for ( int i = 0; i < panels.Count; i++ )
		{
			var p = panels[i];
			if ( p.Gone || p.Kind == Hinge.None || ((was ^ now) & 1 << i) == 0 ) continue;
			p.Target = (now & 1 << i) != 0 ? p.Max : 0f;
			p.CloseAt = -1f;
		}
	}

	void SetOpened( Panel p, bool open )
	{
		int bit = 1 << panels.IndexOf( p );
		Opened = open ? Opened | bit : Opened & ~bit;
	}

	protected override void OnDestroy()
	{
		vehicle?.OnImpact( Impact, false );
		smoke?.Destroy();
		fire?.Destroy();
	}

	void FindPanels()
	{
		panels.Clear();
		foreach ( var go in GameObject.Children )
		{
			if ( !go.Name.StartsWith( "part_" ) || go.GetComponent<ModelRenderer>( true ) is not { Model: not null } renderer ) continue;
			var panel = new Panel { Name = go.Name["part_".Length..], Object = go, Renderer = renderer, Home = go.LocalPosition, Bounds = renderer.Model.Bounds };
			var reach = panel.Reach = panel.Bounds.Center;
			if ( panel.Name.StartsWith( "door" ) )
			{
				panel.Kind = Hinge.Door;
				panel.Max = DoorAngle;
				// Vans' back doors are hinged at the sides and swing out behind.
				bool behind = panel.ByHand = MathF.Abs( reach.y ) > MathF.Abs( reach.x );
				panel.Axis = Vector3.Up * Opening( Vector3.Up, reach, behind ? Vector3.Backward : Vector3.Left * MathF.Sign( panel.Home.y ) );
			}
			else if ( panel.Name is "bonnet" or "boot" )
			{
				// Most are hinged by the windows and lift; some bonnets are hinged at the nose, and vans' and lorries'
				// tailgates hang from the top or fold down.
				panel.Kind = Hinge.Lid;
				panel.ByHand = true;
				panel.Max = LidAngle;
				var outwards = panel.Name == "bonnet" ? Vector3.Forward : Vector3.Backward;
				bool upright = MathF.Abs( reach.z ) > MathF.Abs( reach.x );
				panel.Axis = Vector3.Left * Opening( Vector3.Left, reach, upright ? outwards : Vector3.Up );
			}
			panels.Add( panel );
		}
	}

	/// Which way round to turn about an axis for what's at <paramref name="reach"/> to go towards <paramref name="direction"/>.
	static float Opening( Vector3 axis, Vector3 reach, Vector3 direction ) => axis.Cross( reach ).Dot( direction ) < 0 ? -1f : 1f;

	protected override void OnFixedUpdate()
	{
		// What loose things in the car feel: its acceleration the other way round, and gravity.
		var velocity = Vector3.Zero;
		if ( !IsProxy ) velocity = body.IsValid() ? body.Velocity : Vector3.Zero;
		else
		{
			// Driven by another computer: how fast is by how far it's come, evened out.
			velocity = (WorldPosition - lastAt) / MathF.Max( Time.Delta, 0.001f );
			velocity = velocity.Length > 5000f ? Vector3.Zero : Vector3.Lerp( lastVelocity, velocity, 0.2f );
			lastAt = WorldPosition;
		}
		ticks++;
		speeds[ticks & 3] = velocity;
		if ( Networking.IsHost ) TakeImpacts();
		var felt = (lastVelocity - velocity) / MathF.Max( Time.Delta, 0.001f );
		lastVelocity = velocity;
		felt = felt.ClampLength( 6000f ) + Scene.PhysicsWorld.Gravity;
		// The wind, pushing back harder the faster it goes.
		felt -= velocity * velocity.Length * 0.0016f;
		pull = WorldRotation.Inverse * felt;

		for ( int i = 0; i < panels.Count; i++ ) Swing( panels[i], Time.Delta );

		if ( !Networking.IsHost ) return;
		Settle();
		if ( !Exploded )
		{
			if ( Health < FireHealth && blowAt < 0f ) blowAt = Time.Now + Fuse;
			Alight = blowAt >= 0f;
			if ( blowAt >= 0f && Time.Now >= blowAt ) Explode();
		}
		else if ( Viewers.DoneWith( Scene, WorldPosition, sinceBlast, WreckLife, 15f ) ) { GameObject.Destroy(); return; }
		TellPanels();
	}

	/// How much a car that's come to rest still trembles on its springs: inches, degrees and inches a second. And how
	/// long it has to have done no more than that, seconds.
	const float RestDistance = 2f, RestAngle = 1f, RestSpeed = 15f, RestAfter = 1f;

	Transform restedAt;
	TimeSince sinceStirred;
	TrafficCar traffic;
	bool? hurtByKnocks;

	/// Puts it to sleep once it lies still. The Sandbox game's vehicle does that itself, but only standing on all four
	/// wheels: a wreck on its side, or leaning on another, was held up by its springs on every tick for as long as it
	/// lay there. Whatever touches it wakes it up.
	void Settle()
	{
		if ( !body.IsValid() || body.PhysicsBody is not { } physics ) return;
		bool asleep = physics.Sleeping;
		// Nobody drives a wreck again, so with nothing to hold up its wheels needn't be worked out either.
		if ( vehicle is not null ) vehicle.Working = !(Exploded && asleep);
		if ( asleep ) { sinceStirred = 0; return; }

		var here = WorldTransform;
		// In the physics gun's grip a car takes no harm from knocks, which is how to tell.
		hurtByKnocks ??= body.EnableImpactDamage;
		if ( !traffic.IsValid() ) traffic = GetComponent<TrafficCar>();
		bool busy = body.EnableImpactDamage != hurtByKnocks || !body.MotionEnabled || traffic is { Taken: false } || seat.IsValid() && seat.IsOccupied;
		if ( busy || (here.Position - restedAt.Position).Length > RestDistance || here.Rotation.Distance( restedAt.Rotation ) > RestAngle )
		{
			restedAt = here;
			sinceStirred = 0;
			return;
		}
		if ( sinceStirred < RestAfter || body.Velocity.Length > RestSpeed ) return;
		// Not in the air.
		var bounds = GetComponent<ModelRenderer>()?.Bounds ?? BBox.FromPositionAndSize( here.Position, 40f );
		var under = bounds.Center.WithZ( bounds.Mins.z - 6f );
		if ( Scene.Trace.Ray( bounds.Center, under ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", "trigger", "water", "debris" ).Run().Hit ) physics.Sleeping = true;
		else sinceStirred = 0;
	}

	/// Blows it up: whoever's in it dies, what's near is hurt, and a black wreck is left.
	public void Explode()
	{
		if ( Exploded || !Networking.IsHost ) return;
		Exploding?.Invoke();
		Exploded = true;
		if ( ruinedBy.IsValid() && Time.Now < ruinedAt + 15f ) MapWanted.Commit( ruinedBy, Crime.BurnCar, GameObject );
		sinceBlast = 0;
		Health = 0f;
		var middle = WorldTransform.PointToWorld( GetComponent<ModelRenderer>()?.Model?.Bounds.Center ?? Vector3.Up * 20f );

		void Kill( PlayerController who )
		{
			var damage = new DamageInfo( 500f, GameObject, GameObject ) { Position = who.WorldPosition, Origin = middle };
			damage.Tags.Add( "explosion" );
			foreach ( var hurt in who.GetComponents<IDamageable>().ToList() ) hurt.OnDamage( damage );
		}
		if ( seat.IsValid() )
		{
			var driver = seat.GetOccupant();
			if ( driver.IsValid() )
			{
				// Another player's own computer has to let them out.
				if ( driver.IsProxy ) seat.AskToLeave( driver );
				else seat.Eject( driver );
				Kill( driver );
			}
			seat.Enabled = false;
		}
		foreach ( var place in PassengerSeat.Of( GameObject ).ToList() )
			if ( place.Occupant is { } rider && rider.IsValid() ) { place.LetOut(); Kill( rider ); }

		Blacken();
		foreach ( var p in panels )
		{
			if ( p.Gone || !p.Object.IsValid() || IsTurret( p ) ) continue;
			p.Renderer.SetBodyGroup( "state", 1 );
			p.Hurt = MathF.Max( p.Hurt, Unlatched );
			bool off = !p.Name.StartsWith( "wing" ) && (p.Kind != Hinge.Door || Random.Shared.Float() < 0.6f);
			if ( off ) TearOff( p, 2.2f );
			else if ( p.Kind != Hinge.None ) p.Loose = true;
		}

		if ( body.IsValid() )
		{
			body.Velocity += Vector3.Up * Random.Shared.Float( 230f, 330f ) + (Vector3.Random * 60f).WithZ( 0 );
			body.AngularVelocity += Vector3.Random * 2.2f;
		}
		Blast.Make( GameObject, middle, BlastRadius, BlastDamage );
		foreach ( var crowd in Scene.GetAllComponents<MapPeds>() ) crowd.Explosion( middle );
	}

	GameObject ruinedBy;
	float ruinedAt;

	/// Done for: it goes up in a moment, and somebody's to blame.
	internal void Ruin( GameObject by )
	{
		if ( Exploded || !Networking.IsHost ) return;
		if ( by.IsValid() ) (ruinedBy, ruinedAt) = (by, Time.Now);
		Health = 0f;
		blowAt = MathF.Min( blowAt < 0f ? float.MaxValue : blowAt, Time.Now + Random.Shared.Float( 0.2f, 0.7f ) );
	}

	/// What of it is nearest to a place.
	internal Vector3 Nearest( Vector3 at ) => GetComponent<ModelRenderer>()?.Bounds.ClosestPoint( at ) ?? WorldPosition;

	/// Burnt black, every part of it.
	void Blacken()
	{
		var burnt = new Color( 0.07f, 0.065f, 0.06f );
		if ( GetComponent<ModelRenderer>() is { } shell ) shell.Tint = burnt;
		foreach ( var p in panels ) if ( p.Object.IsValid() ) p.Renderer.Tint = burnt;
	}

	void BlownUp( bool was, bool now )
	{
		if ( Networking.IsHost ) return;
		sinceBlast = 0;
		if ( seat.IsValid() ) seat.Enabled = !now;
		if ( now ) { Blacken(); return; }
		if ( GetComponent<ModelRenderer>() is { } shell ) shell.Tint = Color.White;
		foreach ( var p in panels ) if ( p.Object.IsValid() ) p.Renderer.Tint = Color.White;
	}

	void Swing( Panel p, float dt )
	{
		if ( p.Gone || p.Kind == Hinge.None ) return;
		if ( p.CloseAt >= 0 && Time.Now >= p.CloseAt )
		{
			p.Target = 0;
			p.CloseAt = -1f;
			if ( Networking.IsHost ) SetOpened( p, false );
		}

		if ( p.Held )
		{
			if ( p.Angle == p.Target ) return;
			p.Angle = p.Angle.Approach( p.Target, OpeningSpeed * dt );
			p.Speed = 0;
			return;
		}

		var reach = Rotation.FromAxis( p.Axis, p.Angle ) * p.Reach;
		var way = p.Axis.Cross( reach );
		float length = MathF.Max( 8f, reach.Length );
		p.Speed += pull.Dot( way ) / (length * length) * 57.3f * dt;
		p.Speed *= MathF.Exp( -1.6f * dt );
		p.Speed = Math.Clamp( p.Speed, -500f, 500f );
		float before = p.Speed;
		p.Angle += p.Speed * dt;
		if ( p.Angle <= 0f )
		{
			p.Angle = 0f;
			if ( before < -90f ) Sfx.Play( Sfx.Take( "col_car_panel", 6 ), p.Object.WorldPosition, Math.Clamp( -before / 900f, 0.08f, 0.35f ), 1f, 25f );
			p.Speed = before < -40f ? -before * 0.3f : 0f;
		}
		else if ( p.Angle >= p.Max )
		{
			p.Angle = p.Max;
			p.Speed = before > 40f ? -before * 0.3f : 0f;
		}

		// A bonnet held up by the wind doesn't last.
		p.SinceWideOpen = p.Angle > p.Max * 0.85f && lastVelocity.Length > 750f ? p.SinceWideOpen + dt : 0f;
		if ( p.SinceWideOpen > 1.2f && Networking.IsHost ) TearOff( p );
	}

	protected override void OnUpdate()
	{
		bool occupied = seat.IsValid() && seat.IsOccupied;
		if ( occupied != wasOccupied )
		{
			wasOccupied = occupied;
			if ( panels.Find( p => p.Name == "door_lf" ) is { Gone: false } door )
			{
				door.Target = door.Max;
				door.CloseAt = Time.Now + 0.4f;
			}
		}

		foreach ( var p in panels )
			if ( !p.Gone && p.Kind != Hinge.None && p.Object.IsValid() )
				p.Object.LocalRotation = Rotation.FromAxis( p.Axis, p.Angle );

		if ( Health < SmokeHealth && (smoke is null || fire is null && Burning) )
		{
			var bonnet = panels.Find( p => p.Name == "bonnet" );
			var nose = bonnet is not null ? bonnet.Home + bonnet.Reach : GetComponent<ModelRenderer>()?.Model is { } model ? model.Bounds.Center.WithX( model.Bounds.Maxs.x * 0.75f ) : Vector3.Up * 20f;
			smoke ??= new CarSmoke( GameObject, nose );
			if ( Burning ) fire = new CarFire( GameObject, nose );
		}
		smoke?.Update( Health < SmokeHealth && (!Exploded || sinceBlast < MathF.Max( WreckSmoke, BurnsFor + 8f ) && !Doused), Health < BlackSmokeHealth );
		fire?.Update( Exploded ? 1.6f * Math.Clamp( (BurnsFor - sinceBlast) / 4f, 0f, 1f ) : Burning ? 1f : 0f );
	}

	// Damage

	readonly List<(float Speed, Vector3 At, int Tick)> impacts = new();
	readonly Vector3[] speeds = new Vector3[4];
	int ticks;

	void Impact( float speed, Vector3 at ) => impacts.Add( (speed, WorldTransform.PointToLocal( at ), ticks) );

	/// The knocks of two ticks ago, by how much they really changed the car's speed: catching the edge of
	/// a piece of road at full tilt is told as a hit at that speed, though the car hardly feels it. The wait is
	/// because a hit on the tyres is told before the car has slowed.
	void TakeImpacts()
	{
		if ( impacts.Count == 0 || !impacts.Any( i => ticks - i.Tick >= 2 ) ) return;
		Vector3 before = speeds[(ticks - 2) & 3], earlier = speeds[(ticks - 3) & 3], after = speeds[(ticks - 1) & 3], now = speeds[ticks & 3];
		float jolt = MathF.Max( MathF.Max( (now - before).Length, (after - before).Length ), MathF.Max( (now - earlier).Length, (after - earlier).Length ) );
		var sounds = GetComponent<CarSounds>();
		foreach ( var (told, local, _) in impacts.Where( i => ticks - i.Tick >= 2 ).OrderByDescending( i => i.Speed ) )
		{
			var at = WorldTransform.PointToWorld( local );
			float speed = MathF.Min( told, jolt * 1.6f );
			sounds?.Knocked( speed, at );
			// One crash makes several contacts: later ones count for less.
			float weight = sinceImpact < 0.1f ? 0.35f : 1f;
			if ( speed > SafeSpeed ) sinceImpact = 0;
			Hurt( speed, at, weight );
		}
		impacts.RemoveAll( i => ticks - i.Tick >= 2 );
	}

	/// A blow at a speed (inches a second), at a place in the world.
	public void Hurt( float speed, Vector3 at, float weight = 1f )
	{
		float force = (speed - SafeSpeed) / 400f * DamageScale * weight;
		if ( force <= 0f ) return;
		// Contacts after the first belong to the same crash, and one crash isn't the end of a car.
		if ( weight >= 1f ) Health = MathF.Max( 0f, Health - MathF.Min( force * 160f, 420f ) );

		var local = WorldTransform.PointToLocal( at );
		float range = 12f + 22f * MathF.Min( force, 2f );
		foreach ( var p in panels )
		{
			if ( p.Gone || !p.Object.IsValid() ) continue;
			var bounds = new BBox( p.Bounds.Mins + p.Home, p.Bounds.Maxs + p.Home );
			float distance = bounds.ClosestPoint( local ).Distance( local );
			if ( distance > range ) continue;
			Damage( p, force * (1f - distance / range * 0.7f) * Toughness( p.Name ) );
		}
	}

	/// The tank's gun turret, which goes by the windscreen's name, and stays on whatever happens.
	bool IsTurret( Panel p ) => p.Name == TankGun.Turret && Car == "rhino";

	/// Bumpers go first and wings hold; the glass cracks from a middling knock.
	static float Toughness( string part ) => part.StartsWith( "bump" ) ? 1.15f : part.StartsWith( "wing" ) ? 0.8f : part == "windscreen" ? 0.7f : 0.9f;

	void Damage( Panel p, float amount )
	{
		if ( amount < 0.08f || IsTurret( p ) ) return;
		float before = p.Hurt;
		p.Hurt += amount;
		if ( before < Dented && p.Hurt >= Dented )
		{
			p.Renderer.SetBodyGroup( "state", 1 );
			if ( p.Name == "windscreen" ) Sfx.Play( "glass_crack", p.Object.WorldPosition, 0.6f, 1f, 40f );
		}
		if ( p.Kind != Hinge.None && p.Hurt >= Unlatched && !p.Loose )
		{
			p.Loose = true;
			p.Target = 0;
			p.CloseAt = -1f;
			p.Speed = 60f + 120f * MathF.Min( amount, 1.5f );
		}
		// The wings are part of the frame.
		if ( p.Hurt >= TornOff && !p.Name.StartsWith( "wing" ) ) TearOff( p );
	}

	void TearOff( Panel p, float force = 1f )
	{
		if ( p.Gone || !p.Object.IsValid() ) return;
		p.Gone = true;
		p.Renderer.Enabled = false;
		if ( p.Name == "windscreen" ) { Sfx.Play( "glass_smash", p.Object.WorldPosition, 0.7f, 1f, 50f ); return; }
		if ( !CarPiece.Room ) return;

		var piece = new GameObject( true, $"{Car} {p.Name}" );
		piece.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		// Off the car's own shape before it's solid.
		var out_ = WorldRotation * (p.Home + p.Reach).WithZ( 0 ).Normal;
		piece.WorldTransform = p.Object.WorldTransform.Add( out_ * 8f + Vector3.Up * 4f, true );
		var renderer = piece.AddComponent<ModelRenderer>();
		renderer.Model = p.Renderer.Model;
		renderer.SetBodyGroup( "state", 1 );
		renderer.Tint = p.Renderer.Tint;
		CarPaintJob.Copy( p.Renderer, renderer );
		piece.Tags.Add( "debris" );
		piece.AddComponent<ModelCollider>().Model = p.Renderer.Model;
		var rigid = piece.AddComponent<Rigidbody>();
		rigid.MassOverride = 18f;
		var velocity = !IsProxy && body.IsValid() ? body.GetVelocityAtPoint( piece.WorldPosition ) : lastVelocity;
		rigid.Velocity = velocity * 0.7f + (out_ * 90f + Vector3.Up * 110f) * force;
		rigid.AngularVelocity = Vector3.Random * 5f * force;
		piece.AddComponent<CarPiece>();
	}

	/// As good as new.
	public void Repair()
	{
		Health = MaxHealth;
		blowAt = -1f;
		Exploded = Doused = Alight = false;
		BurnsFor = WreckFire;
		Opened = 0;
		if ( seat.IsValid() ) seat.Enabled = true;
		if ( GetComponent<ModelRenderer>() is { } shell ) shell.Tint = Color.White;
		foreach ( var p in panels )
		{
			p.Hurt = p.Angle = p.Speed = p.Target = 0;
			p.CloseAt = -1f;
			p.Loose = p.Gone = false;
			if ( !p.Object.IsValid() ) continue;
			p.Renderer.Enabled = true;
			p.Renderer.Tint = Color.White;
			p.Renderer.SetBodyGroup( "state", 0 );
			p.Object.LocalRotation = Rotation.Identity;
		}
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		// Crashes are counted by Impact; the engine reports the same ones here as well.
		if ( !Networking.IsHost ) return;
		if ( damage.Tags?.Has( "impact" ) == true ) return;
		if ( Culprit.Of( damage.Attacker ) is { } by && Culprit.IsPlayer( by ) && !(seat.IsValid() && seat.GetOccupant() is { } inside && inside.GameObject == by) ) (ruinedBy, ruinedAt) = (by, Time.Now);
		bool explosion = damage.Tags?.Has( "explosion" ) == true;
		if ( explosion )
		{
			foreach ( var crowd in Scene.GetAllComponents<MapPeds>() ) crowd.Explosion( damage.Origin );
			if ( Exploded ) return;
			Hurt( SafeSpeed + damage.Damage * 9f, damage.Position );
			Health = MathF.Max( 0f, Health - damage.Damage * 6f * DamageScale );
			// A blast that finishes it sets it off, a moment later.
			if ( Health <= 0f ) blowAt = MathF.Min( blowAt < 0f ? float.MaxValue : blowAt, Time.Now + Random.Shared.Float( 0.2f, 0.7f ) );
			return;
		}
		// Armour's no help against fire.
		Health = MathF.Max( 0f, Health - damage.Damage * 1.5f * (damage.Tags?.Has( "burn" ) == true ? 1f : DamageScale) );
		var local = WorldTransform.PointToLocal( damage.Position );
		var nearest = panels.Where( p => !p.Gone ).Select( p => (p, d: new BBox( p.Bounds.Mins + p.Home, p.Bounds.Maxs + p.Home ).ClosestPoint( local ).Distance( local )) ).OrderBy( x => x.d ).FirstOrDefault();
		if ( nearest.p is not null && nearest.d < 8f ) Damage( nearest.p, MathF.Max( 0.09f, damage.Damage * 0.006f ) );
	}

	/// The original has nothing like it, so it's off unless the host wants it.
	[ConVar( "gta3_bonnets", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: bonnets, boots and vans' back doors can be opened by hand, for everyone; the host's to set. Not in the original" )]
	public static bool LidsOn { get; set; } = false;

	/// Whether a part can be opened by hand; one that's open already can always be shut.
	static bool Openable( Panel p ) => p.ByHand && !p.Gone && (LidsOn || p.Target > 0);

	// Opening the bonnet, the boot and a van's back doors by hand. This comes before the seat on the car, which takes every other press.

	Panel LookedAt( IPressable.Event e )
	{
		if ( e.Ray is not { } ray || !e.Source.IsValid() || e.Source.GameObject.Root == GameObject.Root || PassengerSeat.CarOf( e.Source.GameObject ) == this ) return null;
		Panel best = null;
		float nearest = 130f;
		foreach ( var p in panels )
		{
			if ( !Openable( p ) || !p.Object.IsValid() ) continue;
			var world = p.Object.WorldTransform;
			var from = world.PointToLocal( ray.Position );
			var along = world.PointToLocal( ray.Position + ray.Forward ) - from;
			if ( Enters( p.Bounds.Grow( 2f ), from, along ) is { } distance && distance < nearest ) { nearest = distance; best = p; }
		}
		if ( best is null ) return null;

		// Not through a door or a seat's window: someone looking there wants to get in.
		var eye = WorldTransform.PointToLocal( ray.Position );
		var look = WorldTransform.PointToLocal( ray.Position + ray.Forward ) - eye;
		foreach ( var p in panels )
			if ( p.Kind == Hinge.Door && !p.ByHand && Enters( new BBox( p.Bounds.Mins + p.Home, p.Bounds.Maxs + p.Home ), eye, look ) is { } door && door < nearest ) return null;
		return best;
	}

	static float? Enters( BBox box, Vector3 from, Vector3 along )
	{
		float near = 0f, far = float.MaxValue;
		for ( int i = 0; i < 3; i++ )
		{
			if ( MathF.Abs( along[i] ) < 1e-6f )
			{
				if ( from[i] < box.Mins[i] || from[i] > box.Maxs[i] ) return null;
				continue;
			}
			float a = (box.Mins[i] - from[i]) / along[i], b = (box.Maxs[i] - from[i]) / along[i];
			near = MathF.Max( near, MathF.Min( a, b ) );
			far = MathF.Min( far, MathF.Max( a, b ) );
		}
		return near <= far ? near : null;
	}

	// The player only ever asks the first pressable on an object, and that's this one: everything that isn't about
	// a lid is passed on to the seat, or nobody could get in.
	IPressable Seat( IPressable.Event e )
	{
		// In it already: that key's to get out.
		if ( e.Source.IsValid() && PassengerSeat.CarOf( e.Source.GameObject ) == this ) return null;
		foreach ( var other in GetComponents<IPressable>() )
			if ( !ReferenceEquals( other, this ) && other.CanPress( e ) ) return other;
		return null;
	}

	bool IPressable.CanPress( IPressable.Event e ) => LookedAt( e ) is not null || RideFor( e ) > 0 || Seat( e ) is not null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => LookedAt( e ) is { } p
		? new IPressable.Tooltip( $"{(p.Target > 0 ? "Close" : "Open")} {(p.Kind == Hinge.Door ? "door" : p.Name)}", "directions_car", "" )
		: RideFor( e ) > 0 ? new IPressable.Tooltip( "Ride along", "airline_seat_recline_normal", "" )
		: Seat( e ) is null ? null
		: new IPressable.Tooltip( "Drive", "directions_car", FreePlace( e.Ray?.Position ?? WorldPosition ) > 0 ? $"Hold {Input.GetButtonOrigin( "Walk" )} to ride along" : "" );

	bool IPressable.Press( IPressable.Event e )
	{
		if ( LookedAt( e ) is not { } p )
		{
			if ( RideFor( e ) is > 0 and var place ) { AskToRide( place ); return true; }
			return Seat( e )?.Press( e ) ?? false;
		}
		Toggle( panels.IndexOf( p ) );
		return true;
	}

	/// Opens or shuts a part by hand.
	[Rpc.Host]
	void Toggle( int part )
	{
		if ( part < 0 || part >= panels.Count || panels[part] is not { } p || !Openable( p ) ) return;
		bool open = p.Target <= 0;
		// Shut by hand, a broken latch holds until the next knock.
		if ( !open ) p.Loose = false;
		SetOpened( p, open );
		p.Target = open ? p.Max : 0;
		p.CloseAt = -1f;
		Everyone.Hear( open ? "new_car_door_open" : "new_car_door_close", p.Object.WorldPosition, 0.5f, 1f, 30f );
	}

	/// Opens or shuts a part by name (boot, bonnet, door_lf); false if the car hasn't got it any more.
	public bool Open( string part, bool open = true )
	{
		if ( panels.Find( p => p.Name == part ) is not { Gone: false } p || p.Kind == Hinge.None ) return false;
		SetOpened( p, open );
		p.Target = open ? p.Max : 0;
		p.CloseAt = -1f;
		return true;
	}

	/// How each part is, for testing: "bonnet hurt 1.2 loose 34°".
	public string Describe() => $"health {Health:0}{(Exploded ? " exploded" : Burning ? $" burning {blowAt - Time.Now:0.0}s" : "")}: " + string.Join( ", ", panels.Select( p => $"{p.Name} {p.Hurt:0.0}{(p.Gone ? " gone" : p.Loose ? " loose" : "")}{(p.Angle > 0 ? $" {p.Angle:0}°" : "")}" ) );
}

/// A part that's come off a car: gone after a while.
[Hide]
public sealed class CarPiece : Component
{
	/// The game's rule, with room for twice as many: they lie there for twenty seconds, for less when there are a lot of
	/// them about, and past the most there can be, what comes off is simply gone.
	const int Many = 20, TooMany = 40, Most = 60;

	static int about;
	internal static bool Room => about < Most;

	float life = 20f;
	TimeSince born = 0;

	protected override void OnEnabled()
	{
		about++;
		life = about > TooMany ? 4f : about > Many ? 10f : 20f;
	}

	protected override void OnDisabled() => about--;

	protected override void OnUpdate()
	{
		if ( born > life ) GameObject.Destroy();
		else if ( born > life - 1f ) WorldScale = MathF.Max( 0.01f, life - born );
	}
}

/// Smoke from a damaged car's engine: puffs of the game's own smoke texture that rise, grow and fade.
sealed class CarSmoke
{
	const int Count = 14;
	const float Life = 1.5f;

	readonly GameObject car, root;
	readonly Vector3 at;
	readonly SpriteRenderer[] puffs = new SpriteRenderer[Count];
	readonly float[] born = new float[Count];
	readonly Vector3[] velocity = new Vector3[Count];
	readonly float scale;
	int next;
	float nextAt;

	/// <param name="scale">How many times bigger than a car's.</param>
	public CarSmoke( GameObject car, Vector3 at, float scale = 1f )
	{
		this.scale = scale;
		this.car = car;
		this.at = at;
		root = new GameObject( true, "Car smoke" );
		root.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		var texture = Texture.Load( "mount://gta3/models/txd/particle.txd/cloudmasked.vtex" );
		var sprite = texture is not null && texture.IsValid ? Sprite.FromTexture( texture ) : null;
		for ( int i = 0; i < Count; i++ )
		{
			var r = puffs[i] = new GameObject( root, false, "puff" ).Components.Create<SpriteRenderer>();
			if ( sprite is not null ) r.Sprite = sprite;
			r.Billboard = SpriteRenderer.BillboardMode.Always;
			r.Lighting = false;
			r.Shadows = false;
			r.DepthFeather = 12f;
			born[i] = -10f;
		}
	}

	public void Destroy() => root?.Destroy();

	public void Update( bool on, bool black )
	{
		if ( !root.IsValid() ) return;
		if ( on && Time.Now >= nextAt )
		{
			nextAt = Time.Now + Life / Count;
			int i = next++ % Count;
			born[i] = Time.Now;
			velocity[i] = (Vector3.Up * Random.Shared.Float( 45f, 75f ) + Vector3.Random * 12f) * scale;
			puffs[i].WorldPosition = car.WorldTransform.PointToWorld( at ) + Vector3.Random * 6f * scale;
			puffs[i].GameObject.Enabled = true;
		}

		for ( int i = 0; i < Count; i++ )
		{
			var puff = puffs[i];
			float age = (Time.Now - born[i]) / Life;
			if ( age >= 1f ) { if ( puff.GameObject.Enabled ) puff.GameObject.Enabled = false; continue; }
			puff.WorldPosition += velocity[i] * Time.Delta;
			float size = (22f + 62f * age) * scale;
			puff.Size = new Vector2( size, size );
			float shade = black ? 0.05f : 0.55f;
			puff.Color = new Color( shade, shade, shade, (black ? 0.9f : 0.5f) * (1f - age) );
		}
	}
}

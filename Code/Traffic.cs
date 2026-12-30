using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;

namespace GTA3;

/// Something a driver has to look out for: a car, a person, anything heavy and loose.
struct RoadUser
{
	public Vector3 At, Forward, Velocity;
	public float HalfLength, HalfWidth;
	public GameObject Object;
	public TrafficCar Car;
	public Ped Ped;
}

/// A car's way over a junction: which one, from and to where, and where it's clear of it (inches).
sealed record Crossing( int Node, int From, int To, bool Straight, Vector3 Line, Vector3 In, Vector3 Exit, Vector3 Out );

/// The traffic around the players: real drivable cars, made on the game's roads out of sight, by the zone's
/// mix of cars and the time of day, and gone again once far behind. Get in one and it's yours. The host's, for
/// everyone.
[Title( "GTA III Traffic" ), Category( "GTA III" ), Icon( "traffic" )]
public sealed partial class MapTraffic : Component
{
	const float Metre = DffModelLoader.Scale;

	/// The most cars about in an ordinary part of town. 0 for empty roads.
	[ConVar( "gta3_traffic", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: cars driving about, for everyone; the host's to set" )]
	public static bool TrafficOn { get; set; } = true;

	[ConVar( "gta3_traffic_max", Help = "How many cars drive the roads around you (0 for none)" )]
	public static int MaxCars { get; set; } = 14;

	/// How far off they appear and disappear, metres.
	[Property] public float SpawnNear { get; set; } = 60f;
	[Property] public float SpawnFar { get; set; } = 130f;
	[Property] public float RemoveDistance { get; set; } = 165f;

	RoadData roads;
	PedData people;
	readonly List<TrafficCar> cars = new();
	readonly Dictionary<Guid, (float When, List<int> Nodes)> nearby = new();
	internal readonly List<RoadUser> Users = new();
	readonly List<(TrafficCar Car, Crossing Way, float Until, bool On)> claims = new();
	TimeSince sinceSpawn;
	bool making, tried;
	int turn, whose;

	/// The most cars about in all, however many are playing.
	const int MostCars = 60;

	internal RoadData Roads => roads;
	internal PedData People => people;
	public IReadOnlyList<TrafficCar> Cars => cars;

	/// The roads, once this is the host's computer: from the start, or when the one before it has gone.
	bool Ready()
	{
		if ( tried ) return roads is not null;
		tried = true;
		if ( GTA3Mount.Current is not { } host ) return false;
		// The last host's cars have nobody at the wheel any more.
		foreach ( var car in Scene.GetAllComponents<TrafficCar>().ToArray() ) if ( !car.Occupied ) car.GameObject.Destroy();
		try
		{
			roads = host.Roads;
			people = host.Peds;
		}
		catch ( Exception e ) { Log.Warning( $"GTA III traffic: {e.Message}" ); }
		if ( people is null || roads is { Nodes.Count: 0 } or { Models.Count: 0 } ) roads = null;
		return roads is not null;
	}

	protected override void OnDisabled() => Clear();

	/// Sends all the traffic away.
	public void Clear()
	{
		foreach ( var car in cars ) if ( car.IsValid() && !car.Taken ) car.GameObject.Destroy();
		cars.Clear();
	}

	static bool Day => MapLights.Now is >= 7f and < 20f;

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !Ready() ) return;
		if ( !TrafficOn ) { if ( cars.Count > 0 ) Clear(); return; }
		var viewers = Viewers.Of( Scene );
		if ( viewers.Count == 0 ) return;

		for ( int i = cars.Count - 1; i >= 0; i-- )
		{
			var car = cars[i];
			if ( !car.IsValid() ) { cars.RemoveAt( i ); continue; }
			// Somebody's now, or a wreck: no longer traffic. A stolen one is cleared away once it's left far behind.
			if ( car.Taken && (car.Occupied || PassengerSeat.Any( car.GameObject )) ) continue;
			float distance = Viewers.Distance( Scene, car.WorldPosition ) / Metre;
			bool seen = Viewers.Facing( Scene, car.WorldPosition, 90f * Metre );
			// Those sent for come from further off than the rest.
			if ( distance > (car.Mission is null ? RemoveDistance : RemoveDistance + 100f) || car.Hopeless && !seen && distance > 30f && !PassengerSeat.Any( car.GameObject ) || car.WorldPosition.z < -80f * Metre )
			{
				car.GameObject.Destroy();
				cars.RemoveAt( i );
			}
		}

		UpdateCallouts();
		UpdateRoadblocks();
		int driving = cars.Count( c => !c.Taken );
		// Each player in turn: whether there's enough about where they are.
		var viewer = viewers[whose++ % viewers.Count];
		if ( driving < MostCars && !making && sinceSpawn > (viewer.Age < 8f ? 0.1f : 0.5f) / viewers.Count && Around( viewer ) < Wanted( viewer ) )
		{
			sinceSpawn = 0;
			_ = Spawn( viewer );
		}
		if ( turn % 10 == 0 )
		{
			var full = viewers.Where( v => Around( v ) > Wanted( v ) + 4 ).ToList();
			// One too many, for everybody who's near it.
			if ( full.Count > 0 && cars.FindIndex( c => !c.Taken && c.Mission is null && !PassengerSeat.Any( c.GameObject ) && !Viewers.Facing( Scene, c.WorldPosition ) && viewers.All( v => full.Contains( v ) || !Near( v, c ) ) ) is >= 0 and var extra )
			{
				cars[extra].GameObject.Destroy();
				cars.RemoveAt( extra );
			}
		}
		turn++;
		if ( cars.Count == 0 ) return;

		if ( turn % 3 == 0 ) FindUsers();
		if ( turn % 10 == 0 ) foreach ( var car in cars ) if ( car.IsValid() && car.Wailing ) MakeWay( car );
		for ( int i = 0; i < cars.Count; i++ ) cars[i].Tick( Time.Delta, (turn + i) % 5 == 0 );
	}

	/// Drivers ahead of a siren, going the same way, pull over; those coming towards its road wait.
	void MakeWay( TrafficCar siren )
	{
		var velocity = siren.GetComponent<Rigidbody>().Velocity.WithZ( 0 );
		float speed = velocity.Length / Metre;
		if ( speed < 2f ) return;
		var forward = velocity.Normal;
		foreach ( var car in cars )
		{
			if ( !car.IsValid() || car == siren || car.Taken || car.Mission is not null ) continue;
			var to = car.WorldPosition - siren.WorldPosition;
			if ( MathF.Abs( to.z ) > 5f * Metre || to.Length > (20f + speed * 1.2f) * Metre || to.Normal.Dot( forward ) < 0f ) continue;
			bool ahead = to.Normal.Dot( forward ) > 0.8f && car.WorldRotation.Forward.Dot( forward ) > 0.7f;
			if ( ahead ) car.PullOver( to.Dot( forward.Cross( Vector3.Up ) ) < -1.5f * Metre ? -1f : 1f );
			else if ( car.WorldRotation.Forward.Dot( to ) < 0f && car.WorldRotation.Forward.Dot( forward ) > -0.7f ) car.PullOver( 0f );
		}
	}

	bool Near( Viewer viewer, TrafficCar car ) => (car.WorldPosition - viewer.Eye).Length < RemoveDistance * Metre;

	int Around( Viewer viewer )
	{
		int count = 0;
		foreach ( var car in cars ) if ( car.IsValid() && !car.Taken && Near( viewer, car ) ) count++;
		return count;
	}

	int Wanted( Viewer viewer )
	{
		int wanted = Math.Min( MaxCars, MostCars );
		if ( wanted > 0 && people.ZoneAt( viewer.Eye / Metre ) is { } zone ) wanted = Math.Max( 1, (int)(wanted * Math.Clamp( zone.CarDensity[Day ? 1 : 0] / 10f, 0.6f, 1.5f )) );
		return wanted;
	}

	/// Whether a car can't come into being there: too close to somebody, or they'd see it.
	bool Watched( Vector3 place, float near, float far )
	{
		foreach ( var viewer in Viewers.Of( Scene ) )
		{
			float distance = (place - viewer.Eye).Length / Metre;
			bool early = viewer.Age < 5f;
			if ( distance < near * (early ? 0.4f : 1f) ) return true;
			if ( !early && distance < far && viewer.Facing( place ) && Seen( viewer.Eye, place + Vector3.Up * 50f ) ) return true;
		}
		return false;
	}

	/// Whether two ways over the same junction get in each other's way.
	static bool Cross( Crossing a, Crossing b )
	{
		if ( a.From != b.From ) return !(a.Straight && b.Straight && a.From == b.To);
		// Side by side from the same road: all right unless they'd swap sides or end up in the same lane.
		float Right( Crossing way, Vector3 place ) => (place - way.Line).WithZ( 0 ).Dot( way.In.WithZ( 0 ).Normal.Cross( Vector3.Up ) );
		float beside = Right( a, b.Line );
		if ( MathF.Abs( beside ) < 2.5f * Metre ) return false;
		if ( a.To == b.To )
		{
			float after = (b.Exit - a.Exit).WithZ( 0 ).Dot( a.Out.WithZ( 0 ).Normal.Cross( Vector3.Up ) );
			return MathF.Abs( after ) < 2.5f * Metre || after > 0f != beside > 0f;
		}
		static float Leftwards( Crossing way )
		{
			var (i, o) = (way.In.WithZ( 0 ).Normal, way.Out.WithZ( 0 ).Normal);
			return MathF.Atan2( i.x * o.y - i.y * o.x, i.Dot( o ) );
		}
		return beside > 0f ? Leftwards( b ) > Leftwards( a ) : Leftwards( a ) > Leftwards( b );
	}

	/// A driver about to cross junctions asks for them all; yes if nobody's on them, or about to be, whose way
	/// crosses theirs. Asked again until they're over the line, then theirs until they're off.
	internal bool Claim( TrafficCar car, List<Crossing> ways )
	{
		claims.RemoveAll( c => !c.Car.IsValid() || c.Car.Taken || Time.Now > c.Until || c.On && c.Car.IsPast( c.Way.Exit, c.Way.Out, -1f ) );
		foreach ( var way in ways )
			foreach ( var (other, its, _, _) in claims )
				if ( other != car && its.Node == way.Node && Cross( way, its ) ) return false;
		foreach ( var way in ways )
		{
			claims.RemoveAll( c => c.Car == car && c.Way.Node == way.Node );
			claims.Add( (car, way, Time.Now + 0.7f, false) );
		}
		return true;
	}

	/// Whether cars are standing where this one would come out of a junction, with no room for it behind them.
	internal bool IsFull( TrafficCar car, Crossing way, float halfLength )
	{
		var forward = way.Out.WithZ( 0 ).Normal;
		float room = halfLength * 2f + 1.5f * Metre;
		foreach ( var user in Users )
		{
			if ( !user.Object.IsValid() || user.Ped is not null || user.Object == car.GameObject || user.HalfLength < 40f ) continue;
			if ( user.Velocity.Dot( forward ) > 2.5f * Metre || MathF.Abs( user.At.z - way.Exit.z ) > 140f ) continue;
			var to = (user.At - way.Exit).WithZ( 0 );
			float ahead = to.Dot( forward );
			if ( ahead > -user.HalfLength && ahead - user.HalfLength < room && (to - forward * ahead).Length < user.HalfWidth + 1.2f * Metre ) return true;
		}
		return false;
	}

	/// It's over the line: the junction is its own until it's off again, or gets stuck there.
	internal void Enter( TrafficCar car )
	{
		for ( int i = 0; i < claims.Count; i++ )
			if ( claims[i].Car == car && !claims[i].On && car.IsPast( claims[i].Way.Line + claims[i].Way.In.WithZ( 0 ).Normal * TrafficCar.OverLine * Metre, claims[i].Way.In, 1f ) ) claims[i] = (car, claims[i].Way, Time.Now + 30f, true);
	}

	/// Everything on or near the roads that a driver should see.
	void FindUsers()
	{
		Users.Clear();
		float reach = (RemoveDistance + 20f) * Metre;
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
		{
			if ( !body.IsValid() || !body.Active || body.Tags.Has( "debris" ) || body.Tags.Has( "player" ) || Viewers.Distance( Scene, body.WorldPosition ) > reach ) continue;
			var car = body.GetComponent<TrafficCar>();
			if ( car is null && (body.PhysicsBody?.Mass ?? 0f) < 60f ) continue;
			if ( body.GetComponent<ModelRenderer>()?.Model is not { } model ) continue;
			var box = model.Bounds;
			Users.Add( new RoadUser { At = body.WorldTransform.PointToWorld( box.Center ), Forward = body.WorldRotation.Forward, Velocity = body.Velocity, HalfLength = box.Size.x * 0.5f, HalfWidth = box.Size.y * 0.5f, Object = body.GameObject, Car = car } );
		}
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			if ( player.GameObject.Root == player.GameObject || player.GameObject.Parent == Scene )
				Users.Add( new RoadUser { At = player.WorldPosition + Vector3.Up * 36f, Forward = Vector3.Forward, Velocity = player.Velocity, HalfLength = 14f, HalfWidth = 14f, Object = player.GameObject } );
		foreach ( var crowd in Scene.GetAllComponents<MapPeds>() )
			foreach ( var ped in crowd.People )
				if ( ped.IsValid() && !ped.Finished ) Users.Add( new RoadUser { At = ped.WorldPosition + Vector3.Up * 36f, Forward = Vector3.Forward, HalfLength = 12f, HalfWidth = ped.Loose ? 62f : 12f, Object = ped.GameObject, Ped = ped } );
	}

	async Task Spawn( Viewer viewer )
	{
		making = true;
		try
		{
			var here = viewer.Eye / Metre;
			if ( !nearby.TryGetValue( viewer.Id, out var known ) || Time.Now - known.When > 1f )
			{
				known = (Time.Now, known.Nodes ?? new List<int>());
				known.Nodes.Clear();
				for ( int i = 0; i < roads.Nodes.Count; i++ )
					if ( roads.Links[i].Count > 0 && roads.Nodes[i].DistanceSquared( here ) < SpawnFar * SpawnFar ) known.Nodes.Add( i );
				nearby[viewer.Id] = known;
			}
			if ( known.Nodes.Count == 0 ) return;

			for ( int attempt = 0; attempt < 16; attempt++ )
			{
				int from = Random.Shared.FromList( known.Nodes );
				var ways = roads.Links[from].Where( l => l.Lanes > 0 ).ToList();
				if ( ways.Count == 0 ) continue;
				var way = Random.Shared.FromList( ways );
				int lane = Random.Shared.Next( way.Lanes );
				float along = Random.Shared.Float( 0.1f, 0.8f );
				var direction = (roads.Nodes[way.To] - roads.Nodes[from]).Normal;
				var at = Vector3.Lerp( roads.Nodes[from], roads.Nodes[way.To], along ) + direction.Cross( Vector3.Up ).Normal * TrafficCar.LaneOffset( way, lane );
				float distance = at.Distance( here );
				if ( distance > SpawnFar || MathF.Abs( at.z - here.z ) > 30f ) continue;
				var place = at * Metre;
				if ( !Spaced( place ) ) continue;
				if ( Watched( place, SpawnNear, SpawnFar * 0.8f ) ) continue;
				var hit = Scene.Trace.Ray( place + Vector3.Up * 60f, place + Vector3.Down * 100f ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().Run();
				if ( !hit.Hit || hit.StartedSolid || hit.Normal.z < 0.6f ) continue;

				var (model, driver) = roads.SomeCar( people.ZoneAt( at ), Day );
				if ( model is null || GTA3Mount.Current is not { } host || host.CarPrefab( model.Car.Name ) is not { } path ) return;
				var prefab = ResourceLibrary.Get<PrefabFile>( path ) ?? await ResourceLibrary.LoadAsync<PrefabFile>( path );
				if ( !TrafficOn || prefab is null || !this.IsValid() || !Active || !Spaced( place ) ) return;
				Make( prefab, model.Car, driver, hit.HitPosition, from, way, lane, along );
				return;
			}
		}
		catch ( Exception e ) { Log.Warning( $"GTA III traffic: {e.Message}\n{e.StackTrace}" ); }
		finally { making = false; }
	}

	bool Spaced( Vector3 place )
	{
		foreach ( var user in Users ) if ( user.Object.IsValid() && (user.At - place).Length < (user.Ped is null ? 12f : 4f) * Metre ) return false;
		foreach ( var car in cars ) if ( car.IsValid() && (car.WorldPosition - place).Length < 14f * Metre ) return false;
		return true;
	}

	/// Whether something's within a car's width or so of a place, other than whoever's asking.
	internal bool IsSomeoneAt( Vector3 place, GameObject asking )
	{
		foreach ( var user in Users ) if ( user.Object.IsValid() && user.Object != asking && (user.At - place).Length < user.HalfLength + 2f * Metre ) return true;
		return false;
	}

	bool Seen( Vector3 from, Vector3 to ) => !Scene.Trace.Ray( from, to ).WithoutTags( "player", "trigger", "water", Ped.Tag ).IgnoreDynamic().Run().Hit;

	TrafficCar Make( PrefabFile prefab, CarDefinition car, string driver, Vector3 ground, int from, RoadLink way, int lane, float along )
	{
		var layout = GTA3Mount.Current.CarLayout( car );
		float height = layout is null ? 30f : -(layout.Wheels.Min( w => w.Z ) - layout.WheelRadius) * Metre + 2f;
		var direction = (roads.Nodes[way.To] - roads.Nodes[from]).Normal;
		var go = GameObject.Clone( prefab, new CloneConfig { Transform = new Transform( ground + Vector3.Up * height, Rotation.LookAt( direction ) ), StartEnabled = false, Name = car.Name } );
		if ( !go.IsValid() ) return null;
		go.Flags |= GameObjectFlags.NotSaved;
		var traffic = go.Components.Create<TrafficCar>();
		go.Enabled = true;
		if ( !traffic.Begin( this, driver, from, way, lane, along ) )
		{
			go.Destroy();
			return null;
		}
		if ( Networking.IsActive ) go.NetworkSpawn();
		cars.Add( traffic );
		return traffic;
	}

	/// Drivers near a place put their foot down.
	public void Frighten( Vector3 at, float distance )
	{
		foreach ( var car in cars ) if ( car.IsValid() && (car.WorldPosition - at).Length < distance * Metre ) car.Panic();
	}

	/// A shot, for the drivers near it.
	internal void Gunfire( Vector3 at, GameObject shooter )
	{
		foreach ( var car in cars ) if ( car.IsValid() && car.GameObject != shooter && (car.WorldPosition - at).Length < 35f * Metre ) car.HearShot( at, shooter );
	}
}

/// The driver of a car in the traffic. Plans a smooth path along the lanes a few junctions ahead, and works
/// the car's own pedals and wheel to follow it: slowing for bends, stopping at red lights and behind whatever's
/// in the way, going round what doesn't move.
[Hide]
public sealed partial class TrafficCar : Component
{
	const float Metre = DffModelLoader.Scale;

	/// How hard it brakes when it can choose, and how hard it corners, metres a second squared.
	const float Braking = 3.5f, Cornering = 3.2f;

	/// As fast as they like, along a straight.
	const float Straight = 1000f;

	/// How fast it backs up, metres a second.
	const float ReverseSpeed = 2f;

	/// Its nose this far over a stop line, metres, it's stopped at the line all the same; further, and it's on its way across.
	internal const float OverLine = 1.2f;

	/// How far ahead the path is planned, metres.
	const float PlanAhead = 75f;

	/// A point of the path: how fast to pass it (metres a second), and, at a stop line, which set of lights to obey (-1 none) and which junction is beyond it.
	readonly record struct Point( Vector3 At, float Limit, int Signal, Crossing Over = null );

	MapTraffic traffic;
	Rigidbody body;
	BaseChair seat;
	CarBody shell;
	CarSounds sounds;
	GameObject driver;
	PedDefinition person;

	Action<float, float, float, bool, bool> setInput;
	Action drive;
	Action<bool> setEngine;
	Func<float, float> steeringFor;
	Component vehicle;
	FieldDescription wheelsMade;
	bool ready;

	readonly List<Point> path = new();
	int at;
	int from;
	RoadLink way;
	int lane;
	bool deadEnd;

	float halfLength = 90f, halfWidth = 34f, cruise = 12f, target, dodge, dodgeTo;
	float waiting, stuck, reversing, rough, lastHealth = 1000f, nextHonk, panicUntil, pushUntil;
	int tries;
	string why = "";

	/// No longer driven by its driver: stolen, abandoned or blown up.
	public bool Taken { get; private set; }
	public bool Occupied => seat.IsValid() && seat.IsOccupied;

	/// Can't get anywhere: to be taken away when nobody's looking.
	public bool Hopeless => Taken || rough > 25f || deadEnd && at >= path.Count - 3;

	/// Being driven sensibly, so people on the pavement needn't jump.
	public bool Calm => !Taken && Mission is null && Time.Now > panicUntil;

	/// What the lights and lanes it's waiting on, for testing.
	public override string ToString() => $"{GameObject?.Name} {(Taken ? "taken" : why)} {(body.IsValid() ? body.Velocity.Length / Metre : 0f):0.0}/{target:0.0} m/s waiting {waiting:0} rough {rough:0} path {at}/{path.Count}";

	/// How far right of the middle of the road a lane is, metres: they count from the middle.
	internal static float LaneOffset( RoadLink way, int lane ) => way.Back > 0 ? (lane + 0.5f) * RoadData.Lane : (lane - (way.Lanes - 1) * 0.5f) * RoadData.Lane;

	internal bool Begin( MapTraffic traffic, string driverName, int from, RoadLink way, int lane, float along )
	{
		this.traffic = traffic;
		this.from = from;
		this.way = way;
		this.lane = lane;
		body = GetComponent<Rigidbody>();
		seat = GetComponent<BaseChair>();
		shell = GetComponent<CarBody>();
		sounds = GetComponent<CarSounds>();
		vehicle = Components.GetAll().FirstOrDefault( c => c.GetType().Name == "FourWheelVehicle" );
		if ( vehicle is null || !body.IsValid() || !Controls() ) return false;
		if ( GetComponent<ModelRenderer>()?.Model is { } model )
		{
			halfLength = model.Bounds.Size.x * 0.5f;
			halfWidth = model.Bounds.Size.y * 0.5f;
		}
		if ( shell.IsValid() ) shell.Exploding += Blown;
		cruise = Random.Shared.Float( 9.5f, 13.5f ) * (halfLength > 130f ? 0.8f : 1f);

		var a = traffic.Roads.Nodes[from];
		var b = traffic.Roads.Nodes[way.To];
		var direction = (b - a).Normal;
		path.Add( new Point( (Vector3.Lerp( a, b, along ) + direction.Cross( Vector3.Up ).Normal * LaneOffset( way, lane )) * Metre, cruise, -1 ) );
		Plan();
		body.Velocity = direction * cruise * 0.6f * Metre;
		Seat( driverName );
		// The ice cream van goes round with its tune playing.
		if ( shell?.Car == "mrwhoop" && sounds.IsValid() ) sounds.Siren = true;
		return true;
	}

	bool Controls()
	{
		try
		{
			setInput = GameApi.Method<Action<float, float, float, bool, bool>>( vehicle, "SetDriverInput" );
			drive = GameApi.Method<Action>( vehicle, "UpdateNpcDriver" );
			steeringFor = GameApi.Method<Func<float, float>>( vehicle, "GetSteeringInput" );
			wheelsMade = GameApi.Field( vehicle, "_carSystemReady" );
			if ( GameApi.Property( vehicle, "IsEngineOn" ) is { CanWrite: true } engine ) setEngine = on => engine.SetValue( vehicle, on );
		}
		catch ( Exception e ) { Log.Warning( $"GTA III traffic: the vehicle's controls have changed: {e.Message}" ); }
		return setInput is not null && drive is not null && setEngine is not null && steeringFor is not null;
	}

	/// Somebody at the wheel.
	void Seat( string name )
	{
		var people = traffic.People;
		var car = GetComponent<CarBody>()?.Car;
		name ??= RoadData.Crew( car ) ?? people.Driver( people.ZoneAt( WorldPosition / Metre ), MapLights.Now is >= 7f and < 20f, traffic.Roads.Models.Find( m => m.Car.Name == car )?.Class );
		if ( !people.Peds.TryGetValue( name, out person ) ) person = people.Peds.GetValueOrDefault( "male01" );
		DriverName = person?.Name ?? "";
	}

	/// Who's to be seen at the wheel; nobody if it's empty.
	[Sync( SyncFlags.FromHost ), Change( nameof( DriverTold ) )] public string DriverName { get; private set; } = "";

	/// How many there are besides the driver.
	[Sync( SyncFlags.FromHost ), Change( nameof( MatesTold ) )] public int Mates { get; private set; }

	void DriverTold( string was, string now ) => ShowDriver();
	void MatesTold( int was, int now ) => ShowDriver();

	protected override void OnStart()
	{
		if ( !Networking.IsHost ) ShowDriver();
	}

	void ShowDriver()
	{
		if ( driver.IsValid() ) driver.Destroy();
		driver = null;
		foreach ( var mate in mates ) mate.Destroy();
		mates.Clear();
		if ( !seat.IsValid() ) seat = GetComponent<BaseChair>();
		if ( string.IsNullOrEmpty( DriverName ) || GTA3Mount.Current?.PedModel( DriverName ) is not { } model || !seat.IsValid() || !seat.SeatPosition.IsValid() ) return;
		GameObject Sitting( string name, bool left, bool behind )
		{
			var go = new GameObject( GameObject, true, name );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.LocalRotation = Rotation.Identity;
			// The game puts a person's middle, not their feet, on the seat.
			go.LocalPosition = SeatAt( left, behind ) + Vector3.Down * model.Middle;
			var renderer = go.Components.Create<SkinnedModelRenderer>();
			renderer.UseAnimGraph = false;
			renderer.Model = Model.Load( model.Path );
			renderer.Sequence.Name = "drive";
			renderer.Sequence.Looping = true;
			return go;
		}
		driver = Sitting( "driver", true, false );
		// Nobody sees into the back of a van.
		for ( int i = 1; i <= Mates && i < (GetComponent<CarBody>()?.Car is "enforcer" or "barracks" ? 2 : 4); i++ ) mates.Add( Sitting( "passenger", i % 2 == 0, i > 1 ) );
	}

	readonly List<GameObject> mates = new();

	// The path

	static float Turn( Vector3 a, Vector3 b ) => MathF.Acos( Math.Clamp( a.WithZ( 0 ).Normal.Dot( b.WithZ( 0 ).Normal ), -1f, 1f ) );

	/// Adds lanes and bends until the path reaches far enough ahead.
	void Plan()
	{
		if ( at > 40 ) { path.RemoveRange( 0, at - 10 ); at = 10; }
		float ahead = 0;
		for ( int i = at; i + 1 < path.Count; i++ ) ahead += (path[i + 1].At - path[i].At).Length / Metre;

		for ( int guard = 0; guard < 12 && ahead < PlanAhead && !deadEnd; guard++ )
		{
			var nodes = traffic.Roads.Nodes;
			var start = path[^1].At / Metre;
			var a = nodes[from];
			var b = nodes[way.To];
			var direction = (b - a).Normal;
			var side = direction.Cross( Vector3.Up ).Normal * LaneOffset( way, lane );

			var next = Choose( direction );
			if ( next is not { } onward )
			{
				ahead += Line( start, b + side, Straight, -1 );
				deadEnd = true;
				break;
			}

			var c = nodes[onward.To];
			var then = (c - b).Normal;
			float turn = Turn( direction, then );
			var links = traffic.Roads.Links[way.To];
			bool junction = links.Count > 2;

			// Turn off from the lane on that side; otherwise stay in lane.
			int nextLane = Math.Clamp( lane, 0, onward.Lanes - 1 );
			if ( turn > 0.7f ) nextLane = direction.Cross( then ).z < 0 ? onward.Lanes - 1 : 0;
			var nextSide = then.Cross( Vector3.Up ).Normal * LaneOffset( onward, nextLane );

			// The bend starts this far before the junction and ends as far after: past the road that's crossed.
			float room = turn > 0.35f ? 5f : 1.5f;
			if ( junction )
			{
				float across = 0;
				foreach ( var link in links )
					if ( link.To != from && link.To != onward.To ) across = MathF.Max( across, (link.Lanes + link.Back) * RoadData.Lane * (link.Lanes > 0 && link.Back > 0 ? 0.5f : 0.6f) );
				room = MathF.Max( turn > 0.35f ? 8f : 4f, across + 2.5f );
			}
			float into = MathF.Min( room, MathF.Max( 0.5f, (b - start).Length * 0.8f ) );
			float outOf = MathF.Min( room, (c - b).Length * 0.45f );
			var enter = b - direction * into + side;
			var leave = b + then * outOf + nextSide;

			int signal = junction ? traffic.Roads.SignalFor( from, way.To ) : -1;
			if ( (enter - start).Dot( direction ) > 0.3f ) ahead += Line( start, enter, Straight, signal );
			else if ( signal >= 0 ) path[^1] = path[^1] with { Signal = signal };
			if ( junction ) path[^1] = path[^1] with { Over = new Crossing( way.To, from, onward.To, turn < 0.35f, path[^1].At, direction, leave * Metre, then ) };

			ahead += Bend( path[^1].At / Metre, leave, direction, then, turn );
			from = way.To;
			way = onward;
			lane = nextLane;
		}
	}

	/// Where to go on from the end of this road: any way that's allowed, straight on more often than not, back only if there's nothing else.
	RoadLink? Choose( Vector3 direction )
	{
		var nodes = traffic.Roads.Nodes;
		var ways = traffic.Roads.Links[way.To].Where( l => l.Lanes > 0 && l.To != from ).ToList();
		var easy = ways.Where( l => Turn( direction, nodes[l.To] - nodes[way.To] ) < 2.2f ).ToList();
		if ( Mission?.Distances is { } far )
		{
			// The quickest way there, whatever the turn; unless there's no way at all.
			var known = ways.Where( l => far[l.To] < float.MaxValue ).ToList();
			if ( known.Count > 0 ) return known.MinBy( l => far[l.To] + nodes[way.To].Distance( nodes[l.To] ) );
		}
		if ( easy.Count == 0 ) return null;
		// Right only from the right-hand lane and left only from the middle one, as long as that leaves somewhere to go.
		var proper = easy.Where( l =>
		{
			var then = (nodes[l.To] - nodes[way.To]).Normal;
			return Turn( direction, then ) < 0.7f || lane == (direction.Cross( then ).z < 0 ? way.Lanes - 1 : 0);
		} ).ToList();
		if ( proper.Count > 0 ) easy = proper;
		float Weight( RoadLink l ) => Turn( direction, nodes[l.To] - nodes[way.To] ) < 0.5f ? 2f : 1f;
		float pick = Random.Shared.Float( 0f, easy.Sum( Weight ) );
		foreach ( var l in easy ) if ( (pick -= Weight( l )) <= 0f ) return l;
		return easy[^1];
	}

	float Line( Vector3 a, Vector3 b, float limit, int signal )
	{
		float length = (b - a).Length;
		int steps = Math.Max( 1, (int)MathF.Ceiling( length / 3f ) );
		for ( int i = 1; i <= steps; i++ ) path.Add( new Point( Vector3.Lerp( a, b, i / (float)steps ) * Metre, limit, i == steps ? signal : -1 ) );
		return length;
	}

	float Bend( Vector3 a, Vector3 b, Vector3 into, Vector3 outOf, float turn )
	{
		float length = (b - a).Length;
		if ( turn < 0.12f ) return Line( a, b, Straight, -1 );

		// Its corner is where the two lanes cross.
		var middle = (a + b) * 0.5f;
		float cross = into.x * outOf.y - into.y * outOf.x;
		if ( MathF.Abs( cross ) > 0.1f )
		{
			float t = ((b.x - a.x) * outOf.y - (b.y - a.y) * outOf.x) / cross;
			if ( t > 0f && t < length * 1.5f ) middle = (a + into * t).WithZ( middle.z );
		}
		float radius = MathF.Max( 3f, length * 0.5f / MathF.Max( 0.05f, MathF.Sin( turn * 0.5f ) ) );
		float limit = MathF.Max( 3.2f, MathF.Sqrt( Cornering * radius ) );
		int steps = Math.Max( 4, (int)MathF.Ceiling( length / 1.6f ) );
		for ( int i = 1; i <= steps; i++ )
		{
			float t = i / (float)steps;
			path.Add( new Point( (a * (1 - t) * (1 - t) + middle * (2 * t * (1 - t)) + b * t * t) * Metre, limit, -1 ) );
		}
		return length * 1.1f;
	}

	/// Knocked off its path: picks it up again from the nearest road going roughly its way.
	bool Rejoin()
	{
		var here = WorldPosition / Metre;
		var forward = WorldRotation.Forward;
		var roads = traffic.Roads;
		float best = 20f;
		int start = -1;
		RoadLink take = default;
		float where = 0;
		for ( int n = 0; n < roads.Nodes.Count; n++ )
		{
			if ( MathF.Abs( roads.Nodes[n].x - here.x ) > 80f || MathF.Abs( roads.Nodes[n].y - here.y ) > 80f ) continue;
			foreach ( var l in roads.Links[n] )
			{
				if ( l.Lanes <= 0 ) continue;
				var line = roads.Nodes[l.To] - roads.Nodes[n];
				float t = Math.Clamp( (here - roads.Nodes[n]).Dot( line ) / MathF.Max( 0.01f, line.LengthSquared ), 0f, 1f );
				float cost = (roads.Nodes[n] + line * t).Distance( here ) + (1f - forward.Dot( line.Normal )) * 5f;
				if ( cost < best ) { best = cost; start = n; take = l; where = t; }
			}
		}
		if ( start < 0 ) return false;
		from = start;
		way = take;
		lane = Random.Shared.Next( take.Lanes );
		deadEnd = false;
		path.Clear();
		at = 0;
		dodge = dodgeTo = 0;
		var direction = (roads.Nodes[take.To] - roads.Nodes[start]).Normal;
		path.Add( new Point( (Vector3.Lerp( roads.Nodes[start], roads.Nodes[take.To], where ) + direction.Cross( Vector3.Up ).Normal * LaneOffset( take, lane )) * Metre, cruise, -1 ) );
		Plan();
		return true;
	}

	// Driving

	internal void Tick( float dt, bool look )
	{
		if ( Taken || !body.IsValid() ) return;
		if ( Occupied ) { Leave( driven: true ); return; }
		if ( shell.IsValid() )
		{
			if ( shell.Burning || WorldRotation.Up.z < 0.2f && stuck > 1.5f ) Bail( null, false );
			if ( shell.Health < lastHealth - 3f ) Struck( lastHealth - shell.Health );
			lastHealth = shell.Health;
		}

		// The vehicle puts its wheels on in a tick of its own.
		if ( !ready && !(ready = wheelsMade?.GetValue( vehicle ) is not false) ) return;

		setEngine( true );
		float speed = body.Velocity.Dot( WorldRotation.Forward ) / Metre;
		if ( bailing )
		{
			// Out as soon as it's all but stopped.
			if ( body.Velocity.Length < 1.2f * Metre || Time.Now > bailUntil ) { Leave( driven: false ); return; }
			setInput( 0f, 1f, 0f, false, false );
			drive();
			return;
		}
		Follow();
		Watch( dt );
		if ( !parked && Pursue( speed, dt, look ) ) return;
		if ( Attend( speed, dt ) )
		{
			setInput( 0f, MathF.Abs( speed ) > 0.6f ? 0.7f : 0f, 0f, MathF.Abs( speed ) <= 0.6f, false );
			drive();
			return;
		}
		if ( look ) Look( speed, dt * 5f );
		if ( path.Count < 2 ) return;
		Steer( speed, dt );
	}

	/// Moves along to the nearest point of the path.
	void Follow()
	{
		float Off( int i ) => (path[i].At - WorldPosition).WithZ( 0 ).LengthSquared;
		if ( path.Count == 0 ) return;
		at = Math.Clamp( at, 0, path.Count - 1 );
		float near = Off( at );
		// Backwards too, for when it's reversed.
		for ( int i = Math.Max( 0, at - 3 ), end = Math.Min( at + 8, path.Count ); i < end; i++ )
			if ( Off( i ) is var d && d < near ) { near = d; at = i; }
	}

	Vector3 PathSide( int i )
	{
		var a = path[Math.Max( 0, i - 1 )].At;
		var b = path[Math.Min( path.Count - 1, i + 1 )].At;
		return (b - a).WithZ( 0 ).Normal.Cross( Vector3.Up );
	}

	/// Whatever's in the way, following the path this far to one side of it; with <paramref name="beside"/>, what it hasn't got all of itself past too.
	(RoadUser User, float Gap, Vector3 Along)? Blocked( float shift, float distance, bool beside = false )
	{
		(RoadUser, float, Vector3)? best = null;
		float nearest = distance;
		int first = beside ? Math.Max( 0, at - 4 ) : Math.Min( at, path.Count - 1 );
		var begin = path[first].At + PathSide( first ) * shift;
		float ahead = (begin - WorldPosition).WithZ( 0 ).Dot( Vector3.Up.Cross( PathSide( first ) ) );
		float from = beside ? -halfLength - 40f : halfLength * 0.5f;
		foreach ( var user in traffic.Users )
		{
			if ( !user.Object.IsValid() || user.Object == GameObject ) continue;
			var away = user.At - WorldPosition;
			if ( away.Length > distance + halfLength + user.HalfLength || MathF.Abs( away.z ) > 140f ) continue;

			float along = ahead;
			var last = begin;
			for ( int i = first + 1; i < path.Count; i++ )
			{
				var p = path[i].At + PathSide( i ) * shift;
				var step = (p - last).WithZ( 0 );
				float length = step.Length;
				if ( length < 1f ) continue;
				var forward = step / length;
				var right = forward.Cross( Vector3.Up );
				for ( int part = -1; part <= 1; part++ )
				{
					var to = user.At + user.Forward * user.HalfLength * 0.8f * part - last;
					float t = to.Dot( forward );
					if ( t < 0 || t > length || along + t < from ) continue;
					float margin = user.Ped is null ? 12f : 8f;
					if ( MathF.Abs( to.Dot( right ) ) > halfWidth + user.HalfWidth + margin ) continue;
					// Its bumper is nearer than its middle, if it's the same way round as the road.
					float ends = part == 0 && user.HalfLength > 20f ? 0f : user.HalfWidth * 0.4f;
					float gap = along + t - halfLength - ends;
					if ( gap < nearest ) { nearest = gap; best = (user, gap, forward); }
				}
				along += length;
				last = p;
				if ( along - halfLength > nearest ) break;
			}
		}
		return best;
	}

	/// How fast to go, from what's ahead.
	void Look( float speed, float dt )
	{
		// With the siren going they don't stop for lights either.
		bool rush = Mission is not null, panic = Time.Now < panicUntil || rush;
		float Braking = rush ? 6f : TrafficCar.Braking;
		if ( (path[Math.Min( at, path.Count - 1 )].At - WorldPosition).WithZ( 0 ).Length > 8f * Metre && !Rejoin() ) rough = 100f;
		Plan();

		float top = panic && !rush ? cruise * 1.7f : cruise;
		float goal = top;
		why = panic ? "panic" : "drive";

		traffic.Enter( this );
		// The lift bridge: not onto it once it's closed, and not off it while it's up. Before, there's time to get off.
		bool bridge = LiftBridge.Closed, onBridge = bridge && LiftBridge.IsOn( WorldPosition, halfLength / Metre );
		if ( onBridge && LiftBridge.Now != LiftBridge.Stage.AboutToRise ) { goal = 0f; why = "bridge"; }
		// Measured from the car itself: the path's points are metres apart, too coarse to stop at a line by.
		float along = path.Count > 1 && at < path.Count ? (path[at].At - WorldPosition).WithZ( 0 ).Dot( Vector3.Up.Cross( PathSide( at ) ) ) / Metre : 0f, needed = speed * speed / (2f * Braking) + 12f;
		bool asked = false;
		for ( int i = at; i < path.Count && along < needed + 5f; i++ )
		{
			if ( i > at ) along += (path[i].At - path[i - 1].At).Length / Metre;
			float limit = path[i].Limit * (panic ? 1.35f : 1f);
			if ( rush ) limit = MathF.Min( limit, top );
			if ( limit < top ) goal = MathF.Min( goal, MathF.Sqrt( limit * limit + 2f * Braking * MathF.Max( 0f, along ) ) );
			if ( bridge && !onBridge && LiftBridge.IsOn( path[i].At, 3f ) )
			{
				bridge = false;
				float hold = MathF.Sqrt( 2f * Braking * MathF.Max( 0f, along - halfLength / Metre - 3f ) );
				// Too near to stop short of it as it's closing: on over, there's time.
				if ( LiftBridge.Now == LiftBridge.Stage.AboutToRise && hold < speed - 4f ) continue;
				if ( hold < goal ) { goal = hold; why = "bridge"; }
			}
			if ( path[i].Signal < 0 && path[i].Over is null || panic ) continue;
			float line = along - halfLength / Metre;
			// Over it already: on across.
			if ( line < -OverLine ) continue;
			if ( !asked && path[i].Over is not null && (path[i].Signal < 0 || TrafficLights.Lit( path[i].Signal, Time.Now ) == 2) )
			{
				asked = true;
				bool near = line < speed * speed / (2f * Braking) + 5f;
				var ways = near ? Crossings( i ) : null;
				// Not into a junction there's no way out of yet, or it's shut for everybody else.
				// After a good while it's a wreck, not a queue: on, and round it.
				fullFor = near && traffic.IsFull( this, ways[^1], halfLength ) ? fullFor + dt : 0f;
				bool full = fullFor is > 0f and < 20f;
				if ( near && (full || !traffic.Claim( this, ways )) && speed * speed / 12f <= line + 1.5f )
				{
					float wait = MathF.Sqrt( 2f * Braking * MathF.Max( 0f, line - 0.4f ) );
					if ( wait < goal ) { goal = wait; why = "junction"; }
				}
			}
			if ( path[i].Signal < 0 || TrafficLights.Lit( path[i].Signal, Time.Now ) == 2 || speed * speed / 12f > line + 1.5f ) continue;
			float stop = MathF.Sqrt( 2f * Braking * MathF.Max( 0f, line - 0.4f ) );
			if ( stop < goal ) { goal = stop; why = "lights"; }
		}
		bool over = Time.Now < asideUntil && !rush;
		if ( over ) goal = MathF.Min( goal, aside == 0f ? MathF.Max( 0f, speed - 3f ) : 4f );
		if ( deadEnd ) goal = MathF.Min( goal, MathF.Sqrt( 2f * Braking * MathF.Max( 0f, along - 4f ) ) );

		bool pushing = Time.Now < pushUntil;
		var blocked = Blocked( dodge, (needed + 6f) * Metre );
		if ( blocked is { } b )
		{
			float gap = b.Gap / Metre - (b.User.Ped is null ? 2.2f : 1.6f);
			float its = MathF.Max( 0f, b.User.Velocity.Dot( b.Along ) / Metre );
			bool ignore = pushing && b.User.Ped is null && gap > -1.6f
				// Two waiting for each other: one goes.
				|| b.User.Car is { Taken: false } other && other.waiting > 1f && waiting > 1f && other.waitingFor == GameObject && GetHashCode() < other.GetHashCode() && gap > -1.2f;
			if ( !ignore )
			{
				float follow = gap <= 0f ? 0f : MathF.Sqrt( its * its + 2f * Braking * gap );
				if ( follow < goal ) { goal = follow; why = $"behind {b.User.Object.Name}"; }
			}
			waitingFor = b.User.Object;
			// Past whoever's slower, with somewhere to get to, on whichever side there's room.
			if ( rush && dodgeTo == 0f && gap < 22f && its < cruise - 4f && b.User.Ped is null )
				foreach ( float shift in new[] { -1f, 1f } )
				{
					float round = shift * (b.User.HalfWidth + halfWidth + 26f);
					if ( Blocked( round, 34f * Metre ) is not null ) continue;
					dodgeTo = round;
					break;
				}

			if ( goal < 0.8f && speed < 0.8f && why.StartsWith( "behind" ) )
			{
				waiting += dt;
				bool someone = b.User.Ped is not null || b.User.Car is null || b.User.Car.Taken;
				if ( waiting > 1.8f && someone && Time.Now > nextHonk )
				{
					nextHonk = Time.Now + Random.Shared.Float( 2.5f, 7f );
					sounds?.Honk( Random.Shared.Float( 0.25f, 0.9f ) );
					if ( person is not null && Random.Shared.Float() < 0.6f &&  PedVoices.Choose( person, GetHashCode() & 63, "abuse" ) is { } words ) Everyone.Hear( words, WorldPosition + Vector3.Up * 40f, 0.9f, 1f, 30f );
					if ( b.User.Ped.IsValid() ) b.User.Ped.Dodge( b.Along.Cross( Vector3.Up ) * ((b.User.At - WorldPosition).Dot( WorldRotation.Right ) >= 0 ? 1f : -1f), WorldPosition, sure: true );
				}
				// Round something that isn't going anywhere, whichever side is clear.
				// With the siren on, round anything at all.
				if ( waiting > (rush ? 0.8f : 2.5f) && (someone || rush) && b.User.Ped is null && its < 0.3f && dodgeTo == 0 )
				{
					float round = b.User.HalfWidth + halfWidth + 22f;
					foreach ( float shift in new[] { -round, round } )
						if ( Blocked( shift, 20f * Metre ) is null )
						{
							dodgeTo = shift;
							// Back a little first, for room to steer out.
							if ( !traffic.IsSomeoneAt( WorldPosition - WorldRotation.Forward * (halfLength + 3f * Metre), GameObject ) )
								reversing = Math.Clamp( (6.5f - b.Gap / Metre) / ReverseSpeed + 0.5f, 0f, 3.5f );
							break;
						}
				}
				// Wedged against each other: one backs off.
				if ( waiting > 4f && !someone && b.User.Car.waitingFor == GameObject && b.User.Car.reversing <= 0 && reversing <= 0 && GetHashCode() < b.User.Car.GetHashCode()
					&& !traffic.IsSomeoneAt( WorldPosition - WorldRotation.Forward * (halfLength + 2f * Metre), GameObject ) ) { reversing = 1.6f; waiting = 0; }
				if ( waiting > 9f && !someone ) { pushUntil = Time.Now + 2.5f; waiting = 0; }
			}
			else waiting = 0;
		}
		else
		{
			waiting = 0;
			waitingFor = null;
		}
		if ( dodgeTo != 0 && !over && reversing <= 0 && Blocked( 0, 13f * Metre, beside: true ) is null ) dodgeTo = 0;
		if ( MathF.Abs( dodge ) > 20f ) goal = MathF.Min( goal, rush ? MathF.Max( 14f, speed - 2f ) : 4f );

		target = MathF.Max( 0f, goal );
		if ( target > 1.5f && MathF.Abs( speed ) < 0.4f && reversing <= 0 )
		{
			stuck += dt;
			if ( stuck > 3f )
			{
				stuck = 0;
				reversing = 1.6f;
				if ( ++tries > 2 ) { Rejoin(); rough += 9f; }
			}
		}
		else if ( MathF.Abs( speed ) > 3f )
		{
			stuck = 0;
			tries = 0;
			rough = MathF.Max( 0f, rough - dt * 2f );
		}
		// Held up for a long while, lights apart: something's wrong.
		if ( MathF.Abs( speed ) < 0.4f && why is not ("lights" or "junction" or "bridge") ) rough += dt * 0.5f;
	}

	GameObject waitingFor;
	float asideUntil, aside, fullFor;

	/// On its way to something, with the siren going.
	internal bool Wailing => Mission is not null && !parked && !Taken && sounds.IsValid() && sounds.Siren;

	/// Out of a siren's way for a couple of seconds: over to one side, or (0) just standing.
	internal void PullOver( float side )
	{
		asideUntil = Time.Now + 2f;
		aside = side;
		if ( side != 0f && dodgeTo == 0f ) dodgeTo = side * 1.7f * Metre;
	}

	/// The junction at this point of the path, and those so soon after that there's nowhere to wait between.
	List<Crossing> Crossings( int i )
	{
		var ways = new List<Crossing> { path[i].Over };
		float gap = 0;
		for ( int next = i + 1; next < path.Count && gap < 24f * Metre; next++ )
		{
			gap += (path[next].At - path[next - 1].At).Length;
			if ( path[next].Over is { } over ) { ways.Add( over ); gap = 0; }
			if ( ways.Count > 3 ) break;
		}
		return ways;
	}

	/// Whether it's over a line: its nose for 1, its tail for -1.
	internal bool IsPast( Vector3 line, Vector3 direction, float end ) => (WorldPosition - line).WithZ( 0 ).Dot( direction.WithZ( 0 ).Normal ) + halfLength * end > 0f;

	void Steer( float speed, float dt )
	{
		dodge = dodge.Approach( dodgeTo, dt * MathF.Max( 45f, MathF.Abs( speed ) * 0.45f * Metre ) );

		// Aim at a point of the path a little way ahead.
		float reach = Math.Clamp( 4f + MathF.Abs( speed ) * 0.55f, 4.5f, 13f ) * Metre;
		reach = MathF.Max( reach, halfLength * 1.1f );
		var aim = path[^1].At;
		for ( int i = at; i < path.Count; i++ )
		{
			var p = path[i].At + PathSide( i ) * dodge;
			aim = p;
			if ( (p - WorldPosition).WithZ( 0 ).Length > reach ) break;
		}
		var local = WorldTransform.PointToLocal( aim );
		// The back wheels are what follows a turning circle.
		local.x += halfLength * 0.6f;
		float across = -local.y;
		float steer = MathF.Abs( across ) < 0.5f ? 0f : steeringFor( (local.x * local.x + across * across) / (2f * across) );
		if ( local.x < 0 ) steer = across < 0 ? -1f : 1f;

		if ( reversing > 0 )
		{
			reversing -= dt;
			float back = ReverseSpeed + speed;
			setInput( back < -0.6f ? 0.2f : 0f, back > 0f ? Math.Clamp( 0.12f + back * 0.2f, 0f, 0.5f ) : 0f, dodgeTo != 0 ? 0f : -steer, false, false );
			Wake( speed );
			drive();
			return;
		}

		float error = target - speed;
		if ( target < 0.3f && MathF.Abs( speed ) < 0.6f ) setInput( 0f, 0f, steer, true, false );
		else if ( error > 0.15f )
		{
			Wake( speed );
			setInput( Math.Clamp( 0.12f + error * 0.22f, 0f, Mission is not null ? 1f : Time.Now < panicUntil ? 0.9f : 0.55f ), 0f, steer, false, false );
		}
		else if ( error < -0.5f && speed > 0.5f ) setInput( 0f, Math.Clamp( -error * 0.3f, 0.1f, 1f ), steer, false, false );
		else setInput( 0f, 0f, steer, false, false );
		drive();
	}

	/// A car that's been standing goes to sleep, which only something moving it ends.
	void Wake( float speed )
	{
		if ( MathF.Abs( speed ) > 0.12f ) return;
		body.Sleeping = false;
		body.Velocity += WorldRotation.Forward * (reversing > 0 ? -6f : 6f);
	}

	public void Panic()
	{
		if ( !Taken ) panicUntil = Time.Now + Random.Shared.Float( 6f, 10f );
	}

	bool bailing, bailFight;
	float bailUntil, heardAt = -10f, nerves;
	GameObject bailFrom;

	/// Stops, and gets out: to run from something, or to go for whoever did it.
	void Bail( GameObject from, bool fight )
	{
		if ( Taken || bailing ) return;
		bailing = true;
		bailFrom = from;
		bailFight = fight;
		bailUntil = Time.Now + 3f;
	}

	/// A shot nearby. They put their foot down; somebody who's held up right by it may think better of the car
	/// and run, the more so the more easily they're frightened.
	internal void HearShot( Vector3 at, GameObject by )
	{
		heardAt = Time.Now;
		shotBy = by;
		if ( Taken || bailing || Mission is not null || person is null || person.Police || Time.Now < nerves ) return;
		nerves = Time.Now + 2.5f;
		bool held = body.IsValid() && body.Velocity.Length < 2.5f * Metre;
		if ( held && (at - WorldPosition).Length < 13f * Metre && Random.Shared.Float( 0f, 100f ) < traffic.People.Behaviour.StatsOf( person ).Fear * 0.45f ) Bail( by, false );
		else Panic();
	}

	GameObject shotBy;

	/// The car's been hit. The bad-tempered get out and have it out with whoever it was; the rest get away.
	void Struck( float damage )
	{
		if ( person is null || Mission is not null ) { if ( damage > 40f ) Panic(); return; }
		var stats = traffic.People.Behaviour.StatsOf( person );
		bool shot = Time.Now < heardAt + 0.6f && shotBy.IsValid();
		if ( shot )
		{
			bool armed = person.Gang >= 0;
			if ( Random.Shared.Float() < (armed ? 0.5f : 0.3f) ) Bail( shotBy, armed );
			else Panic();
			return;
		}
		if ( damage < 40f ) return;
		// Run into by a player: that's worth getting out for, to some.
		var other = Viewers.Of( Scene ).Select( v => v.Player ).FirstOrDefault( p => p.IsValid() && (p.WorldPosition - WorldPosition).Length < halfLength + 5f * Metre && PassengerSeat.CarOf( p ) is not null );
		if ( other.IsValid() && Random.Shared.Float( 0f, 100f ) < stats.Temper * 0.6f ) Bail( other, true );
		else Panic();
	}

	/// The game's own front seats, in the car's space. Not where a player's put, which is lower: s&box's people are
	/// bigger, and have to be got under the roof.
	Vector3 SeatAt( bool left, bool behind = false )
	{
		if ( GTA3Mount.Current?.CarLayoutOf( shell.IsValid() ? shell.Car : GetComponent<CarBody>()?.Car ) is not { } layout )
			return seat.IsValid() && seat.SeatPosition.IsValid() ? WorldTransform.PointToLocal( seat.SeatPosition.WorldPosition ) : Vector3.Zero;
		return CarModelLoader.ToSbox( layout.Place( (left ? 0 : 1) + (behind ? 2 : 0) ) );
	}

	/// Where the feet of somebody sitting in it would be if they stood up: at the wheel, or beside whoever is.
	Vector3 SeatOf( PedDefinition who, bool left, bool behind = false ) => WorldTransform.PointToWorld( SeatAt( left, behind ) ) + WorldRotation.Down * (GTA3Mount.Current?.PedModel( who.Name )?.Middle ?? 39f);

	/// The animation for something done at one of its doors: out, in or jacked.
	string AtDoor( string what, bool left )
	{
		var handling = shell.IsValid() ? GTA3Mount.Current?.HandlingOf( shell.Car ) : null;
		if ( handling is { Bus: true } ) what = "outbus";
		else if ( handling is { Low: true } ) what += "low";
		return $"car_{what}_{(left ? "l" : "r")}";
	}

	/// Whether there's room to stand by one of its sides.
	bool RoomBeside( bool left )
	{
		var from = WorldPosition + Vector3.Up * 25f;
		var hit = Scene.Trace.Sphere( 10f, from, from + WorldRotation.Left * ((left ? 1f : -1f) * (halfWidth + 34f)) ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "water", "player", "debris", Ped.Tag ).Run();
		return !hit.Hit;
	}

	/// The driver gets out: thrown out by whoever's taking the car, or getting away from it, or after somebody.
	void Leave( bool driven )
	{
		Taken = true;
		if ( parked )
		{
			// Its crew are out already.
			DriverName = "";
			Mates = 0;
			MapWanted.Commit( Culprit.Of( GameObject ), Crime.StealCar );
			return;
		}
		if ( !driven )
		{
			setInput( 0f, 0f, 0f, true, false );
			drive();
			setEngine( false );
		}
		DriverName = "";
		if ( person is null || Scene.GetAllComponents<MapPeds>().FirstOrDefault() is not { } crowd ) return;
		var thief = driven ? Culprit.Of( GameObject ) : null;
		int others = Mates;
		Mates = 0;
		MapWanted.Commit( thief, person.Police ? Crime.HitCop : Crime.StealCar );

		bool over = WorldRotation.Up.z < 0.3f;
		bool left = over || RoomBeside( true ) || !RoomBeside( false );
		var sitting = SeatOf( person, over || left );
		if ( crowd.Make( person.Name, sitting ) is not { } ped ) return;
		var (foe, fight, at) = (bailFrom, bailFight, WorldPosition);
		// Thrown out: some won't have it.
		void Next()
		{
			if ( thief.IsValid() ) ped.Robbed( thief );
			else if ( fight && foe.IsValid() ) ped.Fight( foe, 20f );
			else ped.Flee( foe.IsValid() ? foe.WorldPosition : at );
		}
		// Whoever was beside them gets out too, and isn't pleased either.
		if ( others > 0 && !over && RoomBeside( !left ) && SeatOf( person, !left ) is var second && crowd.Make( person.Name, second ) is { } mate )
		{
			void After()
			{
				if ( thief.IsValid() ) mate.Robbed( thief );
				else mate.Flee( at );
			}
			shell?.Open( left ? "door_rf" : "door_lf" );
			if ( !mate.GetOut( GameObject, second, AtDoor( "out", !left ), !left, After ) ) After();
		}
		if ( thief.IsValid() ) ped.Protest();
		if ( !over ) shell?.Open( left ? "door_lf" : "door_rf" );
		if ( ped.GetOut( GameObject, sitting, over ? "car_crawl" : AtDoor( thief.IsValid() ? "jacked" : "out", left ), left, Next ) ) return;
		if ( Ped.Ground( Scene, WorldTransform.PointToWorld( new Vector3( 0, (halfWidth + 26f) * (left ? 1f : -1f), 30f ) ) ) is { } ground ) ped.WorldPosition = ground;
		Next();
	}

	void Blown()
	{
		Taken = true;
		setEngine?.Invoke( false );
		DriverName = "";
	}
}

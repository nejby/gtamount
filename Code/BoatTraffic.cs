using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;

namespace GTA3;

/// People out in their boats round Liberty City: speedboats, a fishing boat or two, the harbour police. The game itself
/// only has boats lying at the docks, but it has all they need: real drivable boats, and people who can stand at the
/// wheel. Made out of sight of the players and gone again once far behind; take one and it's yours. The host's, for everyone.
[Title( "GTA III Boats" ), Category( "GTA III" ), Icon( "directions_boat" )]
public sealed class MapBoats : Component
{
	const float Metre = DffModelLoader.Scale;

	[ConVar( "gta3_boats", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: people driving boats about, for everyone; the host's to set" )]
	public static bool BoatsOn { get; set; } = true;

	/// How many there are round each player by day and by night, and in all.
	const int ByDay = 3, ByNight = 2, Most = 10;

	/// How far off they appear, from where on it doesn't matter if somebody's looking, and how far off they go: metres.
	const float SpawnNear = 120f, SpawnSeen = 330f, SpawnFar = 420f, Remove = 580f;

	readonly List<BoatPilot> boats = new();
	MapWater water;
	PedData people;
	bool tried, making;
	TimeSince sinceSpawn;
	int whose, scanned;

	/// What there is on each block of the water grid: water with nothing in it, or not.
	readonly bool[,] open = new bool[WaterGrid.Cells, WaterGrid.Cells];

	internal IReadOnlyList<BoatPilot> Boats => boats;
	internal PedData People => people;

	/// For testing.
	public override string ToString() => $"{boats.Count} boats, sea looked over {scanned}/{WaterGrid.Cells * WaterGrid.Cells}, {open.Cast<bool>().Count( o => o )} blocks open";

	bool Ready()
	{
		if ( tried ) return people is not null;
		tried = true;
		// The last host's have nobody at the wheel any more.
		foreach ( var pilot in Scene.GetAllComponents<BoatPilot>().ToArray() ) if ( !pilot.Occupied ) pilot.GameObject.Destroy();
		people = GTA3Mount.Current?.Peds;
		return people is not null;
	}

	protected override void OnDisabled() => Clear();

	public void Clear()
	{
		foreach ( var boat in boats ) if ( boat.IsValid() && !boat.Taken ) boat.GameObject.Destroy();
		boats.RemoveAll( b => !b.IsValid() || !b.Taken );
	}

	// The sea

	internal static Vector3 PlaceOf( (int X, int Y) block ) => new Vector3( WaterGrid.Origin + (block.X + 0.5f) * WaterGrid.CellSize, WaterGrid.Origin + (block.Y + 0.5f) * WaterGrid.CellSize, 0f ) * Metre;

	static (int X, int Y) BlockOf( Vector3 at ) => ((int)MathF.Floor( (at.x / Metre - WaterGrid.Origin) / WaterGrid.CellSize ), (int)MathF.Floor( (at.y / Metre - WaterGrid.Origin) / WaterGrid.CellSize ));

	bool IsOpen( int x, int y ) => x >= 0 && y >= 0 && x < WaterGrid.Cells && y < WaterGrid.Cells && open[x, y];

	/// Whether there's open water all round a block too.
	bool Roomy( int x, int y )
	{
		for ( int i = -1; i <= 1; i++ ) for ( int k = -1; k <= 1; k++ ) if ( !IsOpen( x + i, y + k ) ) return false;
		return true;
	}

	/// Looks over the whole sea once, some of it at a time, for what a boat can't go through: the shore, piers, ships, the bridges' legs.
	void Look()
	{
		for ( int i = 0; i < 40 && scanned < WaterGrid.Cells * WaterGrid.Cells; scanned++ )
		{
			int x = scanned % WaterGrid.Cells, y = scanned / WaterGrid.Cells;
			if ( !water.IsSea( x, y ) ) continue;
			i++;
			var at = PlaceOf( (x, y) );
			var hit = Scene.Trace.Box( new Vector3( 31f, 31f, 0.5f ) * Metre, at + Vector3.Up * 7f * Metre, at + Vector3.Down * 1.5f * Metre ).WithoutTags( "player", "trigger", "water", "debris", "boat", "train", Ped.Tag ).IgnoreDynamic().Run();
			open[x, y] = !hit.Hit && !hit.StartedSolid;
		}
	}

	static bool IsOnMap( int x, int y ) => x >= 0 && y >= 0 && x < WaterGrid.Cells && y < WaterGrid.Cells;

	readonly float[,] cost = new float[WaterGrid.Cells, WaterGrid.Cells];
	readonly int[,] reachedIn = new int[WaterGrid.Cells, WaterGrid.Cells];
	readonly (int X, int Y)[,] came = new (int, int)[WaterGrid.Cells, WaterGrid.Cells];
	readonly PriorityQueue<(int X, int Y), float> queue = new();
	int search;

	/// The way from one place to another over open water, keeping off the shore; null if there's none.
	List<Vector3> Route( Vector3 from, (int X, int Y) goal )
	{
		var start = BlockOf( from );
		if ( !IsOnMap( start.X, start.Y ) ) return null;
		// Which search a block was last reached in, so that nothing needs clearing for the next.
		search++;
		int reached = 1;
		queue.Clear();
		reachedIn[start.X, start.Y] = search;
		cost[start.X, start.Y] = 0f;
		queue.Enqueue( start, 0f );
		while ( queue.TryDequeue( out var at, out _ ) && reached < 1200 )
		{
			if ( at == goal )
			{
				var route = new List<Vector3>();
				while ( at != start ) { route.Add( PlaceOf( at ) ); at = came[at.X, at.Y]; }
				route.Reverse();
				return route;
			}
			for ( int i = -1; i <= 1; i++ )
				for ( int k = -1; k <= 1; k++ )
				{
					var next = (X: at.X + i, Y: at.Y + k);
					if ( next == at || !IsOpen( next.X, next.Y ) || i != 0 && k != 0 && !(IsOpen( at.X + i, at.Y ) && IsOpen( at.X, at.Y + k )) ) continue;
					float so_far = cost[at.X, at.Y] + (i != 0 && k != 0 ? 1.414f : 1f) + (Roomy( next.X, next.Y ) ? 0f : 2.5f);
					if ( reachedIn[next.X, next.Y] != search ) reached++;
					else if ( cost[next.X, next.Y] <= so_far ) continue;
					reachedIn[next.X, next.Y] = search;
					cost[next.X, next.Y] = so_far;
					came[next.X, next.Y] = at;
					queue.Enqueue( next, so_far + MathF.Max( Math.Abs( next.X - goal.X ), Math.Abs( next.Y - goal.Y ) ) );
				}
		}
		return null;
	}

	/// Somewhere to go from a place, not far from the players, and the way there.
	internal List<Vector3> SomeRoute( Vector3 from, Vector3 facing )
	{
		var here = BlockOf( from );
		int looked = 0;
		for ( int attempt = 0; attempt < 40; attempt++ )
		{
			var to = (X: here.X + Random.Shared.Next( -20, 21 ), Y: here.Y + Random.Shared.Next( -20, 21 ));
			if ( !Roomy( to.X, to.Y ) ) continue;
			var way = PlaceOf( to ) - from;
			if ( way.Length < 200f * Metre || attempt < 12 && way.Normal.Dot( facing ) < 0f || attempt < 24 && Viewers.Distance( Scene, PlaceOf( to ) ) > 240f * Metre ) continue;
			// Not one that goes right round an island.
			if ( Route( from, to ) is { Count: <= 28 } route ) return route;
			if ( ++looked >= 4 ) return null;
		}
		return null;
	}

	// The boats

	static bool Day => MapLights.Now is >= 7f and < 20f;

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || Time.Now < 4f || !Ready() ) return;
		if ( !BoatsOn ) { if ( boats.Count > 0 ) Clear(); return; }
		water ??= Scene.GetAllComponents<MapWater>().FirstOrDefault();
		if ( water is null || !water.HasSea ) return;
		if ( scanned < WaterGrid.Cells * WaterGrid.Cells ) { Look(); return; }

		for ( int i = boats.Count - 1; i >= 0; i-- )
		{
			var boat = boats[i];
			if ( !boat.IsValid() ) { boats.RemoveAt( i ); continue; }
			if ( boat.Occupied ) continue;
			float distance = Viewers.Distance( Scene, boat.WorldPosition ) / Metre;
			if ( distance > Remove || boat.Hopeless && distance > 150f && !Viewers.Facing( Scene, boat.WorldPosition, 200f * Metre ) )
			{
				boat.GameObject.Destroy();
				boats.RemoveAt( i );
			}
		}
		foreach ( var boat in boats ) if ( !boat.Taken ) boat.Tick( Time.Delta );

		var viewers = Viewers.Of( Scene );
		if ( viewers.Count == 0 || making || sinceSpawn < 1f / viewers.Count || boats.Count( b => !b.Taken ) >= Most ) return;
		sinceSpawn = 0;
		var viewer = viewers[whose++ % viewers.Count];
		if ( boats.Count( b => !b.Taken && (b.WorldPosition - viewer.Eye).Length < Remove * Metre ) < (Day ? ByDay : ByNight) ) _ = Spawn( viewer );
	}

	bool Watched( Vector3 place )
	{
		foreach ( var viewer in Viewers.Of( Scene ) )
		{
			float distance = (place - viewer.Eye).Length / Metre;
			if ( distance < SpawnNear ) return true;
			if ( distance < SpawnSeen && viewer.Facing( place ) && !Scene.Trace.Ray( viewer.Eye, place + Vector3.Up * 2f * Metre ).WithoutTags( "player", "trigger", "water", "boat", Ped.Tag ).IgnoreDynamic().Run().Hit ) return true;
		}
		return false;
	}

	async Task Spawn( Viewer viewer )
	{
		making = true;
		try
		{
			var here = BlockOf( viewer.Eye );
			const int reach = (int)(SpawnFar / WaterGrid.CellSize);
			for ( int attempt = 0; attempt < 20; attempt++ )
			{
				var block = (X: here.X + Random.Shared.Next( -reach, reach + 1 ), Y: here.Y + Random.Shared.Next( -reach, reach + 1 ));
				if ( !Roomy( block.X, block.Y ) ) continue;
				var place = PlaceOf( block );
				if ( (place - viewer.Eye).Length > SpawnFar * Metre || Watched( place ) ) continue;
				if ( Scene.GetAllComponents<Boat>().Any( b => (b.WorldPosition - place).Length < 60f * Metre ) ) continue;
				// Looking for a way takes time: if there's none from here, another place gets its turn a second later.
				if ( SomeRoute( place, (viewer.Eye - place).WithZ( 0 ).Normal ) is not { Count: > 2 } route ) return;

				float roll = Random.Shared.Float();
				string kind = roll < 0.62f ? "speeder" : roll < 0.85f ? "reefer" : "predator";
				if ( GTA3Mount.Current?.CarPrefab( kind ) is not { } path ) return;
				var prefab = ResourceLibrary.Get<PrefabFile>( path ) ?? await ResourceLibrary.LoadAsync<PrefabFile>( path );
				if ( prefab is null || !this.IsValid() || !Active || !BoatsOn ) return;
				Make( prefab, kind, place, route );
				return;
			}
		}
		catch ( Exception e ) { Log.Warning( $"GTA III boats: {e.Message}\n{e.StackTrace}" ); }
		finally { making = false; }
	}

	/// Who'd be out in one.
	string DriverOf( string kind, Vector3 at )
	{
		string Known( params string[] names ) => Random.Shared.FromArray( names.Where( people.Peds.ContainsKey ).ToArray(), "male02" );
		if ( kind == "predator" ) return Known( "cop" );
		if ( kind == "reefer" ) return Known( "docker1", "docker2", "worker1", "worker2" );
		return Known( "st_man", "st_wom", "shopper1", "li_man1", "li_man2", "ct_man1", "b_man1", "b_man3", "b_wom2", "mod_man", "mod_wom", "cas_man", "cas_wom", "p_man1", "male02", "male03", "pimp" );
	}

	BoatPilot Make( PrefabFile prefab, string kind, Vector3 place, List<Vector3> route )
	{
		var facing = (route[Math.Min( 1, route.Count - 1 )] - place).WithZ( 0 ).Normal;
		var go = GameObject.Clone( prefab, new CloneConfig { Transform = new Transform( place, Rotation.LookAt( facing ) ), StartEnabled = false, Name = kind } );
		if ( !go.IsValid() ) return null;
		go.Flags |= GameObjectFlags.NotSaved;
		var pilot = go.Components.Create<BoatPilot>();
		go.Enabled = true;
		pilot.Begin( this, DriverOf( kind, place ), route );
		if ( Networking.IsActive ) go.NetworkSpawn();
		boats.Add( pilot );
		return pilot;
	}

	/// Those near a shot or an explosion make off.
	internal void Frighten( Vector3 at, float distance )
	{
		foreach ( var boat in boats ) if ( boat.IsValid() && (boat.WorldPosition - at).Length < distance * Metre ) boat.Panic( at );
	}
}

/// Whoever drives a boat about: follows a way over the water, and keeps clear of others and of what's in it.
[Hide]
public sealed class BoatPilot : Component, Component.IDamageable
{
	const float Metre = DffModelLoader.Scale;

	/// How far ahead on its way it aims for, metres.
	const float LookAhead = 42f;

	[Sync( SyncFlags.FromHost ), Change( nameof( DriverTold ) )] public string DriverName { get; private set; } = "";
	void DriverTold( string was, string now ) => ShowDriver();

	/// There's somebody at the wheel who isn't a player.
	public bool Aboard => !string.IsNullOrEmpty( DriverName );

	/// No longer its driver's.
	public bool Taken { get; private set; }
	public bool Occupied => seat.IsValid() && seat.IsOccupied;

	/// Can't get anywhere, or has nobody in it: to be taken away when nobody's looking.
	public bool Hopeless => Taken || tries > 5;

	MapBoats sea;
	Boat boat;
	Rigidbody body;
	BaseChair seat;
	GameObject driver;
	BBox bounds;
	List<Vector3> route = new();
	int at;
	float cruise, stuck, reversing, dodge, health = 100f, panicUntil;
	int tries;
	bool slow;
	TimeSince sinceLook, sincePlan;

	public override string ToString() => $"{GameObject?.Name} {DriverName} {(Taken ? "taken" : reversing > 0f ? "backing" : Time.Now < panicUntil ? "fleeing" : "driving")} at {WorldPosition / Metre:0} {(body.IsValid() ? body.Velocity.Length / Metre : 0f):0.0}/{cruise:0.0} m/s way {at}/{route.Count} dodge {dodge:0.0} stuck {stuck:0.0} tries {tries}";

	void Find()
	{
		boat = GetComponent<Boat>();
		body = GetComponent<Rigidbody>();
		seat = GetComponent<BaseChair>();
		bounds = GetComponent<ModelRenderer>()?.Model?.Bounds ?? default;
	}

	internal void Begin( MapBoats sea, string name, List<Vector3> route )
	{
		this.sea = sea;
		this.route = route;
		Find();
		cruise = boat.TopSpeed * Random.Shared.Float( 0.45f, 0.75f );
		if ( body.IsValid() ) body.Velocity = WorldRotation.Forward * cruise * 0.7f * Metre;
		DriverName = name;
	}

	protected override void OnStart()
	{
		Find();
		if ( !Networking.IsHost ) ShowDriver();
	}

	void ShowDriver()
	{
		if ( driver.IsValid() ) driver.Destroy();
		driver = null;
		if ( !seat.IsValid() ) Find();
		if ( !Aboard || GTA3Mount.Current?.PedModel( DriverName ) is not { } model || !seat.IsValid() || !seat.EyePosition.IsValid() ) return;
		driver = new GameObject( GameObject, true, "driver" );
		driver.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		driver.LocalRotation = Rotation.Identity;
		// Where the game puts their middle: the eyes' place was made from it.
		driver.LocalPosition = seat.EyePosition.LocalPosition - Vector3.Up * (28f + model.Middle);
		// The Speeder has a seat, and a wheel in reach of it; in the others they stand.
		bool sits = seat.SitPose == BaseChair.AnimatorSitPose.Chair;
		if ( sits && seat.SeatPosition.IsValid() ) driver.LocalPosition = driver.LocalPosition.WithX( seat.SeatPosition.LocalPosition.x );
		var renderer = driver.Components.Create<SkinnedModelRenderer>();
		renderer.UseAnimGraph = false;
		renderer.Model = Model.Load( model.Path );
		renderer.Sequence.Name = sits ? "drive" : "boat";
		renderer.Sequence.Looping = true;
	}

	internal void Panic( Vector3 from )
	{
		if ( Taken ) return;
		if ( Time.Now > panicUntil && sea.SomeRoute( WorldPosition, (WorldPosition - from).WithZ( 0 ).Normal ) is { } away ) { route = away; at = 0; }
		panicUntil = Time.Now + 20f;
	}

	/// The host's, every tick.
	internal void Tick( float dt )
	{
		if ( !boat.IsValid() || !body.IsValid() ) return;
		if ( Occupied ) { Lost( Culprit.Of( GameObject ) ); return; }
		if ( WorldRotation.Up.z < 0.1f ) { Lost( null ); return; }

		// On to the next part of the way, and to somewhere else at its end.
		while ( at < route.Count - 1 && (route[at] - WorldPosition).WithZ( 0 ).Length < LookAhead * Metre ) at++;
		if ( (route.Count == 0 || at >= route.Count - 1 && (route[^1] - WorldPosition).WithZ( 0 ).Length < LookAhead * Metre) && sincePlan > 0.6f )
		{
			sincePlan = 0;
			if ( sea.SomeRoute( WorldPosition, WorldRotation.Forward.WithZ( 0 ).Normal ) is { Count: > 0 } onward ) { route = onward; at = 0; }
		}
		if ( route.Count == 0 ) { boat.Orders = Vector3.Zero; return; }

		float speed = body.Velocity.Dot( WorldRotation.Forward ) / Metre;
		if ( sinceLook > 0.15f ) { sinceLook = 0; Look( speed ); }

		float off = MathX.DeltaDegrees( WorldRotation.Yaw(), Rotation.LookAt( (route[at] - WorldPosition).WithZ( 0 ) ).Yaw() );
		bool afraid = Time.Now < panicUntil;
		float wanted = afraid ? boat.TopSpeed : cruise;
		if ( MathF.Abs( off ) > 50f ) wanted = MathF.Min( wanted, MathF.Max( 6f, wanted * 0.5f ) );
		if ( slow ) wanted = MathF.Min( wanted, 5f );
		float steer = Math.Clamp( off / 28f, -1f, 1f );
		if ( dodge != 0f ) steer = Math.Clamp( steer * 0.3f + dodge, -1f, 1f );

		// Against something: back off, turning, and try again.
		stuck = MathF.Abs( speed ) < 1.2f ? stuck + dt : 0f;
		if ( reversing <= 0f && stuck > 4f ) { reversing = 4f; stuck = 0f; tries++; }
		if ( reversing > 0f )
		{
			reversing -= dt;
			boat.Orders = new Vector3( -0.35f, -MathF.Sign( steer ), 0f );
			if ( reversing <= 0f ) sincePlan = 10f;
			return;
		}
		if ( speed > 6f && tries > 0 && stuck <= 0f && Random.Shared.Float() < dt * 0.1f ) tries--;
		boat.Orders = new Vector3( Math.Clamp( (wanted - speed) * 0.35f + 0.25f * wanted / boat.TopSpeed, -0.35f, 1f ), steer, 0f );
	}

	/// Whether there's something in the way, and which side it's clearer on.
	void Look( float speed )
	{
		float reach = (14f + MathF.Max( speed, 0f ) * 2.2f) * Metre, wide = bounds.Size.y * 0.5f + 1f * Metre;
		var from = WorldPosition.WithZ( 0.9f * Metre + wide * 0.35f );
		float Clear( float turn )
		{
			var way = Rotation.FromYaw( WorldRotation.Yaw() + turn ).Forward;
			var hit = Scene.Trace.Box( new Vector3( wide * 2f, wide * 2f, wide * 0.7f ), from, from + way * (bounds.Size.x * 0.5f + reach) ).WithoutTags( "trigger", "water", "debris" ).IgnoreGameObjectHierarchy( GameObject ).Run();
			return hit.Hit ? hit.Fraction : 1f;
		}
		float ahead = Clear( 0f );
		if ( ahead >= 1f ) { dodge = 0f; slow = false; return; }
		// Boats give way to the right.
		float right = Clear( -32f ) + 0.12f, left = Clear( 32f );
		dodge = (right >= left ? -1f : 1f) * Math.Clamp( 1.5f - ahead, 0.4f, 1f );
		slow = ahead < 0.45f && MathF.Max( right, left ) < 0.8f;
	}

	/// Not at the wheel any more: thrown out of it, or shot.
	void Lost( GameObject thief )
	{
		if ( Taken ) return;
		var name = DriverName;
		var place = driver.IsValid() ? driver.WorldPosition : WorldPosition;
		Taken = true;
		DriverName = "";
		if ( boat.IsValid() ) boat.Orders = null;
		if ( thief.IsValid() ) MapWanted.Commit( thief, name == "cop" ? Crime.HitCop : Crime.StealCar );
		if ( string.IsNullOrEmpty( name ) || Scene.GetAllComponents<MapPeds>().FirstOrDefault() is not { } crowd ) return;
		var side = WorldRotation.Left.WithZ( 0 ).Normal;
		if ( crowd.Make( name, place + Vector3.Up * 30f ) is { } ped ) ped.Overboard( (body.IsValid() ? body.Velocity * 0.6f : Vector3.Zero) + side * 190f + Vector3.Up * 210f );
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || Taken || sea is null || damage.Tags?.Has( "impact" ) == true || damage.Damage <= 0f ) return;
		if ( damage.Tags?.Has( "explosion" ) == true ) health -= damage.Damage * 1.5f;
		else if ( driver.IsValid() )
		{
			// The boat takes no harm from a bullet, but they do if it goes through where they are.
			var middle = driver.WorldPosition + Vector3.Up * 46f;
			var way = (damage.Position - damage.Origin).Normal;
			var nearest = damage.Origin + way * MathF.Max( 0f, (middle - damage.Origin).Dot( way ) );
			if ( (nearest - middle).WithZ( (nearest.z - middle.z) * 0.6f ).Length < 17f )
			{
				health -= damage.Damage * 1.5f;
				Everyone.See( Sight.Blood, middle, way, 1 );
			}
		}
		if ( health <= 0f ) Lost( null );
		else Panic( damage.Origin );
	}
}

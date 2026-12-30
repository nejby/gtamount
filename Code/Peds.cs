using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// The people on the streets around the players: made on the game's pavement paths a little way off,
/// out of sight where possible, who's there by zone and time of day; gone again once they're far
/// behind. The host's, for everyone.
[Title( "GTA III People" ), Category( "GTA III" ), Icon( "groups" )]
public sealed class MapPeds : Component
{
	const float Metre = DffModelLoader.Scale;

	/// The most people about at once. 0 for empty streets.
	[ConVar( "gta3_peds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: people on the streets, for everyone; the host's to set" )]
	public static bool PedsOn { get; set; } = true;

	[ConVar( "gta3_peds_max", Help = "How many people walk the streets around you (0 for none)" )]
	public static int MaxPeds { get; set; } = 40;

	/// How far off they appear, and how far off they go, metres.
	[Property] public float SpawnNear { get; set; } = 35f;
	[Property] public float SpawnFar { get; set; } = 85f;
	[Property] public float RemoveDistance { get; set; } = 110f;

	/// The most people about in all, however many are playing.
	const int MostPeds = 110;

	/// A car slower than this only nudges people, inches a second.
	const float KnockSpeed = 110f;

	/// Slower than this a car only shoves them out of the way.
	const float ShoveSpeed = 170f;

	PedData data;
	readonly List<Ped> peds = new();
	readonly List<(Rigidbody Body, BBox Box, Vector3 Velocity, bool Calm)> moving = new();
	TimeSince sinceSpawn;
	readonly Dictionary<Guid, (float When, List<int> Nodes)> nearby = new();
	int turn, whose;
	bool tried;

	internal PedData Data => data;
	public IReadOnlyList<Ped> People => peds;

	protected override void OnStart()
	{
		if ( GTA3Mount.Current is null )
		{
			// Joining an editor that has recompiled the mount since it was started loads a second copy of this code, which the mount isn't in.
			Log.Warning( "GTA III: the mount's code was loaded twice, so people, drivers and car sounds are missing here. Restart the editor that's hosting, then join again." );
			Enabled = false;
			return;
		}
		// Those who join a game haven't loaded the scene themselves.
		GTA3Mount.Current.MakeReady();
		GameObject.Components.GetOrCreate<MapWanted>().Crowd = this;
	}

	/// The paths, once this is the host's computer: from the start, or when the one before it has gone.
	bool Ready()
	{
		if ( tried ) return data is not null;
		tried = true;
		// The last host's people have nobody to tell them what to do any more.
		foreach ( var ped in Scene.GetAllComponents<Ped>().ToArray() ) ped.GameObject.Destroy();
		try { data = GTA3Mount.Current?.Peds; }
		catch ( Exception e ) { Log.Warning( $"GTA III people: {e.Message}" ); }
		if ( data is { Nodes.Count: 0 } ) data = null;
		return data is not null;
	}

	/// The game's own walking map (for its NPCs) is the host's business: the host moves everybody. If it's on, whoever
	/// joins would first build one of the whole city, and that's minutes of "Loading Snapshot" with the game frozen.
	protected override void OnEnabled()
	{
		if ( Networking.IsActive && !Networking.IsHost ) Scene.NavMesh.IsEnabled = false;
	}

	protected override void OnDisabled() => Clear();

	/// How many there are to be around each player.
	static int Most => PedsOn ? MaxPeds : 0;

	/// Sends everyone away.
	public void Clear()
	{
		foreach ( var ped in peds ) if ( ped.IsValid() ) ped.GameObject.Destroy();
		peds.Clear();
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !Ready() ) return;
		if ( !PedsOn ) { if ( peds.Count > 0 ) Clear(); return; }
		var viewers = Viewers.Of( Scene );
		if ( viewers.Count == 0 ) return;

		for ( int i = peds.Count - 1; i >= 0; i-- )
		{
			var ped = peds[i];
			bool gone = !ped.IsValid();
			if ( !gone && (Viewers.Distance( Scene, ped.WorldPosition ) > RemoveDistance * Metre || ped.Finished) )
			{
				ped.GameObject.Destroy();
				gone = true;
			}
			if ( gone ) peds.RemoveAt( i );
		}

		// Each player in turn: whether there are enough about where they are.
		var viewer = viewers[whose++ % viewers.Count];
		if ( peds.Count < MostPeds && sinceSpawn > (viewer.Age < 6f ? 0.05f : 0.25f) / viewers.Count && Around( viewer ) < Wanted( viewer ) )
		{
			sinceSpawn = 0;
			Spawn( viewer );
		}
		if ( turn % 10 == 0 )
		{
			// One too many, for everybody who's near them. Whoever's busy with a player stays, unless the streets are to be empty.
			var full = viewers.Where( v => Around( v ) > Wanted( v ) + 4 ).ToList();
			int extra = Most <= 0 ? peds.Count - 1 : full.Count == 0 ? -1 : peds.FindIndex( p => !p.Busy && viewers.All( v => full.Contains( v ) || !Near( v, p ) ) );
			if ( extra >= 0 )
			{
				peds[extra].GameObject.Destroy();
				peds.RemoveAt( extra );
			}
		}
		turn++;
		if ( peds.Count == 0 ) return;

		FindMoving();
		for ( int i = 0; i < peds.Count; i++ )
		{
			var ped = peds[i];
			if ( ped.OnFeet || ped.Leaping ) Meet( ped );
			ped.Tick( Time.Delta, (turn + i) % (ped.Busy ? 4 : 12) == 0 );
		}
	}

	static bool Day => MapLights.Now is >= 7f and < 20f;

	bool Near( Viewer viewer, Ped ped ) => (ped.WorldPosition - viewer.Eye).Length < RemoveDistance * Metre;

	int Around( Viewer viewer )
	{
		int count = 0;
		foreach ( var ped in peds ) if ( ped.IsValid() && Near( viewer, ped ) ) count++;
		return count;
	}

	int Wanted( Viewer viewer )
	{
		int wanted = Math.Min( Most, 100 );
		if ( wanted > 0 && data.ZoneAt( viewer.Eye / Metre ) is { } zone ) wanted = Math.Max( 1, (int)(wanted * Math.Clamp( zone.Density[Day ? 1 : 0] / 15f, 0.6f, 1.5f )) );
		// From the harbour there's only the street past its gate for them all to be on.
		if ( wanted > 1 && data.ZoneAt( viewer.Eye / Metre )?.Name == "PORT_E" ) wanted /= 2;
		return Math.Max( wanted, 0 );
	}

	/// Whether somebody can't come into being there: too close to a player, or in plain view of one, but at a
	/// distance. The streets round someone who's only just got there are filled anyhow.
	bool Watched( Vector3 at )
	{
		foreach ( var viewer in Viewers.Of( Scene ) )
		{
			bool early = viewer.Age < 4f;
			float distance = (at - viewer.Eye).Length / Metre;
			if ( distance < SpawnNear * (early ? 0.4f : 1f) ) return true;
			if ( !early && distance < SpawnFar * 0.6f && viewer.Facing( at, 0.45f ) && Clear( viewer.Eye, at + Vector3.Up * 50f ) ) return true;
		}
		return false;
	}

	void Spawn( Viewer viewer )
	{
		var eye = viewer.Eye;
		if ( !nearby.TryGetValue( viewer.Id, out var known ) || Time.Now - known.When > 1f )
		{
			known = (Time.Now, known.Nodes ?? new List<int>());
			known.Nodes.Clear();
			var here = eye / Metre;
			for ( int i = 0; i < data.Nodes.Count; i++ )
				if ( data.Links[i].Count > 0 && data.Nodes[i].DistanceSquared( here ) < (SpawnFar + 15f) * (SpawnFar + 15f) ) known.Nodes.Add( i );
			nearby[viewer.Id] = known;
		}
		if ( known.Nodes.Count == 0 ) return;
		for ( int attempt = 0; attempt < 24; attempt++ )
		{
			int node = Random.Shared.FromList( known.Nodes );
			var links = data.Links[node];
			int next = Random.Shared.FromList( links );
			var at = Vector3.Lerp( data.Nodes[node], data.Nodes[next], Random.Shared.Float( 0.05f, 0.95f ) ) * Metre;
			float distance = (at - eye).Length / Metre;
			if ( distance > SpawnFar || MathF.Abs( at.z - eye.z ) > 40f * Metre || Watched( at ) ) continue;
			if ( peds.Any( p => p.IsValid() && (p.WorldPosition - at).Length < 1.5f * Metre ) ) continue;
			if ( Ped.Ground( Scene, at + Vector3.Up * 30f ) is not { } ground ) continue;

			if ( data.Someone( data.ZoneAt( at / Metre ), Day ) is { } who ) Make( who, node, next, ground );
			return;
		}
	}

	bool Clear( Vector3 from, Vector3 to ) => !Scene.Trace.Ray( from, to ).WithoutTags( "player", "trigger", "water", Ped.Tag ).IgnoreDynamic().Run().Hit;

	internal Ped Make( PedDefinition who, int from, int to, Vector3 at )
	{
		if ( !PedsOn || GTA3Mount.Current?.PedModel( who.Name ) is not { } loader ) return null;
		var go = new GameObject( true, who.Name );
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( Ped.Tag );
		go.WorldPosition = at;
		var ped = go.Components.Create<Ped>();
		ped.Start( this, loader, from, to );
		if ( Networking.IsActive ) go.NetworkSpawn();
		peds.Add( ped );
		return ped;
	}

	/// Somebody by name (male02) at a place, for testing.
	public Ped Make( string name, Vector3 at )
	{
		if ( data is null || !data.Peds.TryGetValue( name, out var who ) ) return null;
		int node = Enumerable.Range( 0, data.Nodes.Count ).Where( n => data.Links[n].Count > 0 ).MinBy( n => (data.Nodes[n] * Metre - at).Length );
		return Make( who, node, data.Links[node][0], at );
	}

	/// What's moving fast enough to hurt someone.
	void FindMoving()
	{
		moving.Clear();
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
		{
			if ( !body.IsValid() || !body.Active ) continue;
			var velocity = body.Velocity;
			if ( velocity.Length < KnockSpeed || body.Tags.Has( "player" ) || (body.PhysicsBody?.Mass ?? 0f) < 40f ) continue;
			if ( body.GetComponent<ModelRenderer>()?.Model is not { } model ) continue;
			moving.Add( (body, model.Bounds, velocity, body.GetComponent<TrafficCar>() is { Calm: true }) );
		}
	}

	/// Knocks a ped over if something's about to run into them; they jump clear of it if they can.
	void Meet( Ped ped )
	{
		var middle = ped.Whereabouts + Vector3.Up * 34f;
		foreach ( var (body, box, velocity, calm) in moving )
		{
			if ( ped.JustLeft( body.GameObject ) ) continue;
			var to = middle - body.WorldPosition;
			float speed = velocity.Length;
			if ( to.Length > box.Size.Length + speed * 1.2f ) continue;

			var local = body.WorldTransform.PointToLocal( middle );
			var ahead = body.WorldRotation.Inverse * velocity * (Time.Delta * 2f);
			var reach = new BBox( Vector3.Min( box.Mins, box.Mins + ahead ) - 9f, Vector3.Max( box.Maxs, box.Maxs + ahead ) + 9f );
			reach.Mins.z -= 30f;
			reach.Maxs.z += 20f;
			if ( reach.Contains( local ) )
			{
				if ( speed < ShoveSpeed )
				{
					if ( ped.Leaping ) continue;
					var side = body.WorldRotation.Left * (local.y >= box.Center.y ? 1f : -1f);
					ped.Dodge( side, body.WorldPosition, sure: true );
					continue;
				}
				var driver = Culprit.Of( body.GameObject );
				if ( driver.IsValid() ) MapWanted.Commit( driver, ped.Who.Police ? Crime.RunOverCop : Crime.RunOverPed, ped.GameObject );
				ped.Knock( velocity, body.WorldPosition, driver );
				body.Velocity *= 0.97f;
				return;
			}

			if ( ped.Leaping ) continue;
			// Coming this way? Ordinary traffic only matters to someone right in front of it.
			var course = velocity.WithZ( 0 ).Normal;
			float before = to.Dot( course ), beside = to.WithZ( 0 ).Dot( course.Cross( Vector3.Up ) );
			float half = box.Size.y * 0.5f, off = MathF.Abs( beside ), seconds = (before - box.Size.x * 0.5f) / speed;
			if ( before > 0 && seconds < (calm ? 0.9f : 2f) && off < half + (calm ? 2f : 0.5f * Metre) )
			{
				var aside = course.Cross( Vector3.Up ) * (beside >= 0 ? 1f : -1f);
				bool horn = body.GetComponent<CarSounds>() is { Honking: true };
				if ( seconds > 1f )
				{
					// Still some way off, but it's a player, and they've seen it. Most wait and see.
					if ( speed > 5f * Metre && (horn || to.Dot( ped.WorldRotation.Forward ) < 0f) ) ped.Dodge( aside, body.WorldPosition, unmoved: 0.7f );
					continue;
				}
				// The police don't care to be driven at.
				if ( !calm && ped.Who.Police && speed > 8f * Metre && Culprit.Of( body.GameObject ) is { } wild && Culprit.IsPlayer( wild ) ) MapWanted.Commit( wild, Crime.Reckless, ped.GameObject );
				bool leap = speed > 15f * Metre ? off <= half + 0.1f * Metre : speed > 5f * Metre && off <= half - 0.5f * Metre;
				ped.Evade( aside, body.GameObject, leap, horn );
			}
		}
	}

	/// Someone's been set upon: their own gang, or the rest of the police, near enough to see it join in.
	internal void Alert( Ped victim, GameObject enemy, float distance = 28f )
	{
		if ( victim.Who.Gang < 0 && !victim.Who.Police ) return;
		foreach ( var ped in peds )
			if ( ped != victim && ped.IsValid() && ped.OnFeet && ped.Who.Type == victim.Who.Type && ped.GameObject != enemy && (ped.WorldPosition - victim.WorldPosition).Length < distance * Metre )
				ped.Fight( enemy );
	}

	/// How far off a shot is anything to anybody, metres: as the game has it.
	const float ShotHeard = 60f, BlastHeard = 60f;

	/// A shot, for all those within hearing whose kind minds guns (data/ped.dat), and the drivers. The police go
	/// after a player who fired it, if they see them and anybody's wanted for anything.
	internal void Gunfire( Vector3 at, GameObject shooter )
	{
		// A policeman who's near enough doesn't like the look of it.
		if ( Culprit.IsPlayer( shooter ) ) MapWanted.Commit( shooter, Crime.Shot );
		foreach ( var ped in peds )
		{
			if ( !ped.IsValid() || ped.Dead || ped.Fighting || ped.GameObject == shooter ) continue;
			float distance = (ped.WorldPosition - at).Length / Metre;
			if ( distance > ShotHeard || !data.Behaviour.Minds( ped.Who.Type, "GUN" ) ) continue;
			ped.Alarm( Danger.Shot, at, shooter );
		}
		foreach ( var traffic in Scene.GetAllComponents<MapTraffic>() ) traffic.Gunfire( at, shooter );
		foreach ( var sea in Scene.GetAllComponents<MapBoats>() ) sea.Frighten( at, 45f );
	}

	Vector3 lastBlast;
	float lastBlastAt = -10f;

	/// Something's blown up. Told by everything it hurts, so the same one counts once.
	internal void Explosion( Vector3 at )
	{
		if ( !Networking.IsHost || data is null || Time.Now < lastBlastAt + 0.5f && (at - lastBlast).Length < 6f * Metre ) return;
		lastBlast = at;
		lastBlastAt = Time.Now;
		foreach ( var ped in peds )
			if ( ped.IsValid() && !ped.Dead && !ped.Fighting && (ped.WorldPosition - at).Length < BlastHeard * Metre && data.Behaviour.Minds( ped.Who.Type, "EXPLOSION" ) )
				ped.Alarm( Danger.Blast, at, null );
		foreach ( var traffic in Scene.GetAllComponents<MapTraffic>() ) traffic.Frighten( at, 60f );
		foreach ( var sea in Scene.GetAllComponents<MapBoats>() ) sea.Frighten( at, 120f );
	}

	/// Someone new on the pavement so far from a place, out of everyone's sight if it can be helped.
	internal Ped MakeAround( string name, Vector3 eye, float near, float far )
	{
		if ( data is null || !data.Peds.TryGetValue( name, out var who ) ) return null;
		var places = Enumerable.Range( 0, data.Nodes.Count ).Where( n => data.Links[n].Count > 0 && (data.Nodes[n] * Metre - eye).Length is var d && d > near * Metre && d < far * Metre ).ToList();
		for ( int attempt = 0; attempt < 12 && places.Count > 0; attempt++ )
		{
			int node = Random.Shared.FromList( places );
			var at = data.Nodes[node] * Metre;
			if ( attempt < 8 && Viewers.Of( Scene ).Any( v => v.Facing( at ) && Clear( v.Eye, at + Vector3.Up * 50f ) ) ) continue;
			if ( Ped.Ground( Scene, at + Vector3.Up * 30f ) is not { } ground ) continue;
			return Make( who, node, data.Links[node][0], ground );
		}
		return null;
	}

	/// The nearest piece of pavement to a place: a node, and one it leads to.
	internal (int From, int To) Pavement( Vector3 at, int except = -1 )
	{
		var here = at / Metre;
		// The nearest few, and of those the first that's not behind a wall.
		Span<int> best = stackalloc int[6];
		Span<float> nearest = stackalloc float[6];
		best.Fill( 0 );
		nearest.Fill( float.MaxValue );
		for ( int i = 0; i < data.Nodes.Count; i++ )
		{
			if ( data.Links[i].Count == 0 || i == except ) continue;
			float d = data.Nodes[i].DistanceSquared( here );
			if ( d >= nearest[5] ) continue;
			int at_ = 5;
			for ( ; at_ > 0 && nearest[at_ - 1] > d; at_-- ) (nearest[at_], best[at_]) = (nearest[at_ - 1], best[at_ - 1]);
			(nearest[at_], best[at_]) = (d, i);
		}
		int chosen = best[0];
		foreach ( int node in best )
			if ( Clear( at + Vector3.Up * 40f, data.Nodes[node] * Metre + Vector3.Up * 40f ) ) { chosen = node; break; }
		return (data.Links[chosen][0], chosen);
	}
}

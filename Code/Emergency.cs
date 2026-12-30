using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;

namespace GTA3;

/// What a car from the emergency services has been sent out for: where, and what its crew does there.
sealed class Callout
{
	public enum Kind { Chase, Ambulance, Fire }

	public Kind For;

	/// Where to, inches; null once there's nothing left to do.
	public Func<Vector3?> Where;
	public Ped Patient;

	/// The player it's after.
	public GameObject Suspect;
	public CarBody Blaze;

	/// How far each node of the roads is from it by road, metres, as of when it was last worked out.
	public float[] Distances;
	public Vector3 WorkedOutFor;
	public TimeSince Since = 100f;

	/// The nearest the roads come to it, inches.
	public Vector3 Nearest;

	/// How near is near enough to stop and get out, metres.
	public float Near => For == Kind.Chase ? 12f : 13f;
}

/// Sends out the police, ambulances and fire engines.
public sealed partial class MapTraffic
{
	/// The game's rules. An ambulance is only sent once two people lie dead, one at a time and half a minute after the
	/// last at the soonest; a fire engine once there are three fires. Neither comes to anyone with four stars. They're
	/// made 120 metres off, with all that way to drive.
	const float AmbulanceEvery = 30f, EngineEvery = 35f;
	const int BodiesForAmbulance = 2, FiresForEngine = 3;

	/// Nobody's dead before they've finished falling, seconds.
	const float Falling = 2f;

	/// How far from their car a crew goes for the next one, metres: medics, and firemen, who go to any fire there is.
	internal const float NextBody = 30f, NextFire = 70f;

	/// How far off those sent for start, metres: from the last only if there's no road before.
	const float ComeFrom = 105f, ComeFromBest = 150f, ComeFromMost = 200f;

	/// How many police cars are after someone.
	internal int Chasing( GameObject suspect ) => cars.Count( c => c.IsValid() && !c.Taken && c.Mission is { For: Callout.Kind.Chase } on && on.Suspect == suspect );

	TimeSince sinceCallouts, sincePolice = 20f, sinceAmbulance = 30f, sinceEngine = 35f;
	bool summoning;

	void UpdateCallouts()
	{
		if ( sinceCallouts < 0.7f || summoning || MaxCars <= 0 ) return;
		sinceCallouts = 0;

		// The police: whatever patrol cars are about, and more.
		foreach ( var suspect in MapWanted.Suspects )
		{
			int chasing = 0;
			foreach ( var car in cars )
			{
				if ( !car.IsValid() || car.Taken ) continue;
				if ( car.Mission is { For: Callout.Kind.Chase } on ) { if ( on.Suspect == suspect ) chasing++; continue; }
				// One that's passing has to have noticed.
				if ( car.Mission is null && car.IsPolice && MapWanted.WantedFor( suspect ) > 2f && (car.WorldPosition - suspect.WorldPosition).Length < 45f * Metre && chasing < Math.Max( 1, MapWanted.CarsWanted( suspect ) ) ) { car.Send( Chase( suspect ) ); chasing++; }
			}
			if ( chasing < MapWanted.CarsWanted( suspect ) && (suspect.Parent.IsValid() && suspect.Parent != Scene || !MapWanted.EnoughAfter( suspect )) && sincePolice > (MapWanted.LevelOf( suspect ) switch { >= 4 => 2f, 3 => 5f, _ => 8f }) )
			{
				sincePolice = 0;
				// The game's: SWAT now and then with four stars, and only the FBI, then only the army, after that.
				var (car, driver) = MapWanted.LevelOf( suspect ) switch
				{
					// Lorries and tanks, half and half.
					6 => (Random.Shared.Float() < 0.5f ? "rhino" : "barracks", "army"),
					5 => ("fbicar", "fbi"),
					4 when Random.Shared.Float() < 0.25f => ("enforcer", "swat"),
					_ => ("police", "cop"),
				};
				_ = Summon( car, driver, Chase( suspect ) );
				return;
			}
		}

		// The rest is work on foot.
		if ( !MapPeds.PedsOn ) return;

		// People lying in the street.
		if ( sinceAmbulance > AmbulanceEvery && !cars.Any( c => c.IsValid() && c.Mission is { For: Callout.Kind.Ambulance } ) )
		{
			var lying = Scene.GetAllComponents<MapPeds>().SelectMany( c => c.People ).Where( p => p.IsValid() && p.Dead && !p.Headless && !p.Attended && p.DeadFor > Falling ).ToList();
			foreach ( var viewer in Viewers.Of( Scene ) )
			{
				if ( MapWanted.LevelOf( viewer.Player ) > 3 ) continue;
				var bodies = lying.Where( p => (p.WorldPosition - viewer.Eye).Length < 80f * Metre ).OrderBy( p => (p.WorldPosition - viewer.Eye).LengthSquared ).ToList();
				if ( bodies.Count < BodiesForAmbulance ) continue;
				sinceAmbulance = 0;
				bodies[0].Attended = true;
				// The rest are seen to after.
				foreach ( var body in bodies ) body.Wait( 100f );
				var call = new Callout { For = Callout.Kind.Ambulance, Patient = bodies[0] };
				call.Where = () => call.Patient.IsValid() && call.Patient.Dead ? call.Patient.WorldPosition : null;
				_ = Summon( "ambulan", "medic", call );
				return;
			}
		}

		// Cars on fire.
		if ( sinceEngine > EngineEvery && !cars.Any( c => c.IsValid() && c.Mission is { For: Callout.Kind.Fire } ) )
		{
			var fires = Scene.GetAllComponents<CarBody>().Where( b => b.OnFire ).ToList();
			if ( fires.Count < FiresForEngine ) return;
			foreach ( var viewer in Viewers.Of( Scene ) )
			{
				if ( MapWanted.LevelOf( viewer.Player ) > 3 ) continue;
				var near = fires.Where( b => (b.WorldPosition - viewer.Eye).Length < 90f * Metre ).OrderBy( b => (b.WorldPosition - viewer.Eye).LengthSquared ).ToList();
				// Those that haven't gone up yet soon will have.
				if ( near.Count < FiresForEngine || near.Find( b => b.Exploded ) is not { } first ) continue;
				sinceEngine = 0;
				foreach ( var body in near ) body.KeepBurning( 95f );
				var call = new Callout { For = Callout.Kind.Fire, Blaze = first };
				call.Where = () => call.Blaze.IsValid() && !call.Blaze.Doused ? call.Blaze.WorldPosition : null;
				_ = Summon( "firetruk", "fireman", call );
				return;
			}
		}
	}

	static Callout Chase( GameObject suspect ) => new() { For = Callout.Kind.Chase, Suspect = suspect, Where = () => MapWanted.LevelOf( suspect ) > 0 ? suspect.WorldPosition : null };

	/// For testing: what came of the last one.
	internal string LastSummon = "";

	/// A car made for a callout, on a road out of sight that leads there.
	async Task Summon( string name, string driver, Callout callout )
	{
		summoning = true;
		try
		{
			if ( callout.Where() is not { } goal || Viewers.Nearest( Scene, goal ) is not { } viewer || GTA3Mount.Current is not { } host ) return;
			if ( host.CarPrefab( name ) is not { } path || roads.Models.Find( m => m.Car.Name == name )?.Car is not { } car ) return;
			var prefab = ResourceLibrary.Get<PrefabFile>( path ) ?? await ResourceLibrary.LoadAsync<PrefabFile>( path );
			if ( prefab is null || !this.IsValid() || !Active || !TrafficOn ) return;
			// Off the main thread: it goes over all the city's roads.
			var found = await GameTask.RunInThreadAsync( () => WorkOut( goal ) );
			if ( !this.IsValid() || !Active || !TrafficOn ) return;
			Take( callout, goal, found );

			var eye = viewer.Eye;
			var starts = Enumerable.Range( 0, roads.Nodes.Count ).Where( n => callout.Distances[n] is > ComeFrom and < 700f && (roads.Nodes[n] * Metre - eye).Length is var d && d > ComeFrom * Metre && d < ComeFromMost * Metre ).ToList();
			var best = starts.Where( n => (roads.Nodes[n] * Metre - eye).Length < ComeFromBest * Metre ).ToList();
			if ( best.Count > 3 ) starts = best;
			LastSummon = $"{name}: {starts.Count} starts";
			for ( int attempt = 0; attempt < 20 && starts.Count > 0; attempt++ )
			{
				int from = Random.Shared.FromList( starts );
				var ways = roads.Links[from].Where( l => l.Lanes > 0 && callout.Distances[l.To] < callout.Distances[from] ).ToList();
				if ( ways.Count == 0 ) continue;
				var way = ways.MinBy( l => callout.Distances[l.To] );
				int lane = Random.Shared.Next( way.Lanes );
				var direction = (roads.Nodes[way.To] - roads.Nodes[from]).Normal;
				var place = (Vector3.Lerp( roads.Nodes[from], roads.Nodes[way.To], 0.3f ) + direction.Cross( Vector3.Up ).Normal * TrafficCar.LaneOffset( way, lane )) * Metre;
				if ( !Spaced( place ) ) { LastSummon = $"{name}: {starts.Count} starts, no room"; continue; }
				if ( attempt < 14 && Watched( place, 30f, 135f ) ) { LastSummon = $"{name}: {starts.Count} starts, watched"; continue; }
				var hit = Scene.Trace.Ray( place + Vector3.Up * 60f, place + Vector3.Down * 100f ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().Run();
				if ( !hit.Hit || hit.StartedSolid || hit.Normal.z < 0.6f ) continue;
				Make( prefab, car, driver, hit.HitPosition, from, way, lane, 0.3f )?.Send( callout );
				LastSummon = $"{name}: sent";
				return;
			}
		}
		catch ( Exception e ) { Log.Warning( $"GTA III emergency services: {e.Message}\n{e.StackTrace}" ); }
		finally { summoning = false; }
	}

	/// Works out how far every node is from a place, the way the roads run.
	internal void Route( Callout callout, Vector3 goal ) => Take( callout, goal, WorkOut( goal ) );

	void Take( Callout callout, Vector3 goal, (float[] Distances, int Start) found )
	{
		callout.WorkedOutFor = goal;
		callout.Since = 0;
		callout.Distances = found.Distances;
		callout.Nearest = roads.Nodes[found.Start] * Metre;
	}

	/// How far every node is, and which is the nearest to the place. Any thread.
	(float[] Distances, int Start) WorkOut( Vector3 goal )
	{
		var distances = new float[roads.Nodes.Count];
		Array.Fill( distances, float.MaxValue );
		var queue = new PriorityQueue<int, float>();
		var here = goal / Metre;
		int start = 0;
		float nearest = float.MaxValue;
		for ( int n = 0; n < distances.Length; n++ )
		{
			float d = roads.Nodes[n].DistanceSquared( here );
			if ( d >= nearest ) continue;
			foreach ( var link in roads.Links[n] ) if ( link.Back > 0 ) { (nearest, start) = (d, n); break; }
		}
		distances[start] = 0f;
		queue.Enqueue( start, 0f );
		while ( queue.TryDequeue( out int node, out float so_far ) )
		{
			if ( so_far > distances[node] ) continue;
			// Backwards: from the nodes that have a lane to this one.
			foreach ( var link in roads.Links[node] )
			{
				if ( link.Back <= 0 ) continue;
				float d = so_far + roads.Nodes[node].Distance( roads.Nodes[link.To] );
				if ( d >= distances[link.To] ) continue;
				distances[link.To] = d;
				queue.Enqueue( link.To, d );
			}
		}
		return (distances, start);
	}
}

/// Driving to a callout, and what's done there.
public sealed partial class TrafficCar
{
	internal Callout Mission { get; private set; }

	/// Standing with its crew out.
	bool parked;
	float parkedAt, tendedSince, standing;
	readonly List<Ped> crew = new();
	int backIn;

	/// Three tank crews in ten stay in it, whatever happens.
	bool? staysIn;

	/// How many it's come with, driver and all.
	static int CrewOf( string car, int stars ) => car switch
	{
		"police" or "barracks" => stars > 1 ? 2 : 1,
		"fbicar" or "enforcer" => 4,
		_ => 2,
	};

	/// Whether those in the back get out at the back.
	bool Van => shell.IsValid() && shell.Car is "enforcer" or "barracks";

	internal bool IsPolice => shell.IsValid() && shell.Car == "police";

	internal void Send( Callout callout )
	{
		Mission = callout;
		// The game's 25, in metres a second.
		cruise = 20.8f;
		closing = false;
		slowFor = 0f;
		if ( Mates == 0 && shell.IsValid() ) Mates = CrewOf( shell.Car, MapWanted.LevelOf( callout.Suspect ) ) - 1;
		if ( sounds.IsValid() ) sounds.Siren = callout.For != Callout.Kind.Chase || MapWanted.LevelOf( callout.Suspect ) > 1;
		if ( callout.Distances is null && callout.Where() is { } goal ) traffic.Route( callout, goal );
		Rejoin();
	}

	void StandDown()
	{
		Mission = null;
		parked = false;
		cruise = Random.Shared.Float( 9.5f, 12.5f );
		if ( sounds.IsValid() ) sounds.Siren = false;
	}

	/// On a callout: whether to be standing still. Keeps the way there up to date, and lets the crew out.
	bool Attend( float speed, float dt )
	{
		if ( Mission is not { } mission ) return false;
		var goal = mission.Where();
		if ( parked )
		{
			Tended( goal );
			return true;
		}
		if ( goal is not { } where ) { StandDown(); Rejoin(); return false; }
		if ( mission.Since > 3f && (where - mission.WorkedOutFor).Length > 25f * Metre )
		{
			traffic.Route( mission, where );
			if ( !deadEnd ) Replan(); else Rejoin();
		}

		float distance = (where - WorldPosition).WithZ( 0 ).Length / Metre;
		standing = MathF.Abs( speed ) < 0.8f ? standing + dt : 0f;
		// Whoever's in a car is driven after; otherwise near enough is there, or as near as the road goes.
		bool driving = Riding || mission.For == Callout.Kind.Chase && MapWanted.IsBusted( mission.Suspect );
		bool there = distance < mission.Near + halfLength / Metre * 0.5f || distance < AsNear && ToNearest( mission ) < 14f || distance < (mission.For == Callout.Kind.Chase ? HeldUp : 70f) && (waiting > 4f || standing > 4f) || distance < 45f && (stuck > 1.5f || waiting > 2.5f || deadEnd && at >= path.Count - 4);
		if ( driving || !there ) return false;
		if ( MathF.Abs( speed ) > 1.2f ) return true;
		staysIn ??= shell.IsValid() && shell.Car == "rhino" && Random.Shared.Float() < 0.3f;
		if ( staysIn == false ) GetOut( mission, where );
		return true;
	}

	/// How far they'll go on foot from where the road comes nearest, metres.
	const float AsNear = 80f;

	/// How far they'll go on foot if they're stuck in traffic, metres.
	const float HeldUp = 110f;

	/// How far it is from there, metres.
	float ToNearest( Callout mission ) => mission.Distances is null ? 1000f : (mission.Nearest - WorldPosition).WithZ( 0 ).Length / Metre;

	void GetOut( Callout mission, Vector3 where )
	{
		parked = true;
		parkedAt = tendedSince = Time.Now;
		backIn = 0;
		crew.Clear();
		if ( Scene.GetAllComponents<MapPeds>().FirstOrDefault() is not { } crowd || person is null ) return;
		int most = 1 + Mates;
		for ( int i = 0; i < most; i++ )
		{
			bool left = i % 2 == 0, behind = i > 1;
			var beside = WorldTransform.PointToWorld( behind && Van ? new Vector3( -halfLength - 30f, left ? 16f : -16f, 10f ) : new Vector3( behind ? -40f : 0f, (halfWidth + 26f) * (left ? 1f : -1f), 10f ) );
			var sitting = SeatOf( person, left, behind );
			if ( Ped.Ground( Scene, beside + Vector3.Up * 20f ) is not { } ground || crowd.Make( person.Name, sitting ) is not { } ped ) continue;
			ped.InBack = behind;
			crew.Add( ped );
			if ( !(behind && Van) && ped.GetOut( GameObject, sitting, AtDoor( "out", left ), left, () => Order( ped, left, mission, ground, where ) ) ) continue;
			ped.WorldPosition = ground;
			ped.Sit( left );
			Order( ped, left, mission, ground, where );
		}
		shell?.Open( "door_lf" );
		if ( most > 1 ) shell?.Open( "door_rf" );
		if ( most > 2 && !Van ) { shell?.Open( "door_lr" ); shell?.Open( "door_rr" ); }
		DriverName = "";
	}

	static string DoorOf( Ped ped ) => $"door_{(ped.LeftHand ? "l" : "r")}{(ped.InBack ? "r" : "f")}";

	/// What one of the crew does, once out: the first of them from the left-hand door.
	static void Order( Ped ped, bool first, Callout mission, Vector3 ground, Vector3 where )
	{
		switch ( mission.For )
		{
			case Callout.Kind.Chase: ped.Fight( mission.Suspect, 40f ); break;
			case Callout.Kind.Ambulance when !mission.Patient.IsValid(): break;
			case Callout.Kind.Ambulance when first: ped.Go( mission.Patient.WorldPosition, () => ped.Tend( mission.Patient ) ); break;
			case Callout.Kind.Ambulance: ped.Go( mission.Patient.WorldPosition + Vector3.Random.WithZ( 0 ).Normal * 1.6f * Metre, () => ped.Watch( mission.Patient.GameObject ) ); break;
			case Callout.Kind.Fire:
				var away = (ground - where).WithZ( 0 ).Normal;
				ped.Go( where + Rotation.FromYaw( first ? 25f : -25f ) * away * 5.5f * Metre, () => ped.Hose( mission.Blaze ) );
				break;
		}
	}

	/// The crew are out: once it's done they get back in and it drives off.
	void Tended( Vector3? goal )
	{
		crew.RemoveAll( p => !p.IsValid() || p.Dead );
		// One brought round: on to the next, if there is one.
		if ( goal is null && Mission.For == Callout.Kind.Ambulance && backIn == 0 && crew.Count > 0 && crew.All( p => p.OnFeet && !p.Boarding ) && Time.Now < parkedAt + 90f )
		{
			var next = Scene.GetAllComponents<MapPeds>().SelectMany( c => c.People ).Where( p => p.IsValid() && p.Dead && !p.Headless && !p.Attended && (p.WorldPosition - WorldPosition).Length < MapTraffic.NextBody * Metre ).MinBy( p => (p.WorldPosition - crew[0].WorldPosition).LengthSquared );
			if ( next is not null )
			{
				next.Attended = true;
				next.Wait( 40f );
				Mission.Patient = next;
				tendedSince = Time.Now;
				for ( int i = 0; i < crew.Count; i++ ) Order( crew[i], i == 0, Mission, next.WorldPosition, next.WorldPosition );
				return;
			}
		}
		// One out: the next, the same.
		if ( goal is null && Mission.For == Callout.Kind.Fire && backIn == 0 && crew.Count > 0 && crew.All( p => p.OnFeet && !p.Boarding ) && Time.Now < parkedAt + 90f )
		{
			var next = Scene.GetAllComponents<CarBody>().Where( b => b.Exploded && b.OnFire && (b.WorldPosition - WorldPosition).Length < MapTraffic.NextFire * Metre ).MinBy( b => (b.WorldPosition - crew[0].WorldPosition).LengthSquared );
			if ( next is not null )
			{
				Mission.Blaze = next;
				tendedSince = Time.Now;
				for ( int i = 0; i < crew.Count; i++ ) Order( crew[i], i == 0, Mission, crew[i].WorldPosition, next.WorldPosition );
				return;
			}
		}
		bool done = goal is null && Time.Now > parkedAt + 3f;
		if ( crew.Count == 0 && backIn == 0 ) { Abandon(); return; }
		if ( !done && Time.Now < tendedSince + (Mission.For == Callout.Kind.Chase ? 90f : 45f) )
		{
			// The one they were after has gone off, in a car or on foot: after them again, those who are near.
			bool off = TheirCar is { } car && car.IsValid() && (car.GetComponent<Rigidbody>()?.Velocity.Length ?? 0f) > 5f * Metre;
			if ( Mission.For != Callout.Kind.Chase || goal is not { } where || (where - WorldPosition).Length < (off ? 18f : 45f) * Metre || Time.Now < parkedAt + (off ? 2.5f : 6f) ) return;
		}
		foreach ( var ped in crew.ToList() )
		{
			if ( ped.Boarding || ped.Fighting && Mission.For != Callout.Kind.Chase ) continue;
			void In()
			{
				crew.Remove( ped );
				backIn++;
				shell?.Open( DoorOf( ped ), false );
				ped.GameObject.Destroy();
			}
			// To the door they got out of, and in.
			var sitting = SeatOf( person, ped.LeftHand, ped.InBack );
			bool tailgate = ped.InBack && Van;
			var door = tailgate ? WorldTransform.PointToWorld( new Vector3( -halfLength - 30f, 0f, 0f ) ) : sitting + WorldRotation.Left * ((ped.LeftHand ? 1f : -1f) * 34f);
			float off = (door - ped.WorldPosition).WithZ( 0 ).Length / Metre;
			if ( !tailgate && off < 1.7f && ped.Board( GameObject, sitting, AtDoor( "in", ped.LeftHand ), ped.LeftHand, In ) ) shell?.Open( DoorOf( ped ) );
			else if ( off < 1.7f || Time.Now > tendedSince + 60f && off < 6f ) In();
			else
			{
				// Round the front of it, if they're on the wrong side.
				float hand = ped.LeftHand ? 1f : -1f, corner = halfLength + 60f;
				var at_ = WorldTransform.PointToLocal( ped.WorldPosition );
				if ( !tailgate && at_.y * hand < halfWidth && at_.x > -halfLength - 60f ) door = WorldTransform.PointToWorld( at_.x < halfLength + 12f ? new Vector3( corner, MathF.Min( at_.y * hand, -halfWidth - 14f ) * hand, 0f ) : new Vector3( corner, (halfWidth + 60f) * hand, 0f ) );
				if ( off < 6f ) ped.Pass( GameObject );
				ped.Go( door, null, even: true );
			}
		}
		bool late = Time.Now > tendedSince + 70f;
		if ( crew.Count > 0 && !late || backIn == 0 ) { if ( late ) Abandon(); return; }
		// Without those who didn't make it back.
		Mates = Math.Max( 0, backIn - 1 );
		DriverName = person?.Name ?? "";
		foreach ( var door in new[] { "door_lf", "door_rf", "door_lr", "door_rr" } ) shell?.Open( door, false );
		parked = false;
		if ( done ) StandDown();
		else if ( Mission.Where() is { } next ) traffic.Route( Mission, next );
		Rejoin();
	}

	/// Left standing there, for anyone to take.
	void Abandon()
	{
		Taken = true;
		Mission = null;
		setInput( 0f, 0f, 0f, true, false );
		drive();
		DriverName = "";
	}

	/// Plans again from the end of what it's on now, the place it's going having moved.
	void Replan()
	{
		// The rest of this road is kept; what follows is chosen anew.
		if ( path.Count - at < 26 ) return;
		Rejoin();
	}
}

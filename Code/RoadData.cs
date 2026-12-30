using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox;

namespace GTA3;

/// A node of a path piece: where it is (metres), whether it's where the piece joins the next, which node of the piece it leads to (-1 none), and for such an end the lanes into the piece and out of it.
readonly record struct PathNode( bool Used, bool End, int Next, Vector3 At, int Lanes, int Back );

/// The paths in the .ide files (the pavements people walk, the roads cars drive), twelve nodes to a
/// piece of road, laid out by where the .ipl files put each piece.
static class MapPaths
{
	/// Path coordinates are in sixteenths of a metre.
	const float Unit = 1f / 16f;

	static float F( string s ) => float.Parse( s, NumberStyles.Float, CultureInfo.InvariantCulture );

	/// <param name="kind">"ped" or "car".</param>
	public static IEnumerable<List<PathNode>> Read( GTA3Mount host, string kind )
	{
		// path: "ped, model id, model name", then twelve lines: kind (0 none, 1 where it joins the next piece, 2 inside),
		// next node, crossing, x, y, z, width, and at an end how many lanes go in and come out.
		var paths = new Dictionary<string, List<PathNode>>();
		foreach ( var ide in host.DefinitionFiles )
		{
			List<PathNode> current = null;
			foreach ( var (section, f) in MapText.Lines( host.ReadText( ide ) ) )
			{
				if ( section != "path" ) continue;
				if ( f.Length < 6 )
				{
					current = null;
					if ( f.Length >= 3 && f[0].Equals( kind, StringComparison.OrdinalIgnoreCase ) )
						paths.TryAdd( f[2].ToLowerInvariant(), current = new() );
					continue;
				}
				current?.Add( new PathNode( (int)F( f[0] ) != 0, (int)F( f[0] ) == 1, (int)F( f[1] ), new Vector3( F( f[3] ), F( f[4] ), F( f[5] ) ) * Unit,
					f.Length > 7 ? (int)F( f[7] ) : 1, f.Length > 8 ? (int)F( f[8] ) : 1 ) );
			}
		}

		foreach ( var file in host.MapFiles )
			foreach ( var instance in MapText.ReadIpl( host.ReadText( file ) ) )
			{
				if ( !paths.TryGetValue( instance.Name, out var path ) ) continue;
				var rotation = new Rotation( -instance.Rotation.X, -instance.Rotation.Y, -instance.Rotation.Z, instance.Rotation.W );
				var origin = new Vector3( instance.Position.X, instance.Position.Y, instance.Position.Z );
				yield return path.Select( n => n with { At = origin + rotation * n.At, Next = n.Next < path.Count && n.Next >= 0 && path[n.Next].Used ? n.Next : -1 } ).ToList();
			}
	}

	/// Pairs each end with the nearest end of another piece, if it's near enough (metres).
	public static IEnumerable<(int From, int To)> Joins( List<Vector3> nodes, List<(int Node, int Piece)> ends, float distance )
	{
		static (int, int) Cell( Vector3 p ) => ((int)MathF.Floor( p.x / 8f ), (int)MathF.Floor( p.y / 8f ));
		var grid = ends.GroupBy( e => Cell( nodes[e.Node] ) ).ToDictionary( g => g.Key, g => g.ToList() );
		foreach ( var (node, from) in ends )
		{
			var (cx, cy) = Cell( nodes[node] );
			int best = -1;
			float nearest = distance;
			for ( int x = cx - 1; x <= cx + 1; x++ )
				for ( int y = cy - 1; y <= cy + 1; y++ )
					if ( grid.TryGetValue( (x, y), out var others ) )
						foreach ( var (other, to) in others )
							if ( to != from && nodes[other].Distance( nodes[node] ) is var d && d < nearest ) { nearest = d; best = other; }
			if ( best >= 0 ) yield return (node, best);
		}
	}
}

/// A way out of a node: where to, how many lanes go there, and how many come back.
readonly record struct RoadLink( int To, int Lanes, int Back );

/// What sort of car, and on which islands (bits: 1 Portland, 2 Staunton, 4 Shoreside), as default.ide has it.
sealed record TrafficModel( CarDefinition Car, string Class, int Frequency, int Islands );

/// The roads as a network, which junctions have traffic lights, and which cars drive where: the zone's
/// share of police, gang and each class of car, by day and by night.
sealed class RoadData
{
	/// A lane's width, metres.
	public const float Lane = 5f;

	public readonly List<Vector3> Nodes = new();
	public readonly List<List<RoadLink>> Links = new();
	public readonly List<TrafficModel> Models = new();

	/// The classes in the order the script gives a zone's shares; what's left over is taxis.
	static readonly string[] Classes = { "poorfamily", "richfamily", "executive", "worker", "special", "big" };

	/// Each gang's car: Mafia, Triads, Diablos, Yakuza, Yardies, Cartel, Hoods.
	static readonly string[] GangCars = { "mafia", "bellyup", "diablos", "yakuza", "yardie", "columb", "hoods" };

	public static RoadData Load( GTA3Mount host )
	{
		var data = new RoadData();
		data.ReadRoads( host );
		data.ReadLights( host );
		data.ReadModels( host );
		return data;
	}

	void ReadRoads( GTA3Mount host )
	{
		var raw = new List<Vector3>();
		var edges = new List<(int From, int To, int Lanes, int Back)>();
		var ends = new List<(int, int)>();
		int piece = 0;
		foreach ( var path in MapPaths.Read( host, "car" ) )
		{
			piece++;
			int first = raw.Count;
			for ( int i = 0; i < path.Count; i++ )
			{
				if ( path[i].Used && path[i].End ) ends.Add( (raw.Count, piece) );
				raw.Add( path[i].At );
			}
			foreach ( var (from, to, lanes, back) in Lanes( path ) ) edges.Add( (first + from, first + to, lanes, back) );
		}

		// Ends that meet become one node.
		var same = Enumerable.Range( 0, raw.Count ).ToArray();
		int Root( int i ) { while ( same[i] != i ) i = same[i] = same[same[i]]; return i; }
		foreach ( var (a, b) in MapPaths.Joins( raw, ends, 5f ) ) same[Root( a )] = Root( b );

		var number = new Dictionary<int, int>();
		int Node( int i )
		{
			int root = Root( i );
			if ( number.TryGetValue( root, out int n ) ) return n;
			number[root] = n = Nodes.Count;
			Nodes.Add( raw[root] );
			Links.Add( new List<RoadLink>() );
			return n;
		}
		foreach ( var (from, to, lanes, back) in edges )
		{
			int a = Node( from ), b = Node( to );
			if ( a == b || Links[a].Any( l => l.To == b ) ) continue;
			Links[a].Add( new RoadLink( b, lanes, back ) );
			Links[b].Add( new RoadLink( a, back, lanes ) );
		}

		// No entry to what the script keeps cars out of.
		var closed = host.ClosedAreas( cars: true );
		for ( int a = 0; a < Nodes.Count; a++ )
		{
			if ( !closed.Any( area => area.Contains( Nodes[a] ) ) ) continue;
			foreach ( var link in Links[a] ) Links[link.To].RemoveAll( l => l.To == a );
			Links[a].Clear();
		}

		// No entry where there'd be no way on: a one-way street's far end, a driveway.
		for ( bool more = true; more; )
		{
			more = false;
			for ( int a = 0; a < Nodes.Count; a++ )
				for ( int i = 0; i < Links[a].Count; i++ )
				{
					var link = Links[a][i];
					if ( link.Lanes == 0 || Links[link.To].Any( l => l.Lanes > 0 && l.To != a ) ) continue;
					Links[a][i] = link with { Lanes = 0 };
					int back = Links[link.To].FindIndex( l => l.To == a );
					Links[link.To][back] = Links[link.To][back] with { Back = 0 };
					more = true;
				}
		}
	}

	/// A piece's roads with their lanes. Only its ends say how many: lanes in, then lanes out. The nodes inside
	/// all have one each way, meaning nothing, so the ends' are carried in as far as the first fork.
	static List<(int From, int To, int Lanes, int Back)> Lanes( List<PathNode> path )
	{
		var roads = new List<(int From, int To, int Lanes, int Back)>();
		for ( int i = 0; i < path.Count; i++ )
			if ( path[i].Used && path[i].Next >= 0 && path[i].Next != i ) roads.Add( (i, path[i].Next, 1, 1) );

		var known = new bool[roads.Count];
		for ( int end = 0; end < path.Count; end++ )
		{
			if ( !path[end].Used || !path[end].End ) continue;
			int node = end;
			while ( true )
			{
				int road = Enumerable.Range( 0, roads.Count ).Where( r => !known[r] && (roads[r].From == node || roads[r].To == node) ).DefaultIfEmpty( -1 ).First();
				if ( road < 0 ) break;
				var (from, to, _, _) = roads[road];
				known[road] = true;
				roads[road] = from == node ? (from, to, path[end].Lanes, path[end].Back) : (from, to, path[end].Back, path[end].Lanes);
				node = from == node ? to : from;
				if ( roads.Count( r => r.From == node || r.To == node ) != 2 ) break;
			}
		}
		return roads;
	}

	/// Each traffic light hangs over one of the roads at a junction, near side or far, and that road goes by its lamps.
	/// A road without one goes by the light across the junction, if there is one straight ahead; otherwise it has none to obey.
	void ReadLights( GTA3Mount host )
	{
		var junctions = Enumerable.Range( 0, Nodes.Count ).Where( n => Links[n].Count > 2 ).ToList();
		var hung = new Dictionary<(int From, int Junction), int>();
		foreach ( var file in host.MapFiles )
			foreach ( var instance in MapText.ReadIpl( host.ReadText( file ) ) )
			{
				if ( !instance.Name.StartsWith( "trafficlight" ) ) continue;
				var at = new Vector3( instance.Position.X, instance.Position.Y, instance.Position.Z );
				var q = instance.Rotation;
				var facing = (new Rotation( -q.X, -q.Y, -q.Z, q.W ) * Vector3.Left).WithZ( 0 ).Normal;
				(int, int) best = default;
				float nearest = float.MaxValue;
				foreach ( int n in junctions )
				{
					if ( MathF.Abs( Nodes[n].z - at.z ) > 9f || (Nodes[n] - at).WithZ( 0 ).Length > 32f ) continue;
					foreach ( var link in Links[n] )
					{
						var road = (Nodes[link.To] - Nodes[n]).WithZ( 0 ).Normal;
						var away = (at - Nodes[n]).WithZ( 0 );
						float along = away.Dot( road ), aside = (away - road * along).Length;
						if ( MathF.Abs( facing.Dot( road ) ) < 0.7f || along is < 1f or > 28f || aside > 14f || along + aside >= nearest ) continue;
						nearest = along + aside;
						best = (link.To, n);
					}
				}
				if ( nearest < float.MaxValue ) hung[best] = TrafficLights.SetFor( facing );
			}

		foreach ( var ((from, junction), set) in hung )
		{
			signals[(from, junction)] = set;
			var road = (Nodes[junction] - Nodes[from]).WithZ( 0 ).Normal;
			foreach ( var link in Links[junction] )
				if ( !hung.ContainsKey( (link.To, junction) ) && (Nodes[junction] - Nodes[link.To]).WithZ( 0 ).Normal.Dot( road ) < -0.7f ) signals[(link.To, junction)] = set;
		}
	}

	readonly Dictionary<(int From, int Junction), int> signals = new();

	/// Which set of lights a driver coming this way into a junction obeys, -1 for none.
	public int SignalFor( int from, int junction ) => signals.TryGetValue( (from, junction), out int set ) ? set : -1;

	void ReadModels( GTA3Mount host )
	{
		var cars = VehicleData.ReadCars( host.ReadText( "data/default.ide" ) ).ToDictionary( c => c.Name );
		foreach ( var (section, f) in MapText.Lines( host.ReadText( "data/default.ide" ) ) )
		{
			if ( section != "cars" || f.Length < 9 || !cars.TryGetValue( f[1].ToLowerInvariant(), out var car ) || host.CarPrefab( car.Name ) is null ) continue;
			int.TryParse( f[7], out int frequency );
			if ( !int.TryParse( f[8], out int islands ) ) islands = 7;
			Models.Add( new TrafficModel( car, f[6].ToLowerInvariant(), Math.Max( 1, frequency ), islands ) );
		}
	}

	/// Those who drive cars of their own service's, as the game has it: nobody else does, nor they anybody else's. The
	/// flatbed is the army's lorry, though the game has it among the ordinary ones.
	public static string Crew( string car ) => car switch
	{
		"police" or "predator" => "cop",
		"enforcer" => "swat",
		"fbicar" => "fbi",
		"barracks" or "rhino" or "flatbed" => "army",
		"firetruk" => "fireman",
		"ambulan" => "medic",
		"taxi" or "cabbie" or "borgnine" => "taxi_d",
		_ => null,
	};

	/// A car that would be driving here, and who's driving it if it's anybody in particular.
	public (TrafficModel Model, string Driver) SomeCar( PedZone zone, bool day )
	{
		int time = day ? 1 : 0, island = zone is null ? 7 : zone.Island;
		string kind = "poorfamily";
		if ( zone is not null )
		{
			int roll = Random.Shared.Next( 1000 );
			if ( (roll -= zone.CarPolice[time]) < 0 ) return (Named( "police" ), "cop");
			for ( int g = 0; g < 7; g++ )
				if ( (roll -= zone.CarGangs[time][g]) < 0 ) return (Named( GangCars[g] ), $"gang{g * 2 + 1 + Random.Shared.Next( 2 ):00}");
			kind = "taxi";
			for ( int c = 0; c < Classes.Length; c++ )
				if ( (roll -= zone.CarClasses[time][c]) < 0 ) { kind = Classes[c]; break; }
		}

		var fits = Models.Where( m => m.Class == kind && (m.Islands & island) != 0 ).ToList();
		if ( fits.Count == 0 ) fits = Models.Where( m => m.Class == "poorfamily" ).ToList();
		if ( fits.Count == 0 ) return (null, null);
		int pick = Random.Shared.Next( fits.Sum( m => m.Frequency ) );
		foreach ( var model in fits )
			if ( (pick -= model.Frequency) < 0 ) return (model, Crew( model.Car.Name ));
		return (fits[0], Crew( fits[0].Car.Name ));
	}

	TrafficModel Named( string name ) => Models.Find( m => m.Car.Name == name );
}

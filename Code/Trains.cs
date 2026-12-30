using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox;

namespace GTA3;

using NVector3 = System.Numerics.Vector3;

/// One of the game's two railways: data/paths/tracks.dat (Portland's El) or tracks2.dat (the subway), a closed loop
/// of points, and a timetable round it. Where a train is depends on the time alone, as in the game, so every
/// computer has it in the same place without being told.
sealed class RailLine
{
	/// The game's timetable: so fast between stations, slowing over so many metres, standing for so long. The whole of
	/// it is then hurried along so that once round takes the time the game gives it.
	const float Pace = 15f, Slowing = 40f, Stop = 25f;

	/// The points lie along one rail; the train goes between the two, and so much above: metres.
	const float HalfGauge = 0.9f, Above = 0.2f;

	/// How long a train stands at a station, seconds.
	public float Stands { get; }

	readonly float acceleration;

	/// How far along each station is, metres.
	public IReadOnlyList<float> Stations { get; }

	readonly List<Vector3> points = new();
	readonly List<float> along = new();
	readonly List<(float Begins, float From, float Run)> legs = new();
	readonly float cruise;

	/// Once round: metres, and seconds.
	public float Length { get; }
	public float Period { get; }

	/// <param name="stations">How far along the track a train stops: where its first two wagons meet.</param>
	/// <param name="right">The other rail is on the right, seen from a train.</param>
	/// <param name="period">Once round, seconds.</param>
	public RailLine( string text, float[] stations, bool right, float period )
	{
		Stations = stations;
		foreach ( var line in text.Split( '\n' ).Skip( 1 ) )
		{
			var f = line.Split( new[] { ' ', '\t', '\r', ',' }, StringSplitOptions.RemoveEmptyEntries );
			if ( f.Length < 3 ) continue;
			points.Add( new Vector3( N( f[0] ), N( f[1] ), N( f[2] ) ) );
		}
		var rail = points.ToArray();
		for ( int i = 0; i < rail.Length; i++ )
		{
			var way = (rail[(i + 1) % rail.Length] - rail[i]).WithZ( 0 ).Normal;
			points[i] += new Vector3( way.y, -way.x, 0f ) * (right ? HalfGauge : -HalfGauge) + Vector3.Up * Above;
		}
		float so_far = 0f;
		for ( int i = 0; i < points.Count; i++ )
		{
			along.Add( so_far );
			so_far += (points[(i + 1) % points.Count] - points[i]).WithZ( 0 ).Length;
		}
		Length = so_far;
		float hurry = (Length / Pace + stations.Length * (Stop + 2f * Slowing / Pace)) / period;
		cruise = Pace * hurry;
		acceleration = cruise * cruise / (2f * Slowing);
		Stands = Stop / hurry;
		for ( int i = 0; i < stations.Length; i++ )
		{
			float run = stations[(i + 1) % stations.Length] - stations[i];
			if ( run <= 0f ) run += Length;
			legs.Add( (Period, stations[i], run) );
			Period += Stands + Takes( run );
		}
	}

	static float N( string s ) => float.Parse( s, CultureInfo.InvariantCulture );

	/// How fast it gets on a stretch, metres a second.
	float Fastest( float run ) => MathF.Min( cruise, MathF.Sqrt( acceleration * run ) );

	float Takes( float run )
	{
		float v = Fastest( run );
		return 2f * v / acceleration + (run - v * v / acceleration) / v;
	}

	/// How far round it is at a time, how fast it's going, how long it's been standing (-1 if it isn't) or under way (likewise), and at or since which station.
	public (float Distance, float Speed, float Standing, float Going, int Station) At( float time )
	{
		time = (time % Period + Period) % Period;
		int i = legs.Count - 1;
		while ( i > 0 && legs[i].Begins > time ) i--;
		var (begins, from, run) = legs[i];
		float t = time - begins;
		if ( t < Stands ) return (from, 0f, t, -1f, i);
		t -= Stands;
		float v = Fastest( run ), takes = Takes( run ), speeding = v / acceleration;
		if ( t < speeding ) return (from + 0.5f * acceleration * t * t, acceleration * t, -1f, t, i);
		float left = MathF.Max( 0f, takes - t );
		if ( left < speeding ) return (from + run - 0.5f * acceleration * left * left, acceleration * left, -1f, t, i);
		return (from + 0.5f * v * speeding + v * (t - speeding), v, -1f, t, i);
	}

	/// A place on the track, metres.
	public Vector3 Point( float distance )
	{
		distance = (distance % Length + Length) % Length;
		int i = along.BinarySearch( distance );
		if ( i < 0 ) i = Math.Max( 0, ~i - 1 );
		float end = i + 1 < along.Count ? along[i + 1] : Length, span = end - along[i];
		return Vector3.Lerp( points[i], points[(i + 1) % points.Count], span > 0f ? (distance - along[i]) / span : 0f );
	}

	/// Where a wagon with its middle at a place on the track is, inches: from one of its ends to the other.
	public Transform Wagon( float distance )
	{
		const float End = 10f;
		Vector3 front = Point( distance + End ), back = Point( distance - End );
		// The model faces along its second axis.
		return new Transform( (front + back) * 0.5f * DffModelLoader.Scale, Rotation.LookAt( front - back ) * Rotation.FromYaw( -90f ) );
	}
}

/// The game's trains: two on Portland's elevated line and four in the subway, stopping at every station. Their doors
/// open on the platform's side; walk in, and it takes you along. Each computer runs them for itself by the clock;
/// what they run over is the host's business.
[Title( "GTA III Trains" ), Category( "GTA III" ), Icon( "train" )]
public sealed class MapTrains : Component
{
	const float Metre = DffModelLoader.Scale;

	[ConVar( "gta3_trains", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: the trains of the elevated line and the subway, for everyone; the host's to set" )]
	public static bool TrainsOn { get; set; } = true;

	/// The stations as the game has them, metres along each track.
	static readonly float[] ElStations = { 873f, 1522f, 2481f }, SubwayStations = { 55f, 1388f, 2337f, 3989f };

	/// Once round each, seconds.
	const float ElPeriod = 131.072f, SubwayPeriod = 262.144f;

	/// From one wagon's middle to the next's, metres.
	const float WagonLength = 20f;

	/// How far a door slides, metres, and how long it takes, seconds.
	const float DoorSlide = 0.74f, DoorTime = 1f;

	/// Of the wagon, metres: its floor, half its width inside and out, and the middles of its doorways and half their width.
	const float Floor = 1.0f, Inside = 1.34f, Outside = 1.5f, HalfLength = 9.9f, HalfDoor = 0.72f;
	static readonly float[] Doorways = { -6.62f, 0f, 6.62f };

	/// Within this of someone a wagon can be stood in and walked into, metres.
	const float Solid = 90f;

	sealed class Wagon
	{
		public GameObject Body, Left, Right, Shell, Shut;
		public readonly GameObject[] Plates = new GameObject[3];
		/// There's a platform outside.
		public bool Platform;
	}

	sealed class Train
	{
		public RailLine Line;
		public float Offset;
		public Wagon[] Wagons;
		public SpotLight Lamp;
		public int Station = -1;
		public float Speed;
		public bool Open;

		/// There's somebody to announce it, and the stations they last did for, coming and going.
		public bool Announced;
		public int Coming = -1, Gone = -1;
		public readonly SfxVoice Near = new( "train_near", NearHeard, 3f ), Far = new( "train_far", FarHeard, 3f );
	}

	/// How far off the wheels, the rumble, the doors and the announcements are heard, metres, and how loud they are.
	const float NearHeard = 70f, FarHeard = 300f, DoorsHeard = 35f, VoiceHeard = 80f, Loud = 75f / 127f;

	readonly List<Train> trains = new();
	GameObject yard;

	/// The trains' own time. It's everyone's shared time, except that it never jumps: after a stutter the game only
	/// simulates a tenth of a second of what was missed, and a train that leapt ahead would leave whoever's in it behind.
	float clock = float.MinValue;
	/// How much faster or slower they run to get back to the shared time, and how far off it they start over, seconds.
	const float CatchUp = 0.2f, StartOver = 15f;
	TimeSince sinceHit = 10f;

	/// For testing: each train's place, metres, its speed, and how long it's been standing.
	internal IEnumerable<string> Report()
	{
		foreach ( var t in trains )
		{
			var (distance, speed, standing, _, station) = t.Line.At( clock + t.Offset );
			var at = t.Line.Point( distance );
			yield return $"{at.x:0},{at.y:0},{at.z:0.0} {speed:0.0} m/s station {station} standing {standing:0.0}, next stop in {NextStop( t ):0} s";
		}
	}

	float NextStop( Train t )
	{
		for ( float s = 0f; s < t.Line.Period; s += 0.5f ) if ( t.Line.At( clock + t.Offset + s ).Standing >= 0f ) return s;
		return -1f;
	}

	protected override void OnDisabled() => Clear();

	void Clear()
	{
		foreach ( var t in trains ) { t.Near.Stop(); t.Far.Stop(); }
		trains.Clear();
		yard?.Destroy();
		yard = null;
	}

	void Build()
	{
		if ( GTA3Mount.Current is not { } host || Scene.IsEditor ) return;
		yard = new GameObject( GameObject, true, "Yard" );
		yard.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		try
		{
			AddLine( host, new RailLine( host.ReadText( "data/paths/tracks.dat" ), ElStations, true, ElPeriod ), true, 3, 2 );
			AddLine( host, new RailLine( host.ReadText( "data/paths/tracks2.dat" ), SubwayStations, false, SubwayPeriod ), false, 2, 2, 2, 2 );
		}
		catch ( Exception e ) { Log.Warning( $"GTA III trains: {e.Message}" ); }
	}

	void AddLine( GTA3Mount host, RailLine line, bool announced, params int[] lengths )
	{
		for ( int i = 0; i < lengths.Length; i++ )
		{
			var train = new Train { Line = line, Offset = line.Period * i / lengths.Length, Announced = announced, Wagons = new Wagon[lengths[i]] };
			for ( int w = 0; w < lengths[i]; w++ ) if ( (train.Wagons[w] = MakeWagon( host )) is null ) return;
			var lamp = new GameObject( train.Wagons[0].Body, true, "lamp" );
			lamp.LocalPosition = new Vector3( 0f, 10.1f, 1.9f ) * Metre;
			lamp.LocalRotation = Rotation.FromYaw( 90f ) * Rotation.FromPitch( 6f );
			train.Lamp = lamp.Components.Create<SpotLight>();
			train.Lamp.LightColor = new Color( 1f, 0.93f, 0.78f ) * 5f;
			train.Lamp.Radius = 38f * Metre;
			train.Lamp.ConeOuter = 34f;
			train.Lamp.ConeInner = 14f;
			train.Lamp.Shadows = false;
			trains.Add( train );
		}
	}

	Wagon MakeWagon( GTA3Mount host )
	{
		Model Part( string name ) => host.FindModel( name ) is { } loader && loader.GetOrCreate() is { IsCompletedSuccessfully: true, Result: Model { MeshCount: > 0 } model } ? model : null;
		if ( Part( "train_body" ) is not { } body ) return null;

		var wagon = new Wagon { Body = new GameObject( yard, true, "train" ) };
		wagon.Body.Tags.Add( "train" );
		wagon.Body.Components.Create<ModelRenderer>().Model = body;
		GameObject Child( string name, Model model = null )
		{
			var go = new GameObject( wagon.Body, true, name );
			if ( model is not null ) go.Components.Create<ModelRenderer>().Model = model;
			return go;
		}
		wagon.Left = Child( "door_a", Part( "train_door_a" ) );
		wagon.Right = Child( "door_b", Part( "train_door_b" ) );

		static void Box( GameObject on, Vector3 from, Vector3 to )
		{
			var box = on.Components.Create<BoxCollider>();
			box.Center = (from + to) * 0.5f * Metre;
			box.Scale = (to - from) * Metre;
		}
		wagon.Shell = Child( "shell" );
		wagon.Shell.Enabled = false;
		Box( wagon.Shell, new Vector3( -Outside, -HalfLength, Floor - 0.7f ), new Vector3( Outside, HalfLength, Floor ) );
		Box( wagon.Shell, new Vector3( -Outside, -HalfLength, 3.4f ), new Vector3( Outside, HalfLength, 3.6f ) );
		Box( wagon.Shell, new Vector3( Inside, -HalfLength, Floor ), new Vector3( Outside, HalfLength, 3.4f ) );
		Box( wagon.Shell, new Vector3( -Outside, -HalfLength, Floor ), new Vector3( Outside, -HalfLength + 0.2f, 3.4f ) );
		Box( wagon.Shell, new Vector3( -Outside, HalfLength - 0.2f, Floor ), new Vector3( Outside, HalfLength, 3.4f ) );
		// The wall on the platforms' side, between the doorways and over them.
		float at = -HalfLength;
		foreach ( float door in Doorways )
		{
			Box( wagon.Shell, new Vector3( -Outside, at, Floor ), new Vector3( -Inside, door - HalfDoor, 3.4f ) );
			Box( wagon.Shell, new Vector3( -Outside, door - HalfDoor, 3.08f ), new Vector3( -Inside, door + HalfDoor, 3.4f ) );
			at = door + HalfDoor;
		}
		Box( wagon.Shell, new Vector3( -Outside, at, Floor ), new Vector3( -Inside, HalfLength, 3.4f ) );

		wagon.Shut = Child( "shut" );
		wagon.Shut.Enabled = false;
		foreach ( float door in Doorways ) Box( wagon.Shut, new Vector3( -Outside, door - HalfDoor, Floor ), new Vector3( -Inside, door + HalfDoor, 3.08f ) );

		for ( int i = 0; i < 3; i++ )
		{
			// Where there's too much of nothing between the platform and the train, a step comes out over it.
			var plate = wagon.Plates[i] = Child( "step" );
			plate.LocalPosition = new Vector3( -Outside, Doorways[i], Floor ) * Metre;
			var slab = plate.Components.Create<ModelRenderer>();
			slab.Model = Model.Cube;
			slab.Tint = new Color( 0.16f, 0.16f, 0.17f );
			plate.Components.Create<BoxCollider>().Scale = Vector3.One * 50f;
			plate.Enabled = false;
		}
		return wagon;
	}

	/// How far out from the train's side the platform begins at a doorway, metres; null if there's none.
	float? PlatformAt( Transform wagon, float door )
	{
		for ( float out_ = Outside; out_ < 3.9f; out_ += 0.1f )
		{
			var from = wagon.PointToWorld( new Vector3( -out_, door, Floor + 1.4f ) * Metre );
			var hit = Scene.Trace.Ray( from, from + Vector3.Down * 1.75f * Metre ).IgnoreDynamic().WithoutTags( "player", "trigger", "water", "train", Ped.Tag ).Run();
			if ( hit.Hit && !hit.StartedSolid && hit.Normal.z > 0.7f ) return out_;
		}
		return null;
	}

	protected override void OnFixedUpdate()
	{
		if ( !TrainsOn ) { if ( yard is not null ) Clear(); return; }
		if ( yard is null ) Build();
		float behind = Time.Now - clock - Time.Delta;
		clock = MathF.Abs( behind ) > StartOver ? Time.Now : clock + Time.Delta + Math.Clamp( behind, -CatchUp * Time.Delta, CatchUp * Time.Delta );

		var me = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );
		// Whoever's sitting in something goes with that.
		if ( me.IsValid() && me.GameObject.Parent.IsValid() && me.GameObject.Parent != Scene ) me = null;
		Vector3? eye = Scene.Camera?.WorldPosition;
		foreach ( var train in trains ) Run( train, me, eye );
	}

	void Run( Train train, PlayerController me, Vector3? eye )
	{
		var (distance, speed, standing, going, station) = train.Line.At( clock + train.Offset );
		train.Speed = speed;
		bool arrived = standing >= 0f && train.Station != station;
		train.Station = standing >= 0f ? station : -1;
		// They open as it stops, and only begin to shut as it goes.
		float open = Math.Clamp( standing >= 0f ? standing / DoorTime : 1f - going / DoorTime, 0f, 1f );
		if ( train.Open != standing >= 0f )
		{
			train.Open = standing >= 0f;
			foreach ( var wagon in train.Wagons ) if ( wagon.Body.IsValid() ) Sfx.Play( "air_brakes", wagon.Body.WorldPosition + Vector3.Up * 2f * Metre, Random.Shared.Float( 70f, 90f ) / 127f, Random.Shared.Float( 0.95f, 1.05f ), DoorsHeard );
		}
		if ( train.Announced && going >= 0f ) Announce( train, distance, station );
		for ( int i = 0; i < train.Wagons.Length; i++ )
		{
			var wagon = train.Wagons[i];
			if ( !wagon.Body.IsValid() ) return;
			var was = wagon.Body.WorldTransform;
			var now = train.Line.Wagon( distance + (0.5f - i) * WagonLength );
			if ( me.IsValid() && speed > 0f ) Turn( me, was, now );
			wagon.Body.WorldTransform = now;

			bool near = eye is { } from && (from - now.Position).Length < Solid * Metre || Networking.IsHost && Viewers.Distance( Scene, now.Position ) < Solid * Metre;
			if ( wagon.Shell.Enabled != near ) wagon.Shell.Enabled = near;
			if ( arrived || near && standing >= 0f && standing < DoorTime ) Reach( wagon, now );

			float slide = open;
			wagon.Left.LocalPosition = Vector3.Left * -slide * DoorSlide * Metre;
			wagon.Right.LocalPosition = Vector3.Left * slide * DoorSlide * Metre;
			bool shut = near && slide < 0.6f;
			if ( wagon.Shut.Enabled != shut ) wagon.Shut.Enabled = shut;
			foreach ( var plate in wagon.Plates )
			{
				bool there = standing >= 0f && slide > 0f && plate.LocalScale.x > 0.05f;
				if ( plate.Enabled != there ) plate.Enabled = there;
			}
		}
		if ( Networking.IsHost && speed > 4f ) RunOver( train.Wagons[0].Body.WorldTransform, speed );
	}

	/// The voice at a station: a train's a hundred metres off, or has just left.
	static void Announce( Train train, float distance, int station )
	{
		var stations = train.Line.Stations;
		int next = (station + 1) % stations.Count;
		void Say( int at ) => Sfx.Play( "train_station_announce", (train.Line.Point( stations[at] ) + Vector3.Up * 3f) * Metre, 1f, 1f, VoiceHeard );
		float left = stations[next] - distance;
		if ( left < 0f ) left += train.Line.Length;
		if ( left < 100f && train.Coming != next ) { train.Coming = next; Say( next ); }
		if ( distance - stations[station] is >= 0f and < 10f && train.Gone != station ) { train.Gone = station; Say( station ); }
	}

	/// Finds the platform outside a wagon's doors, and sets the steps to reach it.
	void Reach( Wagon wagon, Transform now )
	{
		wagon.Platform = PlatformAt( now, Doorways[1] ) is not null;
		for ( int i = 0; i < 3; i++ )
		{
			float gap = (PlatformAt( now, Doorways[i] ) ?? Outside) - Outside;
			float width = gap > 0.45f ? gap + 0.25f : 0f;
			// The cube's 50 inches across.
			wagon.Plates[i].LocalScale = new Vector3( width, HalfDoor * 2f, 0.05f ) * Metre / 50f;
			wagon.Plates[i].LocalPosition = new Vector3( -Outside - width * 0.5f + 0.05f, Doorways[i], Floor - 0.02f ) * Metre;
		}
	}

	/// Turns someone standing in a wagon as it turns. Its moving floor takes them along by itself.
	static void Turn( PlayerController me, Transform was, Transform now )
	{
		var at = was.PointToLocal( me.WorldPosition ) / Metre;
		if ( MathF.Abs( at.x ) > Outside || MathF.Abs( at.y ) > HalfLength + 0.3f || at.z < Floor - 0.5f || at.z > 3.2f ) return;
		float turn = Rotation.Difference( was.Rotation, now.Rotation ).Yaw();
		me.EyeAngles = me.EyeAngles with { yaw = me.EyeAngles.yaw + turn };
	}

	/// Whoever's on the track in front of it.
	void RunOver( Transform lead, float speed )
	{
		if ( Viewers.Distance( Scene, lead.Position ) > 130f * Metre ) return;
		var way = lead.Rotation.Left * speed * Metre;
		bool Struck( Vector3 at )
		{
			var there = lead.PointToLocal( at ) / Metre;
			return MathF.Abs( there.x ) < 1.7f && there.y > 9.6f && there.y < 10.6f + speed * 0.05f && there.z > -1.6f && there.z < 3f;
		}
		foreach ( var viewer in Viewers.Of( Scene ) )
		{
			if ( !viewer.Player.IsValid() || sinceHit < 0.5f || !Struck( viewer.Player.WorldPosition ) || viewer.Player.GetComponentInParent<IDamageable>() is not { } victim ) continue;
			sinceHit = 0f;
			var info = new DamageInfo( 500f, GameObject, GameObject ) { Origin = lead.Position, Position = viewer.Player.WorldPosition + Vector3.Up * 40f };
			info.Tags.Add( "vehicle" );
			victim.OnDamage( info );
			Everyone.Hear( Sfx.Take( "col_ped", 5 ), viewer.Player.WorldPosition, 1f, 1f, 60f );
		}
		foreach ( var crowd in Scene.GetAllComponents<MapPeds>() )
			foreach ( var ped in crowd.People )
				if ( ped.IsValid() && Struck( ped.WorldPosition ) ) ped.Knock( way, lead.Position );
	}

	protected override void OnUpdate()
	{
		if ( Scene.Camera is not { } camera ) return;
		var ear = camera.WorldPosition;
		foreach ( var train in trains )
		{
			var nearest = train.Wagons.Where( w => w.Body.IsValid() ).Select( w => w.Body.WorldPosition ).OrderBy( p => (p - ear).LengthSquared ).FirstOrDefault();
			float distance = (nearest - ear).Length / Metre, pace = Loud * Math.Clamp( train.Speed / 12.24f, 0f, 1f );
			train.Near.Update( nearest, distance < NearHeard ? pace : 0f );
			// The rumble's the leading wagon's.
			var lead = train.Wagons[0].Body.IsValid() ? train.Wagons[0].Body.WorldPosition : nearest;
			train.Far.Update( lead, (lead - ear).Length < FarHeard * Metre ? pace : 0f );
			if ( train.Lamp.IsValid() && train.Lamp.Enabled != distance < 160f ) train.Lamp.Enabled = distance < 160f;
		}
	}
}

/// Mends where pieces of the game's own map don't quite meet.
static class MapSeams
{
	/// The two halves of the Callahan Bridge are the same models turned round, and lean away from each other where they
	/// meet, leaving a wedge open under the tower; the pipes along its sides stop five metres short of each other
	/// there. Both are brought up to the middle. The outer ends stop some millimetres short of the roads, a hairline of
	/// sea across the lanes: they reach three centimetres into those. Metres, in the models' own space, any thread.
	public static void Mend( string model, List<DffMesh> meshes, List<ColShape> collision )
	{
		if ( model is "nbbridgerda" or "nbbridgerdb" )
		{
			static NVector3 Meet( NVector3 v ) => v.X < -86.6f ? new NVector3( -86.876f, v.Y, v.Z ) : v.X is > 86.1f and < 86.5f ? new NVector3( v.X + 0.03f, v.Y, v.Z ) : v;
			foreach ( var mesh in meshes ) for ( int i = 0; i < mesh.Positions.Length; i++ ) mesh.Positions[i] = Meet( mesh.Positions[i] );
			foreach ( var shape in collision ) for ( int i = 0; i < (shape.Vertices?.Count ?? 0); i++ ) shape.Vertices[i] = Meet( shape.Vertices[i] );
		}
		else if ( model == "com_roadkb23" )
		{
			// The bridge's kerb dips ten centimetres here and Staunton's road doesn't: one triangle slopes down to it,
			// reaching far enough onto the bridge not to look like a slit.
			var dip = new NVector3( 123.65f, 7.331f, 7.675f );
			foreach ( var mesh in meshes )
			{
				int At( float x, float y, float z, int t ) => Enumerable.Range( t, 3 ).Select( i => mesh.Indices[i] ).FirstOrDefault( i => (mesh.Positions[i] - new NVector3( x, y, z )).Length() < 0.02f, -1 );
				for ( int t = 0; t + 2 < mesh.Indices.Length; t += 3 )
				{
					int a = At( 123.017f, 5.632f, 7.662f, t ), c = At( 122.921f, 10.469f, 7.866f, t ), b = mesh.Positions.Length;
					if ( a < 0 || c < 0 ) continue;
					mesh.Positions = mesh.Positions.Append( dip ).ToArray();
					if ( mesh.Normals?.Length == b ) mesh.Normals = mesh.Normals.Append( mesh.Normals[a] ).ToArray();
					if ( mesh.Uvs?.Length == b )
					{
						// The pattern runs on from the triangle it borders.
						int d = Enumerable.Range( t, 3 ).Select( i => mesh.Indices[i] ).First( i => i != a && i != c );
						NVector3 p = mesh.Positions[a], u = mesh.Positions[c] - p, v = mesh.Positions[d] - p, q = dip - p;
						float all = u.X * v.Y - u.Y * v.X, along = (q.X * v.Y - q.Y * v.X) / all, across = (u.X * q.Y - u.Y * q.X) / all;
						mesh.Uvs = mesh.Uvs.Append( mesh.Uvs[a] + (mesh.Uvs[c] - mesh.Uvs[a]) * along + (mesh.Uvs[d] - mesh.Uvs[a]) * across ).ToArray();
					}
					if ( mesh.Colours?.Length == b ) mesh.Colours = mesh.Colours.Append( mesh.Colours[a] ).ToArray();
					// Facing the way its neighbour does: the edge they share runs the other way round. (A second side would shade the first.)
					bool runs = Enumerable.Range( 0, 3 ).Any( i => mesh.Indices[t + i] == a && mesh.Indices[t + (i + 1) % 3] == c );
					mesh.Indices = mesh.Indices.Concat( runs ? new[] { c, a, b } : new[] { a, c, b } ).ToArray();
					if ( mesh.TriangleMaterials is { } of ) mesh.TriangleMaterials = of.Append( of[t / 3] ).ToArray();
					break;
				}
			}
		}
		else if ( model == "nbbridgcabls01" )
		{
			// They're 1.3 m out of line too: half of it from each side.
			const float End = -85.7f, Further = 4.78f, Over = 0.65f;
			foreach ( var mesh in meshes )
				for ( int i = 0; i < mesh.Positions.Length; i++ )
				{
					var v = mesh.Positions[i];
					if ( v.X > End || v.Z > -20f ) continue;
					mesh.Positions[i] = new NVector3( v.X - Further, v.Y - Over, v.Z );
					// The pattern runs on at the same size.
					if ( mesh.Uvs is { } uvs && i < uvs.Length ) uvs[i] *= new System.Numerics.Vector2( 1f, 1f + Further / 46.9f );
				}
		}
	}
}

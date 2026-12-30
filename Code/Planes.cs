using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

using NVector3 = System.Numerics.Vector3;

/// One of the planes that fly over the city, as a model: the "dead" Dodo, wings and all, or the airliner.
sealed class PlaneModelLoader : ResourceLoader<GTA3Mount>
{
	public const string Body = "body", Propeller = "propeller";

	readonly CarDefinition plane;
	readonly string part;

	/// Its named places: the lights on its wings and tail. Metres.
	public Dictionary<string, NVector3> Places => places ??= Dff.FramePositions( Host.FindModel( plane.Name ).ReadData() );
	Dictionary<string, NVector3> places;

	/// The Dodo's propeller and what it turns round; null for none.
	public NVector3? Hub { get; private set; }

	public PlaneModelLoader( CarDefinition plane, string part = Body )
	{
		this.plane = plane;
		this.part = part;
	}

	/// The Dodo's propeller is part of its body, and stands still in the game. Here it's taken out to be turned: whatever
	/// hangs together at the very front, and is flat.
	NVector3? Split( List<DffMesh> pieces, bool keep )
	{
		if ( plane.Name != "deaddodo" ) return null;
		var low = new NVector3( float.MaxValue );
		var high = new NVector3( float.MinValue );
		foreach ( var mesh in pieces )
		{
			static (int, int, int) At( NVector3 v ) => ((int)MathF.Round( v.X * 200f ), (int)MathF.Round( v.Y * 200f ), (int)MathF.Round( v.Z * 200f ));
			var parent = new Dictionary<(int, int, int), (int, int, int)>();
			(int, int, int) Root( (int, int, int) a ) { while ( parent.TryGetValue( a, out var up ) && up != a ) a = up; return a; }
			for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
			{
				var a = Root( At( mesh.Positions[mesh.Indices[i]] ) );
				parent.TryAdd( a, a );
				for ( int k = 1; k < 3; k++ ) parent[Root( At( mesh.Positions[mesh.Indices[i + k]] ) )] = a;
			}
			var blades = mesh.Positions.GroupBy( p => Root( At( p ) ) ).Where( g => g.Min( p => p.Y ) > 2.7f && g.Max( p => p.Y ) - g.Min( p => p.Y ) < 0.6f
				&& MathF.Max( g.Max( p => p.X ) - g.Min( p => p.X ), g.Max( p => p.Z ) - g.Min( p => p.Z ) ) > 0.7f ).Select( g => g.Key ).ToHashSet();
			var kept = new List<int>();
			for ( int t = 0; t < mesh.Indices.Length / 3; t++ )
			{
				bool blade = blades.Contains( Root( At( mesh.Positions[mesh.Indices[t * 3]] ) ) );
				if ( blade ) for ( int k = 0; k < 3; k++ ) { var p = mesh.Positions[mesh.Indices[t * 3 + k]]; low = NVector3.Min( low, p ); high = NVector3.Max( high, p ); }
				if ( blade == keep ) kept.Add( t );
			}
			var materials = mesh.TriangleMaterials;
			mesh.Indices = kept.SelectMany( t => new[] { mesh.Indices[t * 3], mesh.Indices[t * 3 + 1], mesh.Indices[t * 3 + 2] } ).ToArray();
			mesh.TriangleMaterials = kept.Select( t => t < materials.Length ? materials[t] : 0 ).ToArray();
		}
		return low.X < high.X ? (low + high) * 0.5f : null;
	}

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		var maker = new CarModelLoader( plane );
		var pieces = Dff.Read( Host.FindModel( plane.Name ).ReadData() );
		var points = pieces.SelectMany( m => m.Positions ).ToList();
		Hub = Split( pieces, part == Propeller );
		var middle = part == Propeller ? Hub ?? default : default;
		var meshes = pieces.SelectMany( m => maker.CreateMeshes( Host, m, Host.TxdOf( plane.Name ), Host.CarPaintOf( plane.Name ), 0, p => CarModelLoader.ToSbox( p - middle ), CarModelLoader.Direction ) ).ToArray();
		builder.AddBone( "root", Vector3.Zero, Rotation.Identity, null );
		if ( meshes.Length > 0 ) builder.AddMeshes( meshes );

		// To be hit by a rocket: its body, and a wing on each side.
		if ( part == Propeller ) return builder.Create();
		float half = points.Count > 0 ? points.Max( p => p.X ) * 0.17f : 0f;
		foreach ( var part in new[] { points.Where( p => MathF.Abs( p.X ) <= half ), points.Where( p => p.X > half ), points.Where( p => p.X < -half ) } )
		{
			var hull = CarModelLoader.HullPoints( part.Select( CarModelLoader.ToSbox ).ToList() );
			if ( hull.Count >= 4 ) builder.AddCollisionHull( hull );
		}
		return builder.Create();
	}
}

/// A line planes fly along, round and round (data/paths/flight.dat): places by how far along it they are. Metres.
sealed class FlightLine
{
	readonly List<Vector3> points = new();
	readonly List<float> along = new();
	bool[] ground;

	public float Length { get; }

	public FlightLine( string text )
	{
		foreach ( var line in text.Split( '\n' ).Skip( 1 ) )
		{
			var f = line.Split( new[] { ' ', '\t', '\r', ',' }, StringSplitOptions.RemoveEmptyEntries );
			if ( f.Length >= 3 ) points.Add( new Vector3( N( f[0] ), N( f[1] ), N( f[2] ) ) );
		}
		// Along the ground: how much they climb doesn't count.
		float so_far = 0f;
		for ( int i = 0; i < points.Count; i++ )
		{
			along.Add( so_far );
			so_far += (points[(i + 1) % points.Count] - points[i]).WithZ( 0 ).Length;
		}
		Length = so_far;
		ground = new bool[points.Count];
	}

	static float N( string s ) => float.Parse( s, System.Globalization.CultureInfo.InvariantCulture );

	/// Finds what of it is on the ground, sets it down on that, and says where it leaves it and where it comes down again.
	public (float Takeoff, float Landing) Land( Scene scene )
	{
		const float Metre = DffModelLoader.Scale;
		for ( int i = 0; i < points.Count; i++ )
		{
			if ( points[i].z > 12f ) continue;
			// It lies a hair under the runway where it's on it.
			var hit = scene.Trace.Ray( points[i].WithZ( points[i].z + 6f ) * Metre, points[i].WithZ( points[i].z - 0.4f ) * Metre ).WithoutTags( "player", "trigger", "water", "debris", "train", Ped.Tag ).IgnoreDynamic().Run();
			ground[i] = hit.Hit && !hit.StartedSolid;
			if ( ground[i] ) points[i] = points[i].WithZ( hit.HitPosition.z / Metre );
		}
		int off = 0;
		while ( off < points.Count && points[off].z < 12f ) off++;
		int on = off;
		while ( on < points.Count && points[on].z > 12f ) on++;
		if ( off == 0 || on >= points.Count ) return (Length * 0.1f, Length * 0.9f);
		int up = off, down = on;
		while ( up > 1 && !ground[up - 1] ) up--;
		while ( down < points.Count - 1 && !ground[down] ) down++;
		return (along[up], along[down]);
	}

	int Segment( ref float distance )
	{
		distance = (distance % Length + Length) % Length;
		int i = along.BinarySearch( distance );
		return i >= 0 ? i : ~i - 1;
	}

	public Vector3 Point( float distance )
	{
		int i = Segment( ref distance ), next = (i + 1) % points.Count;
		float long_ = (i + 1 < points.Count ? along[i + 1] : Length) - along[i];
		return Vector3.Lerp( points[i], points[next], long_ > 0.001f ? (distance - along[i]) / long_ : 0f );
	}

	/// Where a plane is, inches: between a point behind it and one ahead, as much above, its nose up by so much. It leans into
	/// its turns by how far the line bends further on.
	public Transform Place( float distance, float half, float further, float above, float nose = 0f )
	{
		Vector3 rear = Point( distance - half ), front = Point( distance + half );
		var forward = (front - rear).Normal;
		if ( nose != 0f ) forward = (forward + Vector3.Up * 0.4f * nose).Normal;
		var right = forward.Cross( Vector3.Up );
		float at = distance - half;
		int i = Segment( ref at );
		if ( !(ground[i] && ground[(i + 1) % points.Count]) ) right.z += 3f * forward.Cross( (Point( distance + half + further ) - rear).Normal ).z;
		right = right.Normal;
		return new Transform( ((rear + front) * 0.5f + Vector3.Up * above) * DffModelLoader.Scale, Rotation.LookAt( forward, right.Cross( forward ) ) );
	}
}

/// The planes over Liberty City, as the game flies them: three Dodos round the islands, and three airliners that take off
/// from Francis International, go round and land again. Each computer flies them for itself by everyone's clock. A rocket brings one down.
[Title( "GTA III Planes" ), Category( "GTA III" ), Icon( "flight" )]
public sealed class MapPlanes : Component
{
	const float Metre = DffModelLoader.Scale;

	[ConVar( "gta3_planes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: the Dodos and airliners that fly over the city, for everyone; the host's to set" )]
	public static bool PlanesOn { get; set; } = true;

	/// Once round, seconds, and how many there are of each.
	const float Period = 524.288f;
	const int Each = 3;

	/// An airliner's timetable before it's stretched to that: metres a second, and how long its runway is, metres.
	const float Cruise = 50f, Taxi = 5f, Run = 600f;

	/// How long one that's been shot down is missing, seconds.
	const float Missing = 150f;

	public static MapPlanes Current { get; private set; }

	sealed class Plane
	{
		public int Number;
		public bool Big;
		public GameObject Object, Propeller;
		public ModelRenderer Renderer;
		public ModelCollider Hull;
		public SpriteRenderer Left, Right, Tail;
		public float HitAt = -1f, Along;
		public int Blasts;
		public bool Gone;
		public readonly Dictionary<string, SfxVoice> Voices = new();
	}

	readonly List<Plane> planes = new();
	FlightLine round, runway;
	float takeoff, landing, wholeFlight;
	readonly List<(float Begins, float From, float Speed, float Push)> timetable = new();
	bool tried;

	/// For testing.
	internal IEnumerable<string> Report() => planes.Select( p => $"{p.Number} {p.Object?.Name} {p.Along:0} m at {(p.Object.IsValid() ? p.Object.WorldPosition / Metre : default):0}{(p.Gone ? " gone" : p.HitAt >= 0f ? " hit" : "")}" );

	protected override void OnEnabled() => Current = this;

	protected override void OnDisabled()
	{
		if ( Current == this ) Current = null;
		Clear();
	}

	void Clear()
	{
		foreach ( var plane in planes )
		{
			foreach ( var voice in plane.Voices.Values ) voice.Stop();
			plane.Object?.Destroy();
		}
		planes.Clear();
		tried = false;
	}

	void Build()
	{
		tried = true;
		if ( GTA3Mount.Current is not { } host || Scene.IsEditor ) return;
		try
		{
			round = new FlightLine( host.ReadText( "data/paths/flight2.dat" ) );
			runway = new FlightLine( host.ReadText( "data/paths/flight.dat" ) );
			(takeoff, landing) = runway.Land( Scene );
			timetable.Clear();
			float time = 0f, at = 0f;
			void Leg( float metres, float seconds, float speed, float push )
			{
				timetable.Add( (time, at, speed, push) );
				time += seconds;
				at += metres;
			}
			const float Hurry = Run / ((Cruise + Taxi) / 2f);
			Leg( takeoff - Run, (takeoff - Run) / Taxi, Taxi, 0f );
			Leg( Run, Hurry, Taxi, (Cruise * Cruise - Taxi * Taxi) / (2f * Run) );
			Leg( landing - takeoff, (landing - takeoff) / Cruise, Cruise, 0f );
			Leg( Run, Hurry, Cruise, -(Cruise * Cruise - Taxi * Taxi) / (2f * Run) );
			Leg( runway.Length - at, (runway.Length - at) / Taxi, Taxi, 0f );
			wholeFlight = time;

			for ( int i = 0; i < Each * 2; i++ )
			{
				bool big = i >= Each;
				var name = big ? "airtrain" : "deaddodo";
				if ( host.PlaneModel( name ) is not { } loader || Model.Load( loader.Path ) is not { IsValid: true, MeshCount: > 0 } model ) continue;
				var go = new GameObject( GameObject, true, big ? "airliner" : "Dodo" );
				go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				var plane = new Plane { Number = i, Big = big, Object = go, Renderer = go.Components.Create<ModelRenderer>(), Hull = go.Components.Create<ModelCollider>( false ) };
				plane.Renderer.Model = model;
				plane.Hull.Model = model;
				go.Components.Create<FlyingPlane>().Number = i;
				var right = loader.Places.GetValueOrDefault( "light_right" );
				plane.Right = Light( go, right );
				plane.Left = Light( go, right with { X = -right.X } );
				plane.Tail = Light( go, loader.Places.GetValueOrDefault( "light_tailplane" ) );
				if ( !big ) Seat( host, go );
				if ( loader.Hub is { } hub && host.PlaneModel( $"{name}_{PlaneModelLoader.Propeller}" ) is { } blades )
				{
					plane.Propeller = new GameObject( go, true, "propeller" );
					plane.Propeller.LocalPosition = CarModelLoader.ToSbox( hub );
					plane.Propeller.Components.Create<ModelRenderer>().Model = Model.Load( blades.Path );
				}
				planes.Add( plane );
			}
		}
		catch ( Exception e ) { Log.Warning( $"GTA III planes: {e.Message}" ); }
	}

	static SpriteRenderer Light( GameObject on, NVector3 at )
	{
		var go = new GameObject( on, false, "light" );
		go.LocalPosition = CarModelLoader.ToSbox( at );
		var glow = go.Components.Create<SpriteRenderer>();
		if ( GTA3Mount.Current?.EffectTexture( "coronastar" ) is { IsValid: true } picture ) glow.Sprite = Sprite.FromTexture( picture );
		glow.Additive = true;
		glow.Lighting = false;
		glow.Shadows = false;
		glow.Billboard = SpriteRenderer.BillboardMode.Always;
		glow.FogStrength = 0f;
		return glow;
	}

	/// Somebody at the stick: the Dodo you can drive has a seat, and is the same but for the wings.
	static void Seat( GTA3Mount host, GameObject plane )
	{
		if ( host.PedModel( Random.Shared.FromArray( new[] { "male02", "male03", "worker1", "b_man1" } ) ) is not { } person ) return;
		var go = new GameObject( plane, true, "pilot" );
		go.LocalPosition = CarModelLoader.ToSbox( new NVector3( -0.32f, 0f, -0.08f ) ) + Vector3.Down * person.Middle;
		var renderer = go.Components.Create<SkinnedModelRenderer>();
		renderer.UseAnimGraph = false;
		renderer.Model = Model.Load( person.Path );
		renderer.Sequence.Name = "drive";
		renderer.Sequence.Looping = true;
	}

	/// How far along its line an airliner is so long after setting off, and how fast it's going, metres a second.
	(float Along, float Speed) Flight( float time )
	{
		float stretch = wholeFlight / Period, t = time * stretch;
		int leg = timetable.FindLastIndex( l => l.Begins <= t );
		var (begins, from, speed, push) = timetable[Math.Max( leg, 0 )];
		t -= begins;
		return (from + (speed + 0.5f * push * t) * t, (speed + push * t) * stretch);
	}

	protected override void OnUpdate()
	{
		if ( !PlanesOn ) { if ( planes.Count > 0 ) Clear(); return; }
		if ( !tried ) { if ( Time.Now < 3f ) return; Build(); }
		if ( planes.Count == 0 || Scene.Camera is not { } camera ) return;
		var eye = camera.View.Position;
		foreach ( var plane in planes )
		{
			if ( !plane.Object.IsValid() ) continue;
			float time = (Time.Now + Period / Each * (plane.Number % Each)) % Period;
			float speed = Cruise, was = plane.Along;
			if ( plane.Big )
			{
				(plane.Along, speed) = Flight( time );
				static float Near( float past, float before, float after ) => past <= 0f && past > -before ? 1f + past / before : past > 0f && past < after ? 1f - past / after : 0f;
				float nose = MathF.Max( Near( plane.Along - takeoff, 70f, 100f ), Near( plane.Along - landing, 200f, 70f ) );
				plane.Object.WorldTransform = runway.Place( plane.Along, 30f, 60f, 4.3f, nose );
			}
			else
			{
				plane.Along = time / Period * round.Length;
				plane.Object.WorldTransform = round.Place( plane.Along, 10f, 30f, 1f );
			}
			if ( plane.HitAt >= 0f ) GoDown( plane );
			if ( plane.Object.Enabled == plane.Gone ) plane.Object.Enabled = !plane.Gone;
			if ( plane.Gone ) continue;

			var at = plane.Object.WorldPosition;
			float distance = (at - eye).Length / Metre;
			bool solid = distance < 300f || Networking.IsHost && Viewers.Distance( Scene, at ) < 300f * Metre;
			if ( plane.Hull.Enabled != solid ) plane.Hull.Enabled = solid;
			if ( plane.Propeller.IsValid() ) plane.Propeller.LocalRotation = Rotation.FromRoll( Time.Now * 1900f % 360f );
			Glow( plane, eye );
			if ( plane.Big ) Roar( plane, at, distance, speed, was );
			else
			{
				Voice( plane, "cesna_idle", 200f, distance ).Update( at, distance < 200f ? 80f / 127f : 0f, 12500f / 17000f );
				Voice( plane, "cesna_rev", 90f, distance ).Update( at, distance < 90f ? 80f / 127f : 0f, 25000f / 17000f );
			}
		}
	}

	static SfxVoice Voice( Plane plane, string name, float range, float distance ) => plane.Voices.TryGetValue( name, out var voice ) ? voice : plane.Voices[name] = new SfxVoice( name, range, 3f );

	/// White lights on the wings, to be seen from in front, and a red one that blinks on the tail.
	static void Glow( Plane plane, Vector3 eye )
	{
		void Shine( SpriteRenderer light, bool on, float size, float strength, float far, Color colour )
		{
			if ( !light.IsValid() ) return;
			float distance = (light.WorldPosition - eye).Length / Metre;
			on &= distance < far;
			if ( light.GameObject.Enabled != on ) light.GameObject.Enabled = on;
			if ( !on ) return;
			light.Size = Vector2.One * size * 2.5f * Metre;
			light.Color = (colour * (strength * (1f - Math.Clamp( (distance / far - 0.7f) / 0.3f, 0f, 1f )))).WithAlpha( 1f );
		}
		float behind = (plane.Object.WorldPosition - eye).Normal.Dot( plane.Object.WorldRotation.Forward );
		Shine( plane.Left, behind < 0f, 1f - behind, 0.4f - 0.6f * behind, 240f, Color.White );
		Shine( plane.Right, behind < 0f, 1f - behind, 0.4f - 0.6f * behind, 240f, Color.White );
		Shine( plane.Tail, Time.Now % 1.024f >= 0.512f, 1f, 1f, 120f, Color.Red );
	}

	/// An airliner's five sounds, by what it's doing, as the game mixes them.
	void Roar( Plane plane, Vector3 at, float distance, float speed, float was )
	{
		// How far from taxiing to flying it is.
		float pace = Math.Clamp( (speed / 60f - 0.103344f) * 1.676f, 0f, 1f ), along = plane.Along;
		float fly = 20f, taxi = 0f, engine = 0f, whine = 0f, rumble = 0f, engineRate = 22050f, whineRate = 29500f;
		if ( along <= takeoff )
		{
			float spin = Math.Clamp( pace * 5f, 0f, 1f );
			taxi = 75f * (1f - pace);
			rumble = 127f * pace;
			engine = 127f * spin;
			engineRate = 16000f + 6050f * spin;
			whine = 18f;
			whineRate = 29500f + 14600f * spin;
		}
		else if ( along <= takeoff + 300f )
		{
			float up = (along - takeoff) / 300f;
			fly = 20f + 107f * up;
			rumble = 127f * (1f - up);
			engine = 127f;
			whine = 18f * (1f - up);
			whineRate = 44100f;
		}
		else if ( along <= landing - 350f ) { fly = 127f; engine = 63f; }
		else if ( along <= landing )
		{
			float up = (landing - along) / 350f;
			fly = 20f + 107f * up;
			taxi = 75f * (1f - up);
			engine = 127f;
			whine = 18f * (1f - up);
			whineRate = 29500f + 14600f * up;
		}
		else { taxi = 75f; engine = 127f * pace; engineRate = 16000f + 6050f * pace; whine = 18f; }

		void Say( string name, float volume, float pitch, float range ) => Voice( plane, name, range, distance ).Update( at, distance < range ? volume / 127f : 0f, pitch );
		Say( "jumbo_dist_fly", fly, 1f, 440f );
		Say( "jumbo_taxi", taxi * 0.5f, 1f, 180f );
		Say( "jumbo_engine", engine, engineRate / 22039f, 180f );
		Say( "jumbo_whine", whine, whineRate / 44100f, 170f );
		Say( "jumbo_rumble", rumble, 1f, 240f );
		if ( was < landing && along >= landing && along - landing < 50f && distance < 180f ) Sfx.Play( "jumbo_land_wheels", at + Vector3.Down * 3f * Metre, 1f, 1f, 180f );
	}

	/// A rocket's hit one. The host's.
	internal void Hit( int number )
	{
		if ( planes.Find( p => p.Number == number ) is not { HitAt: < 0f } ) return;
		if ( CitySession.Get( Scene ) is { } session ) session.PlaneHit( number );
		else Struck( number );
	}

	internal void Struck( int number )
	{
		if ( planes.Find( p => p.Number == number ) is not { HitAt: < 0f } plane ) return;
		plane.HitAt = Time.Now;
		plane.Blasts = 0;
	}

	/// Blows up along its length, burnt. There's nothing left of an airliner; what's left of a Dodo comes down. Another takes its
	/// place in a while, when nobody's near.
	void GoDown( Plane plane )
	{
		float since = Time.Now - plane.HitAt;
		if ( !plane.Gone )
		{
			if ( since > 0.8f ) Tint( plane, PlaneWreck.Burnt );
			if ( !plane.Big && since > PlaneWreck.After )
			{
				plane.Gone = true;
				foreach ( var voice in plane.Voices.Values ) voice.Stop();
				if ( Networking.IsHost ) PlaneWreck.Make( plane.Object, plane.Renderer.Model, plane.Object.WorldRotation.Forward * (round.Length / Period) * Metre );
				return;
			}
			float reach = 20f;
			while ( plane.Blasts < 7 && since > 0.55f + plane.Blasts * 0.24f )
			{
				if ( Networking.IsHost )
				{
					var at = plane.Object.WorldPosition;
					if ( plane.Blasts > 0 ) at += plane.Object.WorldRotation.Forward * Random.Shared.Float( -reach, reach ) * Metre + Vector3.Random * reach * 0.25f * Metre;
					Blast.Make( GameObject, at, 9f * Metre, 110f );
					if ( plane.Blasts == 0 ) foreach ( var crowd in Scene.GetAllComponents<MapPeds>() ) crowd.Explosion( at );
				}
				plane.Blasts++;
			}
			if ( since > 2.3f )
			{
				plane.Gone = true;
				foreach ( var voice in plane.Voices.Values ) voice.Stop();
			}
			return;
		}
		if ( since < Missing || !Networking.IsHost || Viewers.Distance( Scene, plane.Object.WorldPosition ) < 500f * Metre ) return;
		if ( CitySession.Get( Scene ) is { } session ) session.PlaneBack( plane.Number );
		else Back( plane.Number );
	}

	internal void Back( int number )
	{
		if ( planes.Find( p => p.Number == number ) is not { } plane ) return;
		plane.HitAt = -1f;
		plane.Gone = false;
		Tint( plane, Color.White );
	}

	static void Tint( Plane plane, Color colour )
	{
		foreach ( var part in plane.Object.GetComponentsInChildren<ModelRenderer>( true ) ) part.Tint = colour;
	}
}

/// What a rocket hits.
[Hide]
public sealed class FlyingPlane : Component, Component.IDamageable
{
	internal int Number;

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( Networking.IsHost && damage.Tags?.Has( "explosion" ) == true ) MapPlanes.Current?.Hit( Number );
	}
}

/// What's left of a Dodo or a police helicopter that's been shot down. In the game either's gone once it has blown up;
/// here it falls out of the sky burning, blows up again where it comes down, and lies there. The host's, for everyone.
[Hide]
public sealed class PlaneWreck : Component, Component.ICollisionListener
{
	const float Metre = DffModelLoader.Scale;

	/// How long after it's hit it blows up, seconds.
	internal const float After = 0.55f;

	/// How long it burns and smokes once it's down, and when it's cleared away once nobody's near or can see it, seconds.
	const float Fire = 25f, Smoke = 45f, Life = 120f;

	/// How many times bigger than a car's a helicopter's smoke is.
	internal const float HelicopterSmoke = 2.4f;

	/// In the water it floats for so long, and then goes under, so many metres a second.
	const float Floats = 60f, Sinks = 0.7f;

	/// When it came down, or below 0 while it's falling; and whether that was in the water, which puts it out.
	[Sync( SyncFlags.FromHost )] float DownAt { get; set; } = -1f;
	[Sync( SyncFlags.FromHost )] bool Wet { get; set; }

	/// When a helicopter blew up, below 0 for a Dodo; and whether it still had its tail.
	[Sync( SyncFlags.FromHost )] float HelicopterAt { get; set; } = -1f;
	[Sync( SyncFlags.FromHost )] bool HadTail { get; set; }

	internal static readonly Color Burnt = new( 0.07f, 0.065f, 0.06f );

	CarFire fire;
	CarSmoke smoke;
	MapWater water;
	TimeSince born = 0;
	int blasts;
	bool landed;
	float surface;

	internal static void Make( GameObject plane, Model model, Vector3 velocity ) =>
		// Over a wing, nose going down.
		Drop( plane, model, "Dodo wreck", 1200f, velocity, new Vector3( Random.Shared.Float( 0.8f, 1.6f ) * (Random.Shared.Float() < 0.5f ? -1f : 1f), 0.45f, 0f ), null );

	internal static void MakeHelicopter( GameObject craft, Model hull, Vector3 velocity, float turning, bool hadTail ) =>
		Drop( craft, hull, "Helicopter wreck", 1500f, velocity, new Vector3( Random.Shared.Float( -0.7f, 0.7f ), 0.5f, Math.Clamp( turning.DegreeToRadian(), -4f, 4f ) ), wreck =>
		{
			wreck.HelicopterAt = Time.Now;
			wreck.HadTail = hadTail;
		} );

	static void Drop( GameObject plane, Model model, string name, float mass, Vector3 velocity, Vector3 turning, Action<PlaneWreck> also )
	{
		var go = new GameObject( false, name );
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldTransform = plane.WorldTransform;
		var shell = go.AddComponent<ModelRenderer>();
		shell.Model = model;
		shell.Tint = Burnt;
		go.AddComponent<ModelCollider>().Model = model;
		var body = go.AddComponent<Rigidbody>();
		body.MassOverride = mass;
		body.EnhancedCcd = true;
		body.LinearDamping = 0.05f;
		body.AngularDamping = 0.3f;
		also?.Invoke( go.AddComponent<PlaneWreck>() );
		go.Enabled = true;
		if ( Networking.IsActive ) go.NetworkSpawn( new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host } );
		body.Velocity = velocity;
		body.AngularVelocity = plane.WorldRotation * turning;
	}

	protected override void OnStart()
	{
		// What comes off a helicopter as it blows up: every computer has its own. Not for somebody who's come since.
		if ( HelicopterAt < 0f || Time.Now - HelicopterAt > 2f ) return;
		var parts = new List<string> { ChopperModelLoader.Top, ChopperModelLoader.LeftSkid, ChopperModelLoader.RightSkid };
		if ( HadTail ) parts.AddRange( new[] { ChopperModelLoader.Boom, ChopperModelLoader.Tail } );
		var velocity = GetComponent<Rigidbody>()?.Velocity ?? Vector3.Zero;
		foreach ( var part in parts )
			PoliceHelicopter.Throw( WorldTransform.ToWorld( new Transform( CarModelLoader.ToSbox( ChopperModelLoader.Home( part ) ) ) ), WorldRotation, velocity, part );
	}

	protected override void OnDestroy()
	{
		fire?.Destroy();
		smoke?.Destroy();
	}

	// What came off it doesn't count.
	void ICollisionListener.OnCollisionStart( Collision collision ) => landed |= collision.Other.GameObject?.GetComponent<CarPiece>() is null;

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		var at = WorldPosition;
		// The rest of the game's bangs along its length, on the way down; one for a helicopter. They're not to throw it about.
		bool helicopter = HelicopterAt >= 0f;
		if ( blasts < (helicopter ? 1 : 3) && born > blasts * 0.24f )
		{
			var along = blasts == 0 ? 0f : Random.Shared.Float( -4f, 4f );
			Blast.Make( GameObject, at + WorldRotation.Forward * along * Metre, 9f * Metre, 110f, 0f );
			if ( blasts++ == 0 ) Scare( at );
		}
		if ( DownAt < 0f )
		{
			water ??= Scene.GetAllComponents<MapWater>().FirstOrDefault();
			if ( water?.LevelAt( at ) is { } level && at.z < level * Metre ) { DownAt = Time.Now; Wet = true; surface = level * Metre; Brake(); }
			else if ( landed )
			{
				DownAt = Time.Now;
				// A helicopter's mostly blown up from hitting the ground already.
				if ( !helicopter || born > 0.8f )
				{
					Blast.Make( GameObject, at, 9f * Metre, 130f, 0f );
					Scare( at );
				}
			}
		}
		if ( Wet ) Float( at, Time.Now - DownAt, Time.Delta );
		if ( Wet && at.z < surface - 15f * Metre || Viewers.DoneWith( Scene, at, DownAt < 0f ? 0f : Time.Now - DownAt, Life ) ) GameObject.Destroy();
	}

	/// The water takes the speed out of it at once: else it'd go too deep to come up again.
	void Brake()
	{
		if ( GetComponent<Rigidbody>() is { } body ) body.Velocity = body.Velocity.ClampLength( 9f * Metre );
	}

	/// The water's own push is too little for how hard it comes down, and would let it straight through.
	void Float( Vector3 at, float since, float dt )
	{
		if ( GetComponent<Rigidbody>() is not { } body ) return;
		float deep = surface - (0.35f + 0.12f * MathF.Sin( Time.Now * 1.3f )) * Metre - at.z;
		float rise = since < Floats ? Math.Clamp( deep * 1.2f, -1.5f * Metre, 3f * Metre ) : -Sinks * Metre;
		float ease = 1f - MathF.Exp( -2.5f * dt );
		body.Velocity = Vector3.Lerp( body.Velocity, new Vector3( 0f, 0f, rise ), ease );
		// It comes to lie on its belly, or its back; nose down once it goes under.
		var up = WorldRotation.Up;
		var level = (up.z < 0f ? -up : up).Cross( Vector3.Up );
		if ( since >= Floats ) level += WorldRotation.Right * (WorldRotation.Forward.z > -0.6f ? -0.25f : 0f);
		body.AngularVelocity = Vector3.Lerp( body.AngularVelocity, level * 1.5f, ease );
	}

	void Scare( Vector3 at )
	{
		foreach ( var crowd in Scene.GetAllComponents<MapPeds>() ) crowd.Explosion( at );
	}

	protected override void OnUpdate()
	{
		bool helicopter = HelicopterAt >= 0f;
		var nose = helicopter ? new Vector3( 0f, 0f, 0.6f * Metre ) : new Vector3( 1.6f * Metre, 0f, 0f );
		fire ??= new CarFire( GameObject, nose, helicopter ? 30f : 14f );
		smoke ??= new CarSmoke( GameObject, nose, helicopter ? HelicopterSmoke : 1f );
		float since = DownAt < 0f ? 0f : Time.Now - DownAt;
		fire.Update( Wet ? 0f : 1.6f * Math.Clamp( (Fire - since) / 4f, 0f, 1f ) );
		smoke.Update( since < (Wet ? 6f : Smoke), true );
	}
}

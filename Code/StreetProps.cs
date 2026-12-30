using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox;

namespace GTA3;

/// A line of data/object.dat, for things that can be moved: mass (kg), how hard a knock it takes
/// to uproot it (0: none, it stands loose), what the damage is multiplied by, and what damage does
/// (0 nothing, 1 a dented look, 50 cardboard bursts, 60 wood smashes, 70 cones, 80 a barrier arm snaps).
public sealed record ObjectData( float Mass, float Uproot, float DamageMultiplier, int Effect )
{
	/// From this mass on it's a door or a bridge, moved only by the game itself.
	const float Fixed = 9000f;

	public static Dictionary<string, ObjectData> Read( string text )
	{
		var result = new Dictionary<string, ObjectData>();
		foreach ( var raw in text.Split( '\n' ) )
		{
			var line = raw.Trim();
			int comment = line.IndexOf( ';' );
			if ( comment >= 0 ) line = line[..comment];
			if ( line.Length == 0 || line[0] == '*' ) continue;
			var f = line.Split( new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );
			if ( f.Length < 11 ) continue;
			bool F( int i, out float v ) => float.TryParse( f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v );
			if ( !F( 1, out var mass ) || !F( 6, out var uproot ) || !F( 7, out var multiplier ) || !F( 8, out var effect ) ) continue;
			var name = f[0].ToLowerInvariant();
			if ( mass >= Fixed && !Materials.IsGlass( name ) ) continue;
			result.TryAdd( name, new ObjectData( mass, uproot, multiplier, (int)effect ) );
		}
		return result;
	}
}

/// Something on the street that a car, or whoever's running, can knock over or smash: a lamp post,
/// a traffic light, a sign, a bin, a box, a shop window. It stands still, costing nothing, until
/// <see cref="StreetProps"/> finds something about to hit it. Bullets and explosions work too.
[Title( "GTA III Street Prop" ), Category( "GTA III" ), Icon( "broken_image" )]
public sealed class StreetProp : Component, Component.IDamageable
{
	/// The tag the props are found by.
	public const string Tag = "gta3prop";

	[Property] public float Mass { get; set; } = 50f;
	[Property] public float Uproot { get; set; }
	[Property] public float DamageMultiplier { get; set; } = 1f;
	[Property] public int Effect { get; set; }
	[Property] public bool Glass { get; set; }

	/// What it's made of: the game's surface number, for its sounds.
	[Property] public int Surface { get; set; }

	/// Its lamps among the map's lights (<see cref="MapLights"/>): they go out when it falls.
	[Property] public int FirstLight { get; set; }
	[Property] public int LightCount { get; set; }

	/// Which of the map's props it is: the same for every player.
	[Property] public int Number { get; set; }

	/// Knocked over, or smashed (and out of sight).
	public bool Loose { get; internal set; }
	public bool Smashed { get; internal set; }

	/// What it has of its shape besides the pole, when that's been made afresh (<see cref="PropShapes"/>).
	internal ModelCollider Top { get; set; }

	/// A window that's been hit once.
	public bool Cracked { get; internal set; }

	/// Whether it breaks to pieces rather than falling over.
	public bool Smashes => Glass || Effect is 50 or 60 or 80;

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost ) return;
		var from = (WorldPosition - damage.Origin).Normal;
		bool explosion = damage.Tags?.Has( "explosion" ) == true;
		// A window cracks at the first shot or blow, whatever it's from, and goes at the next.
		if ( Glass && !explosion && damage.Damage > 0f )
		{
			StreetProps.Current?.Strike( this, from * 120f, damage.Position );
			return;
		}
		float impulse = explosion ? damage.Damage * 8f : damage.Damage * 1.5f;
		StreetProps.Current?.Hit( this, from * (explosion ? 500f : 60f), impulse, damage.Position, 0f );
	}
}

/// Breaks the street's props (<see cref="StreetProp"/>) as things run into them. Every physics
/// tick it looks a little ahead of whatever is moving; a prop in the way is knocked loose just
/// before it's touched if the blow is hard enough by the game's own measure (mass times speed per
/// fiftieth of a second, against object.dat's uproot limit), so a car carries on through a lamp
/// post instead of stopping dead at it. Once everyone is well away, everything is put back. The host decides
/// what gives way and where it ends up; the falling itself each player's computer works out for itself.
[Title( "GTA III Street Props" ), Category( "GTA III" ), Icon( "car_crash" )]
public sealed class StreetProps : Component
{
	const float Metre = DffModelLoader.Scale;

	/// How far away, metres, and how long after being hit, seconds, a prop is put back.
	[Property] public float RestoreDistance { get; set; } = 150f;
	[Property] public float RestoreTime { get; set; } = 40f;

	/// Slower than this nothing is broken, inches a second.
	[Property] public float MinSpeed { get; set; } = 60f;

	/// A person's mass by the game; s&box's players are given far more.
	const float PersonMass = 70f;

	/// What a person can knock about easily, by the game's masses.
	const float LightProp = 50f;

	/// How hard a knock breaks a box or a window.
	const float SmashImpulse = 20f, GlassImpulse = 60f;

	/// The game's uproot limits, eased: at full strength an ordinary car needs 50 km/h for a lamp
	/// post and 65 for a traffic light; this way it's about 30 and 40.
	const float UprootScale = 0.6f;

	const int MaxPieces = 160;

	sealed class Knocked
	{
		public StreetProp Prop;
		public Transform Home;
		public float Time, Still;
		/// Where the others were last told it lies.
		public Vector3? Told;
	}

	readonly List<Knocked> fallen = new();
	readonly Dictionary<int, StreetProp> props = new();
	readonly Dictionary<Rigidbody, (Vector3 At, Vector3 Velocity)> remote = new();
	TimeSince sinceRestore, sinceRested;
	bool counted;

	internal static StreetProps Current { get; private set; }

	protected override void OnEnabled() => Current = this;

	protected override void OnFixedUpdate()
	{
		// Not when the first one's knocked over, in the middle of a crash.
		if ( !counted ) { counted = true; Find( -1 ); }
		if ( !Networking.IsHost ) return;
		foreach ( var body in Scene.GetAllComponents<Rigidbody>().ToArray() )
		{
			if ( !body.IsValid() || !body.Active ) continue;
			var velocity = body.Velocity;
			// Another player's body only shows where they are: how fast is by how far they've got.
			if ( body.IsProxy )
			{
				var was = remote.GetValueOrDefault( body, (body.WorldPosition, Vector3.Zero) );
				velocity = Vector3.Lerp( was.Item2, (body.WorldPosition - was.Item1) / MathF.Max( Time.Delta, 0.001f ), 0.4f );
				if ( velocity.Length > 4000f ) velocity = Vector3.Zero;
				remote[body] = (body.WorldPosition, velocity);
			}
			float speed = velocity.Length;
			if ( speed < MinSpeed ) continue;
			// What's already been knocked over only takes others with it while it's flying.
			// Nor do the doors and bumpers lying about after a crash: they're too light to.
			if ( speed < 250f && (body.Tags.Has( StreetProp.Tag ) || body.Tags.Has( "debris" )) ) continue;
			if ( IsNoclipping( body ) ) continue;
			Sweep( body, velocity, speed );
		}

		if ( sinceRestore > 1f )
		{
			sinceRestore = 0;
			Restore();
			foreach ( var gone in remote.Keys.Where( b => !b.IsValid() ).ToArray() ) remote.Remove( gone );
		}
		if ( sinceRested > 0.5f )
		{
			TellRested( sinceRested );
			sinceRested = 0;
		}
	}

	/// Tells the others where things have come to lie, once they do.
	void TellRested( float dt )
	{
		if ( Connection.All.Count < 2 || CitySession.Current is not { } session ) return;
		foreach ( var f in fallen )
		{
			if ( !f.Prop.IsValid() || f.Prop.Smashed || f.Prop.GetComponent<Rigidbody>() is not { } body ) continue;
			f.Still = body.Velocity.Length < 6f ? f.Still + dt : 0f;
			if ( f.Still < 0.9f || f.Told is { } told && (told - f.Prop.WorldPosition).Length < 3f ) continue;
			f.Told = f.Prop.WorldPosition;
			session.Rest( f.Prop.Number, f.Prop.WorldPosition, f.Prop.WorldRotation );
		}
	}

	StreetProp Find( int number )
	{
		if ( props.Count == 0 ) foreach ( var prop in Scene.GetAllComponents<StreetProp>() ) props.TryAdd( prop.Number, prop );
		return props.GetValueOrDefault( number ) is { } found && found.IsValid() ? found : null;
	}

	/// The host says a prop gives way.
	internal void Give( int number, bool smash, Vector3 velocity, Vector3 point, float mass )
	{
		if ( Find( number ) is not { Loose: false } prop ) return;
		if ( smash ) Smash( prop, velocity );
		else Loosen( prop, velocity, point, mass );
	}

	internal void LieAt( int number, Vector3 at, Rotation turned )
	{
		if ( Find( number ) is not { Loose: true, Smashed: false } prop ) return;
		prop.WorldPosition = at;
		prop.WorldRotation = turned;
		if ( prop.GetComponent<Rigidbody>() is not { } body ) return;
		body.Velocity = 0;
		body.AngularVelocity = 0;
	}

	/// Down since before this player came: without the noise.
	internal void Down( int number, bool smashed, Vector3 at, Rotation turned )
	{
		if ( Find( number ) is not { Loose: false } prop ) return;
		if ( smashed ) { Remember( prop ); Vanish( prop ); }
		else
		{
			Loosen( prop, Vector3.Zero, prop.WorldPosition, 0f, quiet: true );
			LieAt( number, at, turned );
		}
	}

	internal (int[], bool[], Vector3[], Rotation[]) Fallen()
	{
		var down = fallen.Where( f => f.Prop.IsValid() ).ToArray();
		return (down.Select( f => f.Prop.Number ).ToArray(), down.Select( f => f.Prop.Smashed ).ToArray(), down.Select( f => f.Prop.WorldPosition ).ToArray(), down.Select( f => f.Prop.WorldRotation ).ToArray());
	}

	internal void PutBack( int number )
	{
		if ( Find( number ) is { Cracked: true } window ) Mend( window );
		int i = fallen.FindIndex( f => f.Prop.IsValid() && f.Prop.Number == number );
		if ( i < 0 ) return;
		var f = fallen[i];
		fallen.RemoveAt( i );
		PutBack( f.Prop, f.Home );
	}

	/// Whether it's a player flying about: the tag comes a moment late, and not at all if noclip collides.
	static bool IsNoclipping( Rigidbody body ) => body.Tags.Has( "noclip" )
		|| body.Tags.Has( "player" ) && body.GetComponent<PlayerController>()?.Mode?.GetType().Name == "NoclipMoveMode";

	void Sweep( Rigidbody body, Vector3 velocity, float speed )
	{
		// A couple of ticks ahead, and never less than a few inches.
		var ahead = velocity * MathF.Max( Time.Delta * 2.5f, 6f / speed );
		var model = body.GetComponent<ModelRenderer>()?.Model;
		SceneTrace trace;
		if ( model is not null && !body.Tags.Has( "player" ) )
		{
			var box = model.Bounds;
			float scale = body.WorldScale.x;
			box = new BBox( box.Mins * scale, box.Maxs * scale );
			// Off the ground: it isn't running into what it stands on.
			box.Mins = box.Mins.WithZ( MathF.Min( box.Mins.z + 5f, box.Center.z ) );
			trace = Scene.Trace.Box( box, body.WorldPosition, body.WorldPosition + ahead ).Rotated( body.WorldRotation );
		}
		else
		{
			var bounds = body.GetWorldBounds();
			var centre = bounds.Center;
			trace = Scene.Trace.Box( bounds.Size, centre, centre + ahead );
		}

		float mass = body.Tags.Has( "player" ) ? PersonMass : body.PhysicsBody?.Mass ?? body.Mass;
		foreach ( var hit in trace.WithTag( StreetProp.Tag ).IgnoreGameObjectHierarchy( body.GameObject ).RunAll() )
		{
			if ( !hit.GameObject.IsValid() || hit.GameObject.GetComponent<StreetProp>() is not { Loose: false } prop ) continue;
			// How squarely it's hit: brushing along something doesn't break it.
			float square = hit.StartedSolid || hit.Normal.IsNearZeroLength ? 0.7f : MathF.Max( 0f, -velocity.Dot( hit.Normal ) / speed );
			if ( square < 0.1f ) continue;
			float impulse = mass * speed * square / Metre / 50f;
			// A kick does more to a cone or a sign on a stand than a shoulder does to a hydrant.
			if ( prop.Mass <= LightProp && body.Tags.Has( "player" ) ) impulse *= 3f;
			var point = hit.StartedSolid ? body.WorldPosition.WithZ( body.WorldPosition.z + 15f ) : hit.HitPosition;
			if ( !Hit( prop, velocity, impulse, point, mass ) ) continue;

			// It costs the car some of its speed, as in the game, but doesn't stop it.
			if ( !prop.Smashes && !body.Tags.Has( "player" ) )
				body.Velocity *= 1f - Math.Clamp( prop.Mass / (mass + prop.Mass) * 0.35f, 0f, 0.3f );
		}
	}

	/// Something hits a prop at a velocity (inches a second), a blow of <paramref name="impulse"/>
	/// by the game's measure. Whether it gave way.
	public bool Hit( StreetProp prop, Vector3 velocity, float impulse, Vector3 point, float mass )
	{
		if ( prop.Loose ) return false;
		if ( prop.Smashes && impulse * prop.DamageMultiplier >= (prop.Glass ? GlassImpulse : SmashImpulse) )
		{
			Tell( prop, true, velocity, point, mass );
			return true;
		}
		if ( prop.Glass || impulse < prop.Uproot * UprootScale ) return false;
		Tell( prop, false, velocity, point, mass );
		return true;
	}

	/// A window is shot at or hit with something.
	internal void Strike( StreetProp prop, Vector3 velocity, Vector3 point )
	{
		if ( prop.Loose ) return;
		if ( prop.Cracked ) Tell( prop, true, velocity, point, 0f );
		else if ( CitySession.Get( Scene ) is { } session ) session.Crack( prop.Number );
		else Crack( prop.Number );
	}

	/// The windows that are cracked, what shows it, and since when.
	readonly Dictionary<StreetProp, (GameObject Lines, float Time)> cracked = new();

	internal void Crack( int number )
	{
		if ( Find( number ) is not { Loose: false, Cracked: false } prop || prop.GetComponent<ModelRenderer>() is not { Model: { } model } ) return;
		prop.Cracked = true;
		var lines = new GameObject( prop.GameObject, true, "cracks" );
		lines.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		if ( Cracks( model.Bounds ) is { } sheet )
		{
			var renderer = lines.Components.Create<ModelRenderer>();
			renderer.Model = sheet;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		cracked[prop] = (lines, Time.Now);
		Sfx.Play( "glass_crack", prop.GetComponent<ModelRenderer>().Bounds.Center, 0.9f, Random.Shared.Float( 0.95f, 1.05f ), 60f );
	}

	void Mend( StreetProp prop )
	{
		if ( cracked.Remove( prop, out var was ) ) was.Lines?.Destroy();
		if ( prop.IsValid() ) prop.Cracked = false;
	}

	static Material cracks;

	/// The game's picture of cracks (particle.txd's wincrack_32) over a pane.
	static Model Cracks( BBox pane )
	{
		if ( cracks is not { IsValid: true } )
		{
			if ( GTA3Mount.Current?.EffectTexture( "wincrack_32" ) is not { IsValid: true } picture ) return null;
			cracks = Material.Create( "gta3_cracks", "shaders/standard.shader", true );
			cracks.Set( "Color", picture );
			cracks.Set( "Normal", Defaults.FlatNormal );
			cracks.Set( "Roughness", Defaults.Roughness );
			cracks.Set( "AmbientOcclusion", Defaults.White );
			cracks.SetFeature( "F_TRANSLUCENT", 1 );
			cracks.SetFeature( "F_RENDER_BACKFACES", 1 );
			// The picture's half see-through itself. White over dark shows more here than in the game, which mixes them as they are.
			cracks.Set( "OpacityScale", 0.55f );
		}
		var size = pane.Size;
		// Along the pane, and up it unless it's lying down.
		var along = size.x >= size.y ? Vector3.Forward * size.x : Vector3.Left * size.y;
		var up = size.z > 1f ? Vector3.Up * size.z : size.x >= size.y ? Vector3.Left * size.y : Vector3.Forward * size.x;
		var out_ = along.Cross( up ).Normal;
		var vertices = new List<SimpleVertex>();
		for ( int i = 0; i < 4; i++ )
		{
			float u = i is 1 or 2 ? 1f : 0f, v = i >= 2 ? 1f : 0f;
			vertices.Add( new SimpleVertex( pane.Center + along * (u - 0.5f) + up * (v - 0.5f), out_, along.Normal, new Vector2( u, v ) * CrackPictures ) );
		}
		var indices = new[] { 0, 1, 2, 0, 2, 3 };
		var mesh = new Mesh( cracks );
		mesh.CreateVertexBuffer( vertices.Count, vertices.ToArray().AsSpan() );
		mesh.CreateIndexBuffer( indices.Length, indices.AsSpan() );
		mesh.Bounds = pane.Grow( 1f );
		return Model.Builder.WithName( "gta3_cracks" ).AddMesh( mesh ).Create();
	}

	/// How many times the picture of cracks goes across a pane, each way.
	const float CrackPictures = 16f;

	/// Has it give way for everyone.
	void Tell( StreetProp prop, bool smash, Vector3 velocity, Vector3 point, float mass )
	{
		if ( CitySession.Get( Scene ) is { } session ) session.Knock( prop.Number, smash, velocity, point, mass );
		else Give( prop.Number, smash, velocity, point, mass );
	}

	void Remember( StreetProp prop )
	{
		fallen.Add( new Knocked { Prop = prop, Home = prop.WorldTransform, Time = Time.Now } );
		if ( prop.LightCount > 0 ) MapLights.Current?.SetBroken( prop.FirstLight, prop.LightCount, true );
	}

	void Loosen( StreetProp prop, Vector3 velocity, Vector3 point, float mass, bool quiet = false )
	{
		Remember( prop );
		prop.Loose = true;
		var go = prop.GameObject;
		var renderer = go.GetComponent<ModelRenderer>();
		float height = renderer.IsValid() ? renderer.Bounds.Size.z : 0f;
		bool post = height > 1.6f * Metre;
		var centre = post ? go.WorldTransform.PointToLocal( renderer.Bounds.Center ) : Vector3.Zero;
		if ( go.GetComponent<ModelCollider>() is { } collider )
		{
			collider.Static = false;
			bool shaped = PropShapes.Has( go.Name );
			if ( shaped ) centre = PropShapes.Middle( collider.Model );
			if ( post && Unplant( go, collider, point ) is { } middle && !shaped ) centre = middle;
			if ( shaped && !collider.Enabled )
			{
				prop.Top = go.AddComponent<ModelCollider>( false );
				prop.Top.Model = PropShapes.Top( collider.Model );
				prop.Top.Enabled = true;
			}
		}
		var body = go.GetComponent<Rigidbody>( true ) ?? go.AddComponent<Rigidbody>();
		body.MassOverride = prop.Mass;

		// A post's collision is a stout foot under a thin pole: weighed by that it rights itself like a wobbly man.
		if ( post )
		{
			body.OverrideMassCenter = true;
			body.MassCenterOverride = centre;
		}
		body.AngularDamping = 0.4f;
		body.Enabled = true;

		// Off at most of the speed it's hit at, more if it's light: pushed where it's struck, so posts topple.
		float share = mass <= 0 ? 0.5f : Math.Clamp( 1.3f * mass / (mass + prop.Mass), 0.1f, 1f );
		var push = velocity * share;
		body.Velocity = push * 0.6f + Vector3.Up * push.Length * 0.12f;
		if ( body.PhysicsBody is { } physics ) physics.ApplyImpulseAt( point, push * 0.4f * physics.Mass );

		// Posts go over: the foot is knocked out and up, clear of the bumper that would hold it upright, and
		// the top is left behind, back over the car.
		if ( post && push.Length > 20f )
		{
			body.Velocity = push * 1.05f + Vector3.Up * Math.Clamp( push.Length * 0.3f, 60f, 200f );
			body.AngularVelocity = push.Normal.Cross( Vector3.Up ) * Math.Clamp( push.Length / height * 2f, 1.6f, 4f ) + Vector3.Up * Random.Shared.Float( -0.6f, 0.6f );
		}
		body.AngularVelocity = body.AngularVelocity.ClampLength( 8f );

		if ( quiet ) return;
		float loud = Math.Clamp( velocity.Length / 600f, 0.2f, 1f );
		// A hydrant leaves its main running.
		if ( prop.Surface == 14 ) MapParticles.Current?.Fountain( prop.WorldPosition );
		Sfx.Play( KnockSound( prop.Surface ), go.WorldPosition + Vector3.Up * 20f, loud, Random.Shared.Float( 0.92f, 1.08f ), 60f );
		WakeAbove( prop );
	}

	/// A post whose foot is in the ground, as on a slope, gets a plain pole for its collision, from the ground up: what's
	/// under the surface would hook there and pull the post upright again. Returns the pole's middle, or null if the post stands on the ground.
	Vector3? Unplant( GameObject go, ModelCollider collider, Vector3 at )
	{
		var hulls = collider.Model?.Physics?.Parts.SelectMany( p => p.Hulls ).Select( h => h.Bounds ).ToArray();
		if ( hulls is null || hulls.Length == 0 ) return null;
		var pole = hulls.MaxBy( b => b.Size.z );
		var home = go.WorldTransform;
		var foot = home.PointToWorld( pole.Center.WithZ( pole.Mins.z ) );
		var top = home.PointToWorld( pole.Center.WithZ( pole.Maxs.z ) );

		float ground = foot.z;
		foreach ( var hit in Scene.Trace.Ray( foot.WithZ( MathF.Min( at.z + 0.75f * Metre, top.z ) ), foot ).WithoutTags( StreetProp.Tag, "player", "trigger", "water" ).RunAll() )
			if ( !hit.StartedSolid && hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<Rigidbody>() is null )
				ground = MathF.Max( ground, hit.HitPosition.z );
		if ( ground - foot.z < 0.1f * Metre || top.z - ground < Metre ) return null;

		var bare = go.AddComponent<CapsuleCollider>( false );
		bare.Radius = MathF.Max( 4f, MathF.Min( pole.Size.x, pole.Size.y ) * 0.5f );
		bare.Start = home.PointToLocal( foot.WithZ( ground + bare.Radius + 1f ) );
		bare.End = home.PointToLocal( top );
		collider.Enabled = false;
		bare.Enabled = true;
		return (bare.Start + bare.End) * 0.5f;
	}

	void Smash( StreetProp prop, Vector3 velocity )
	{
		Remember( prop );
		WakeAbove( prop );
		var go = prop.GameObject;
		var renderer = go.GetComponent<ModelRenderer>( true );
		var bounds = renderer.IsValid() ? renderer.Bounds : BBox.FromPositionAndSize( go.WorldPosition, 20f );
		var sound = prop.Glass ? "glass_smash" : prop.Effect == 50 ? "cardboard_box_smash" : "wooden_box_smash";
		Sfx.Play( sound, bounds.Center, 0.9f, Random.Shared.Float( 0.95f, 1.05f ), 60f );
		Scatter( renderer?.Model, bounds, velocity, prop.Glass );
		Vanish( prop );
	}

	void Vanish( StreetProp prop )
	{
		Mend( prop );
		prop.Loose = prop.Smashed = true;
		if ( prop.GetComponent<ModelRenderer>( true ) is { } renderer ) renderer.Enabled = false;
		if ( prop.GetComponent<ModelCollider>() is { } collider ) collider.Enabled = false;
	}

	/// Boxes stacked on this one fall with it.
	void WakeAbove( StreetProp prop )
	{
		// The host says which.
		if ( !Networking.IsHost || prop.GetComponent<ModelCollider>() is not { } collider || prop.Effect is not (50 or 60) && prop.Uproot > 0 ) return;
		var bounds = collider.GetWorldBounds();
		var centre = bounds.Center;
		foreach ( var hit in Scene.Trace.Box( bounds.Size * 0.8f, centre, centre + Vector3.Up * (bounds.Size.z * 0.1f + 8f) )
			.WithTag( StreetProp.Tag ).IgnoreGameObject( prop.GameObject ).RunAll().ToArray() )
		{
			if ( !hit.GameObject.IsValid() || hit.GameObject.GetComponent<StreetProp>() is not { Loose: false, Uproot: 0, Glass: false } above ) continue;
			if ( above.WorldPosition.z <= prop.WorldPosition.z + 4f ) continue;
			Tell( above, false, Vector3.Up * 5f, above.WorldPosition, 0f );
		}
	}

	static string KnockSound( int surface ) => surface switch
	{
		11 => "col_thick_metal_plate_1",
		12 => "col_scaffold_pole_1",
		13 => "col_lamp_post_1",
		14 => "col_hydrant_1",
		16 => Sfx.Take( "col_metal_chain_fence", 4 ),
		20 => Sfx.Take( "col_wood_crates", 4 ),
		21 => Sfx.Take( "col_wood_bench", 4 ),
		22 => "col_wood_solid_1",
		27 => "col_container_1",
		28 => Sfx.Take( "col_news_vendor", 3 ),
		30 => Sfx.Take( "col_cardboard", 2 ),
		6 or 10 => Sfx.Take( "col_car_panel", 6 ),
		_ => Sfx.Take( "col_tarmac", 5 ),
	};

	/// Puts back what was knocked over a while ago, once the camera is far from it and from where it stood.
	void Restore()
	{
		float far = RestoreDistance * Metre;
		foreach ( var (prop, was) in cracked.ToArray() )
		{
			if ( !prop.IsValid() ) cracked.Remove( prop );
			else if ( Time.Now - was.Time < RestoreTime || Viewers.Distance( Scene, prop.WorldPosition ) < far ) continue;
			else if ( CitySession.Current is { } session ) session.PutBack( prop.Number );
			else PutBack( prop.Number );
		}
		for ( int i = fallen.Count - 1; i >= 0; i-- )
		{
			var prop = fallen[i].Prop;
			if ( !prop.IsValid() ) { fallen.RemoveAt( i ); continue; }
			if ( Time.Now - fallen[i].Time < RestoreTime || Viewers.Distance( Scene, fallen[i].Home.Position ) < far || Viewers.Distance( Scene, prop.WorldPosition ) < far ) continue;
			if ( CitySession.Current is { } session ) session.PutBack( prop.Number );
			else PutBack( prop.Number );
		}
	}

	void PutBack( StreetProp prop, Transform home )
	{
		var go = prop.GameObject;
		// The collider is off while it moves: made afresh, or its shape stays lying where it fell.
		var collider = go.GetComponents<ModelCollider>( true ).FirstOrDefault( c => c != prop.Top );
		if ( collider.IsValid() ) collider.Enabled = false;
		if ( go.GetComponent<Rigidbody>( true ) is { } body )
		{
			body.Enabled = false;
			body.Destroy();
		}
		go.GetComponent<CapsuleCollider>( true )?.Destroy();
		prop.Top?.Destroy();
		prop.Top = null;
		go.WorldTransform = home;
		if ( collider.IsValid() )
		{
			collider.Static = true;
			collider.Enabled = true;
		}
		if ( go.GetComponent<ModelRenderer>( true ) is { } renderer ) renderer.Enabled = true;
		prop.Loose = prop.Smashed = false;
		if ( prop.LightCount > 0 ) MapLights.Current?.SetBroken( prop.FirstLight, prop.LightCount, false );
	}

	/// Puts everything back at once.
	public void RestoreAll()
	{
		foreach ( var f in fallen.ToArray() )
			if ( !f.Prop.IsValid() ) fallen.Remove( f );
			else if ( Networking.IsHost && CitySession.Current is { } session ) session.PutBack( f.Prop.Number );
			else PutBack( f.Prop.Number );
	}

	// Pieces: flat bits of the prop's own texture, thrown about for a couple of seconds. Moved here, not by the physics.

	sealed class Piece
	{
		public GameObject Object;
		public Vector3 Velocity;
		public Vector3 Axis;
		public float Spin, Born, Life, Floor, Scale;
	}

	readonly List<Piece> pieces = new();
	readonly Dictionary<Material, Model> pieceModels = new();

	void Scatter( Model model, BBox bounds, Vector3 velocity, bool glass )
	{
		if ( model is null || model.Materials.Length == 0 ) return;
		var piece = PieceModel( glass ? Materials.Shard : model.Materials[0] );
		float size = MathF.Max( 6f, bounds.Size.Length );
		int count = Math.Clamp( (int)(size / 5f), 8, glass ? 28 : 18 );
		var push = velocity.ClampLength( 700f );
		for ( int i = 0; i < count; i++ )
		{
			if ( pieces.Count >= MaxPieces ) { pieces[0].Object?.Destroy(); pieces.RemoveAt( 0 ); }
			var go = new GameObject( GameObject, true, "piece" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.WorldPosition = bounds.Mins + bounds.Size * new Vector3( Random.Shared.Float(), Random.Shared.Float(), Random.Shared.Float() );
			go.WorldRotation = Rotation.Random;
			float scale = glass ? Random.Shared.Float( 4f, 11f ) : Math.Clamp( size * Random.Shared.Float( 0.12f, 0.3f ), 4f, 22f );
			go.WorldScale = scale;
			go.Components.Create<ModelRenderer>().Model = piece;
			pieces.Add( new Piece
			{
				Object = go,
				Velocity = push * Random.Shared.Float( 0.3f, 0.9f ) + Vector3.Random * 90f + Vector3.Up * Random.Shared.Float( 40f, 190f ),
				Axis = Vector3.Random.Normal,
				Spin = Random.Shared.Float( 200f, 900f ),
				Born = Time.Now,
				Life = Random.Shared.Float( 1.8f, 3.2f ),
				Floor = bounds.Mins.z + 1f,
				Scale = scale,
			} );
		}
	}

	protected override void OnUpdate()
	{
		if ( Scene.Camera is { } camera ) Materials.Turn( camera.WorldRotation.Forward );
		for ( int i = pieces.Count - 1; i >= 0; i-- )
		{
			var p = pieces[i];
			float age = Time.Now - p.Born;
			if ( age > p.Life || !p.Object.IsValid() )
			{
				p.Object?.Destroy();
				pieces.RemoveAt( i );
				continue;
			}

			p.Velocity += Vector3.Down * 800f * Time.Delta;
			var at = p.Object.WorldPosition + p.Velocity * Time.Delta;
			if ( at.z < p.Floor && p.Velocity.z < 0 )
			{
				at.z = p.Floor;
				p.Velocity = new Vector3( p.Velocity.x * 0.55f, p.Velocity.y * 0.55f, p.Velocity.z < -80f ? -p.Velocity.z * 0.3f : 0f );
				p.Spin *= 0.4f;
			}
			p.Object.WorldPosition = at;
			p.Object.WorldRotation = Rotation.FromAxis( p.Axis, p.Spin * Time.Delta ) * p.Object.WorldRotation;
			p.Object.WorldScale = p.Scale * Math.Clamp( (p.Life - age) / 0.4f, 0.01f, 1f );
		}
	}

	protected override void OnDisabled()
	{
		if ( Current == this ) Current = null;
		foreach ( var p in pieces ) p.Object?.Destroy();
		pieces.Clear();
		foreach ( var prop in cracked.Keys.ToArray() ) Mend( prop );
	}

	/// A jagged flat piece an inch across, both sides, with a corner of the material's texture.
	Model PieceModel( Material material )
	{
		if ( pieceModels.TryGetValue( material, out var hit ) ) return hit;
		var corners = new[] { new Vector2( -0.5f, -0.4f ), new Vector2( 0.45f, -0.5f ), new Vector2( 0.5f, 0.3f ), new Vector2( -0.3f, 0.5f ) };
		var vertices = new List<Vertex>();
		var indices = new List<int>();
		foreach ( int side in new[] { 1, -1 } )
		{
			int first = vertices.Count;
			foreach ( var c in corners )
				vertices.Add( new Vertex
				{
					Position = new Vector3( c.x, c.y, side * 0.02f ),
					Normal = Vector3.Up * side,
					Tangent = new Vector4( 1, 0, 0, 1 ),
					TexCoord0 = new Vector4( 0.3f + c.x * 0.35f, 0.3f + c.y * 0.35f, 0, 0 ),
					Color = Color32.White,
				} );
			indices.AddRange( side > 0 ? new[] { first, first + 1, first + 2, first, first + 2, first + 3 } : new[] { first, first + 2, first + 1, first, first + 3, first + 2 } );
		}
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Count, vertices.ToArray().AsSpan() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
		mesh.Bounds = BBox.FromPositionAndSize( 0, 1.1f );
		return pieceModels[material] = Model.Builder.WithName( "gta3_piece" ).AddMesh( mesh ).Create();
	}
}

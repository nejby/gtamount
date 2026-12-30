using System;
using System.Linq;
using Sandbox;

namespace GTA3;

/// A burning car: the game's flame textures licking up from the engine, with their light and crackle.
sealed class CarFire
{
	const int Count = 16;
	const float Life = 0.6f;

	readonly GameObject car, root;
	readonly Vector3 at;
	readonly PointLight light;
	readonly SpriteRenderer[] flames = new SpriteRenderer[Count];
	readonly float[] born = new float[Count], size = new float[Count];
	readonly Vector3[] place = new Vector3[Count];
	readonly SfxVoice sound = new( "car_on_fire", 45f, 4f );
	int next;
	float nextAt;

	readonly float spread;
	readonly bool lit;

	/// <param name="spread">How far round the middle the flames are, inches.</param>
	/// <param name="lit">Whether it's to be heard, and gives off light.</param>
	public CarFire( GameObject car, Vector3 at, float spread = 14f, bool lit = true )
	{
		this.car = car;
		this.at = at;
		this.spread = spread;
		this.lit = lit;
		root = Fire.Pool( "Car fire", flames );
		Array.Fill( born, -10f );
		light = Fire.Light( root );
	}

	public void Destroy()
	{
		sound.Stop();
		root?.Destroy();
	}

	/// <param name="strength">0 out, 1 an engine on fire, more for a whole car.</param>
	public void Update( float strength )
	{
		if ( !root.IsValid() || !car.IsValid() ) return;
		var middle = car.WorldTransform.PointToWorld( at );
		bool on = strength > 0.01f;
		if ( lit ) sound.Update( middle, on ? Math.Clamp( strength * 0.6f, 0f, 0.8f ) : 0f );

		if ( on && Time.Now >= nextAt )
		{
			nextAt = Time.Now + Life / Count;
			int i = next++ % Count;
			born[i] = Time.Now;
			size[i] = Random.Shared.Float( 26f, 44f ) * MathF.Min( 0.7f + strength * 0.4f, 1.6f );
			place[i] = middle + (Vector3.Random * spread).WithZ( 0 ) * MathF.Max( 1f, strength );
			flames[i].GameObject.Enabled = true;
		}

		for ( int i = 0; i < Count; i++ )
		{
			var flame = flames[i];
			float age = (Time.Now - born[i]) / Life;
			if ( age >= 1f ) { if ( flame.GameObject.Enabled ) flame.GameObject.Enabled = false; continue; }
			flame.WorldPosition = place[i] + Vector3.Up * (8f + 48f * age);
			float s = size[i] * (0.7f + 0.6f * age);
			Fire.Draw( flame, s, MathF.Min( age * 6f, 1f ) * (1f - age) * 1.8f );
		}

		Fire.Shine( light, on && lit, middle + Vector3.Up * 40f, MathF.Min( strength, 1.5f ) );
	}
}

/// What fires are made of: the game's flame textures, and their light.
static class Fire
{
	/// How the game slows its explosion down for burning petrol.
	public static float PetrolPitch => GTA3Mount.Current?.SampleRate( "explosion_3" ) is > 0 and var rate ? 19500f / rate : 0.6f;

	/// Flames to be lit one after another, all out; on this computer only.
	public static GameObject Pool( string name, SpriteRenderer[] flames )
	{
		var root = new GameObject( true, name );
		root.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		var sprites = new[] { "flame1", "flame5" }.Select( n => Texture.Load( $"mount://gta3/models/txd/particle.txd/{n}.vtex" ) )
			.Where( t => t is not null && t.IsValid ).Select( t => Sprite.FromTexture( t ) ).ToArray();
		for ( int i = 0; i < flames.Length; i++ )
		{
			var r = flames[i] = new GameObject( root, false, "flame" ).Components.Create<SpriteRenderer>();
			if ( sprites.Length > 0 ) r.Sprite = sprites[i % sprites.Length];
			r.Billboard = SpriteRenderer.BillboardMode.Always;
			r.Additive = true;
			r.Lighting = false;
			r.Shadows = false;
			r.DepthFeather = 10f;
		}
		return root;
	}

	public static PointLight Light( GameObject root )
	{
		var light = new GameObject( root, false, "light" ).Components.Create<PointLight>();
		light.Radius = 420f;
		light.Shadows = false;
		return light;
	}

	public static void Draw( SpriteRenderer flame, float size, float bright )
	{
		flame.Size = new Vector2( size, size * 1.3f );
		flame.Color = new Color( bright, bright * 0.8f, bright * 0.6f, 1f );
	}

	public static void Shine( PointLight light, bool on, Vector3 at, float strength )
	{
		if ( light.GameObject.Enabled != on ) light.GameObject.Enabled = on;
		if ( !on ) return;
		light.WorldPosition = at;
		light.LightColor = new Color( 1f, 0.45f, 0.12f ) * (Random.Shared.Float( 5f, 9f ) * strength);
	}
}

/// Blows something up with the Sandbox game's own explosion (its blast, damage and pushing, and the
/// events its other explosives raise), which is reached by name as this assembly doesn't reference
/// the game; over it, the game's own bang.
static class Blast
{
	const string Prefab = "/prefabs/engine/explosion_med.prefab";

	/// <param name="by">Who's to blame for it, if anybody is.</param>
	public static void Make( GameObject source, Vector3 at, float radius, float damage, float force = 1f, GameObject by = null )
	{
		Everyone.Hear( Sfx.Take( "explosion", 3 ), at, 1f, Random.Shared.Float( 0.92f, 1.08f ), 260f );
		if ( ThroughGame( source, at, radius, damage, force, by ) ) return;

		// Without it: the engine's own explosion.
		if ( ResourceLibrary.Get<PrefabFile>( Prefab ) is not { } prefab ) return;
		var go = GameObject.Clone( prefab, new CloneConfig { Transform = new Transform( at ), StartEnabled = false } );
		foreach ( var hurt in go.GetComponentsInChildren<RadiusDamage>( true ) )
		{
			hurt.Radius = radius;
			hurt.DamageAmount = damage;
			hurt.PhysicsForceScale = force;
			hurt.Attacker = by.IsValid() ? by : go;
			hurt.DamageTags ??= new();
			hurt.DamageTags.Add( "explosion" );
		}
		go.Enabled = true;
	}

	static TypeDescription known;
	static MethodDescription spawn;

	static bool ThroughGame( GameObject source, Vector3 at, float radius, float damage, float force, GameObject by )
	{
		try
		{
			var type = TypeLibrary.GetType( "ExplosionEvent" );
			// Looking through every type there is takes a while: once for each time the game's been loaded.
			if ( type != known )
			{
				known = type;
				// There are other things called Explosion: the one wanted has the static Spawn.
				spawn = TypeLibrary.GetTypes().Where( t => t.Name == "Explosion" ).SelectMany( t => t.Methods ).FirstOrDefault( m => m.IsStatic && m.IsNamed( "Spawn" ) );
			}
			if ( spawn is null || type?.Create<object>() is not { } e ) return false;
			void Set( string name, object value ) => type.GetProperty( name )?.SetValue( e, value );
			Set( "Source", source );
			if ( by.IsValid() ) Set( "Attacker", by );
			Set( "Position", at );
			Set( "Rotation", Rotation.Identity );
			Set( "Radius", radius );
			Set( "Damage", damage );
			Set( "ForceScale", force );
			spawn.Invoke( null, new[] { e } );
			return true;
		}
		catch ( Exception ex )
		{
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"GTA III explosion: {ex.InnerException?.Message ?? ex.Message}" );
			return false;
		}
	}
}

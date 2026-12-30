using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox;

namespace GTA3;

/// One of the game's effects: sprites of a texture from particle.txd, each let go with a speed, to grow and fade.
sealed class SpritePuffs
{
	readonly ParticleEffect effect;
	readonly float grow, brightness;

	/// <param name="life">Seconds.</param>
	/// <param name="grow">How many times bigger at the end.</param>
	/// <param name="gravity">Pull down, inches a second squared; less than nothing rises.</param>
	public SpritePuffs( GameObject parent, string texture, int most, float life, float grow, float gravity, bool additive, float damping = 0f, float brightness = 1f )
	{
		this.grow = grow;
		this.brightness = brightness;
		var go = new GameObject( parent, true, texture );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		effect = go.Components.Create<ParticleEffect>();
		effect.MaxParticles = most;
		effect.Lifetime = life;
		effect.ApplyColor = effect.ApplyAlpha = effect.ApplyShape = effect.ApplyRotation = false;
		effect.Damping = damping;
		effect.Force = gravity != 0f;
		effect.ForceDirection = Vector3.Down * gravity;
		effect.ForceScale = 1f;
		effect.OnStep = Step;

		var renderer = go.Components.Create<ParticleSpriteRenderer>();
		if ( GTA3Mount.Current?.EffectTexture( texture ) is { IsValid: true } image ) renderer.Sprite = Sprite.FromTexture( image );
		renderer.Additive = additive;
		renderer.Lighting = false;
		renderer.Shadows = false;
		renderer.DepthFeather = 12f;
		renderer.FogStrength = 1f;
	}

	void Step( Particle p, float dt )
	{
		float t = Math.Clamp( p.LifeDelta, 0f, 1f );
		float size = p.StartScale * (1f + (grow - 1f) * t);
		p.Size = new Vector3( size, size, size );
		p.Alpha = p.Random01 * (t < 0.15f ? t / 0.15f : 1f - (t - 0.15f) / 0.85f);
		// What it falls onto.
		if ( p.HitPos.z != 0f && p.Position.z < p.HitPos.z ) p.Kill();
	}

	public Particle Emit( Vector3 at, Vector3 velocity, float size, Color colour, float alpha = 1f, float floor = 0f )
	{
		if ( !effect.IsValid() || effect.IsFull || effect.Emit( at ) is not { } p ) return null;
		p.Velocity = velocity;
		p.StartScale = size;
		p.Size = new Vector3( size, size, size );
		p.Color = new Color( colour.r * brightness, colour.g * brightness, colour.b * brightness );
		p.Random01 = alpha;
		p.Alpha = 0f;
		p.Angles = new Angles( 0f, 0f, Random.Shared.Float( 0f, 360f ) );
		p.HitPos = new Vector3( 0f, 0f, floor );
		return p;
	}
}

/// A steam vent or a smoking chimney on a model (an .ide 2dfx entry of type 1): where, which of the game's effects, and which way it goes.
public sealed record ModelVent( int ModelId, Vector3 Offset, int Kind, Vector3 Direction, float Scale );

/// The game's particles: steam from the gratings and smoke from the chimneys where the map has them, its rain,
/// water from broken hydrants, and the sparks, flashes and blood of a fight.
[Title( "GTA III Particles" ), Category( "GTA III" ), Icon( "bubble_chart" )]
public sealed class MapParticles : Component
{
	const float Metre = DffModelLoader.Scale;

	/// How far off vents steam, metres, and how many at once.
	const float VentDistance = 90f;
	const int MostVents = 24;

	public static MapParticles Current { get; private set; }

	/// The vents, one a line: x y z, kind, direction, scale (metres).
	[Property, TextArea] public string Vents { get; set; }

	SpritePuffs steam, smoke, spray, blood, gore, sparks, flash;
	readonly List<(Vector3 At, int Kind, Vector3 Direction, float Scale)> vents = new();
	readonly List<int> near = new();
	readonly List<(Vector3 At, float Until, SfxVoice Sound)> fountains = new();
	CityRain rain;
	readonly List<(PointLight Light, float Until)> flashes = new();
	float ventDebt, sprayDebt;
	TimeSince sinceNear = 10f;

	protected override void OnEnabled()
	{
		Current = this;
		steam ??= new( GameObject, "cloudmasked", 420, 2.6f, 4.5f, -12f, false, damping: 0.4f );
		smoke ??= new( GameObject, "cloudmasked", 260, 5.5f, 4f, -18f, false, damping: 0.2f );
		if ( GTA3Mount.Current is { } host ) rain ??= CityRain.Create( GameObject, host );
		spray ??= new( GameObject, "waterspray1", 420, 1.1f, 2.4f, 520f, true, brightness: 2.5f );
		blood ??= new( GameObject, "cloudmasked", 160, 0.7f, 1.8f, 500f, false );
		gore ??= new( GameObject, "bloodsplat2", 320, 1.3f, 0.7f, 620f, false, brightness: 1.6f );
		sparks ??= new( GameObject, "flame1", 200, 0.35f, 0.4f, 600f, true, brightness: 2f );
		flash ??= new( GameObject, "gunflash1", 40, 0.07f, 1.5f, 0f, true, brightness: 2.5f );

		vents.Clear();
		foreach ( var line in (Vents ?? "").Split( '\n' ) )
		{
			var f = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			if ( f.Length < 8 ) continue;
			float F( int i ) => float.Parse( f[i], CultureInfo.InvariantCulture );
			vents.Add( (new Vector3( F( 0 ), F( 1 ), F( 2 ) ) * Metre, (int)F( 3 ), new Vector3( F( 4 ), F( 5 ), F( 6 ) ), F( 7 )) );
		}
	}

	protected override void OnDisabled()
	{
		if ( Current == this ) Current = null;
		rain?.Destroy();
		rain = null;
		foreach ( var f in fountains ) f.Sound.Stop();
		fountains.Clear();
	}

	/// The text for <see cref="Vents"/>.
	internal static string Pack( IEnumerable<(Vector3 At, int Kind, Vector3 Direction, float Scale)> vents ) => string.Join( "\n", vents.Select( v =>
		string.Create( CultureInfo.InvariantCulture, $"{v.At.x:0.##} {v.At.y:0.##} {v.At.z:0.##} {v.Kind} {v.Direction.x:0.###} {v.Direction.y:0.###} {v.Direction.z:0.###} {v.Scale:0.##}" ) ) );

	/// How bright unlit particles should be: they're not lit by anything.
	static float Daylight => 0.25f + 0.75f * Math.Clamp( TimeCycle.SunDirection( MapLights.Now ).z * 3f + 0.2f, 0f, 1f );

	/// The rain goes by where the camera is in the end, once everything's moved.
	protected override void OnPreRender()
	{
		if ( Scene.Camera is { } camera ) rain?.Update( camera, MapLights.Sky, Daylight, Roof );
	}

	protected override void OnUpdate()
	{
		if ( Scene.Camera is not { } camera ) return;
		var eye = camera.WorldPosition;
		UpdateVents( eye );
		UpdateFountains();
		for ( int i = flashes.Count - 1; i >= 0; i-- )
			if ( Time.Now > flashes[i].Until ) { flashes[i].Light.GameObject.Destroy(); flashes.RemoveAt( i ); }
	}

	void UpdateVents( Vector3 eye )
	{
		if ( sinceNear > 1f )
		{
			sinceNear = 0;
			near.Clear();
			near.AddRange( Enumerable.Range( 0, vents.Count ).Where( i => (vents[i].At - eye).Length < VentDistance * (vents[i].Kind == 4 ? 3f : 1f) * Metre ).OrderBy( i => (vents[i].At - eye).LengthSquared ).Take( MostVents ) );
		}
		if ( near.Count == 0 ) return;
		float light = Daylight;
		ventDebt = MathF.Min( ventDebt + Time.Delta * 7f * near.Count, 20f );
		for ( ; ventDebt >= 1f; ventDebt-- )
		{
			var (at, kind, direction, scale) = vents[Random.Shared.FromList( near )];
			var way = direction.Length > 0.0001f ? direction.Normal : Vector3.Up;
			// The manholes' point down, into the ground: hot air rises.
			if ( way.z < 0f ) way = -way;
			var out_ = way * Random.Shared.Float( 28f, 52f ) + Vector3.Random * 7f;
			if ( kind == 4 ) smoke.Emit( at + Vector3.Random * 6f, out_, 34f * MathF.Max( scale, 0.5f ), Color.White * (0.16f * light), 0.4f );
			else steam.Emit( at + Vector3.Random * 5f, out_, 17f * MathF.Max( scale, 0.5f ), Color.White * (0.85f * light), 0.32f );
		}
	}

	/// How high what the rain lands on is, at a place.
	float Roof( Vector3 at )
	{
		var hit = Scene.Trace.Ray( at.WithZ( at.z + 90f * Metre ), at.WithZ( at.z - 25f * Metre ) ).WithoutTags( "player", "trigger", Ped.Tag ).Run();
		return hit.Hit ? hit.HitPosition.z : at.z - 25f * Metre;
	}

	void UpdateFountains()
	{
		if ( fountains.Count == 0 ) return;
		for ( int i = fountains.Count - 1; i >= 0; i-- )
		{
			fountains[i].Sound.Update( fountains[i].At, 0.5f );
			if ( Time.Now < fountains[i].Until ) continue;
			fountains[i].Sound.Stop();
			fountains.RemoveAt( i );
		}
		if ( fountains.Count == 0 ) return;
		float light = Daylight;
		sprayDebt = MathF.Min( sprayDebt + Time.Delta * 70f * fountains.Count, 20f );
		for ( ; sprayDebt >= 1f; sprayDebt-- )
			spray.Emit( Random.Shared.FromList( fountains ).At, Vector3.Up * Random.Shared.Float( 260f, 340f ) + (Vector3.Random * 45f).WithZ( 0 ), 14f, new Color( 0.75f, 0.85f, 0.95f ) * light, 0.35f );
	}

	/// A broken hydrant: water shoots up for a while.
	public void Fountain( Vector3 at, float seconds = 25f )
	{
		if ( fountains.Count < 6 ) fountains.Add( (at, Time.Now + seconds, new SfxVoice( "boat_water_loop", 35f, 3f )) );
	}

	/// A jet of water from somebody's hose.
	public void Jet( Vector3 from, Vector3 towards )
	{
		for ( int i = 0; i < 2; i++ ) spray.Emit( from, (towards - from) * 1.1f + Vector3.Up * 230f + Vector3.Random * 40f, 11f, new Color( 0.75f, 0.85f, 0.95f ) * Daylight, 0.4f );
	}

	/// Spray thrown up behind a boat.
	public void Wake( Vector3 at, Vector3 velocity, float strength )
	{
		spray.Emit( at, velocity + Vector3.Up * (40f + 110f * strength) + Vector3.Random * 40f, 16f + 26f * strength, new Color( 0.8f, 0.88f, 0.95f ) * Daylight, 0.35f );
	}

	/// Something going into the water.
	public void Splash( Vector3 at, float size, float hard )
	{
		int count = (int)(6 + 18 * hard);
		for ( int i = 0; i < count; i++ )
			spray.Emit( at + (Vector3.Random * size * 0.25f).WithZ( 0 ), (Vector3.Random * (50f + size * 0.6f)).WithZ( 0 ) + Vector3.Up * Random.Shared.Float( 60f, 120f + 240f * hard ), 10f + size * 0.12f, new Color( 0.75f, 0.83f, 0.92f ) * Daylight, 0.4f );
	}

	public void Blood( Vector3 at, Vector3 direction )
	{
		for ( int i = 0; i < 6; i++ ) blood.Emit( at, direction * Random.Shared.Float( 20f, 90f ) + Vector3.Random * 45f + Vector3.Up * 30f, Random.Shared.Float( 3f, 6f ), new Color( 0.45f, 0.02f, 0.02f ) * Daylight, 1f );
	}

	/// Somebody's head going: a red cloud, and drops every way.
	public void HeadOff( Vector3 at )
	{
		var red = new Color( 0.75f, 0.05f, 0.05f ) * Daylight;
		for ( int i = 0; i < 5; i++ ) blood.Emit( at + Vector3.Random * 3f, Vector3.Random * 25f + Vector3.Up * 45f, Random.Shared.Float( 7f, 11f ), red, 0.9f );
		for ( int i = 0; i < 34; i++ ) gore.Emit( at + Vector3.Random * 3f, (Vector3.Random * 85f).WithZ( Random.Shared.Float( 20f, 150f ) ), Random.Shared.Float( 0.35f, 1f ), Color.White * Daylight, 1f, at.z - 64f );
	}

	/// Blood coming up out of a neck.
	public void Spurt( Vector3 at, Vector3 up )
	{
		// The game's goes at 5 metres a second, and hardly falls: a little less, and it does.
		for ( int i = 0; i < 5; i++ ) gore.Emit( at + up * Random.Shared.Float( 0f, 4f ), up * Random.Shared.Float( 140f, 225f ) + Vector3.Random * 11f, Random.Shared.Float( 0.35f, 0.9f ), Color.White * Daylight, 1f );
	}

	/// Blood on the ground under somebody.
	public void Pool( Vector3 at )
	{
		if ( GTA3Mount.Current?.EffectTexture( "bloodpool_64" ) is not { IsValid: true } image ) return;
		var go = new GameObject( GameObject, true, "blood" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		var renderer = go.Components.Create<SpriteRenderer>();
		renderer.Sprite = Sprite.FromTexture( image );
		renderer.Billboard = SpriteRenderer.BillboardMode.None;
		renderer.Lighting = false;
		renderer.Shadows = false;
		renderer.Size = new Vector2( 42f, 42f );
		renderer.Color = Color.White * Daylight;
		// Flat on whatever slope it's on.
		var ground = Scene.Trace.Ray( at + Vector3.Up * 20f, at + Vector3.Down * 40f ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().Run();
		var up = ground.Hit ? ground.Normal : Vector3.Up;
		go.WorldPosition = (ground.Hit ? ground.HitPosition : at) + up * 1.5f;
		go.WorldRotation = Rotation.LookAt( up, Rotation.FromYaw( Random.Shared.Float( 0f, 360f ) ).Forward );
		go.Components.Create<Fading>().After = 40f;
	}

	public void Sparks( Vector3 at, Vector3 normal, int count )
	{
		for ( int i = 0; i < count; i++ ) sparks.Emit( at, normal * Random.Shared.Float( 60f, 160f ) + Vector3.Random * 90f, 2.2f, new Color( 1f, 0.85f, 0.5f ) );
	}

	/// The tank's gun going off: a big flash, smoke from the barrel, and a trail of puffs all the way to where the shell lands.
	public void Shell( Vector3 from, Vector3 to )
	{
		var way = (to - from).Normal;
		Flash( from, way );
		float along = 0f;
		foreach ( float size in new[] { 0.4f, 0.2f, 0.15f } )
		{
			flash.Emit( from + way * along, way * 20f, size * 2.4f * Metre, Color.White );
			along += 0.3f * Metre;
		}
		var grey = Color.White * (0.7f * Daylight);
		for ( int i = 0; i < 15; i++ ) steam.Emit( from, way * (Random.Shared.Float( 0.3f, 1f ) * i / 15f * 8f * Metre), Random.Shared.Float( 8f, 20f ), grey, 0.5f );
		int puffs = (int)((to - from).Length / (4f * Metre));
		for ( int i = 1; i < puffs; i++ ) steam.Emit( from + (to - from) * i / puffs, Vector3.Random * 5f, 7f, grey, 0.4f );
	}

	/// A gun going off.
	public void Flash( Vector3 at, Vector3 direction )
	{
		flash.Emit( at + direction * 4f, direction * 20f, 11f, Color.White );
		if ( flashes.Count > 5 ) return;
		var go = new GameObject( GameObject, true, "flash" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.WorldPosition = at;
		var light = go.Components.Create<PointLight>();
		light.Shadows = false;
		light.Radius = 260f;
		light.LightColor = new Color( 1f, 0.75f, 0.4f ) * 5f;
		flashes.Add( (light, Time.Now + 0.05f) );
	}
}

/// Goes away by itself.
[Hide]
public sealed class Fading : Component
{
	public float After { get; set; } = 30f;
	TimeSince born;

	protected override void OnEnabled() => born = 0;

	protected override void OnUpdate()
	{
		if ( born > After ) GameObject.Destroy();
	}
}

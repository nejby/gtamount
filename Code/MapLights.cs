using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;

namespace GTA3;

/// A 2dfx light where the map placed it: s&box space (inches), its colour, corona size and distance, light range (inches; 0 none) and mode, and the pool of light it casts: how far it goes (metres; 0 none) and how bright it is.
public readonly record struct PlacedLight( Vector3 Position, Color32 Colour, float Size, float Distance, float Range, byte Mode, float Pool = 0f, float PoolStrength = 0f );

/// The map's lights and its time of day. The hour (<see cref="Hour"/>, or the <c>gta3_hour</c>
/// console variable) switches the night-only lights and the timed objects (<see cref="TimedObject"/>:
/// lit windows and signs), and dims the sun and sky towards night. Each light shows as a corona
/// (a glow sprite facing the camera; a pool of them goes to the nearest lights that are on), and
/// at night the nearest ones that light their surroundings in the game get a real light. <see cref="NightGlow"/>
/// adds the pools of light under them, and their glow from far away.
[Title( "GTA III Lights" ), Category( "GTA III" ), Icon( "lightbulb" )]
public sealed class MapLights : Component
{
	const float Metre = DffModelLoader.Scale;

	/// Overrides every map's hour while 0 or more.
	[ConVar( "gta3_time", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: the clock runs, with day, night and changing weather, for everyone; the host's to set. Off, it stays the hour it is, or gta3_hour's" )]
	public static bool TimeOn { get; set; } = true;

	[ConVar( "gta3_hour", Help = "GTA III: the hour of day (0-24) for the map's lights and night look; -1 uses the map's own" )]
	public static float ConsoleHour { get; set; } = -1f;

	/// Game minutes per second; 1 is the game's own pace, 0 stops the clock.
	[ConVar( "gta3_clock", Help = "GTA III: how fast the map's clock runs, in game minutes per second; 0 stops it" )]
	public static float ClockSpeed { get; set; } = 1f;

	[ConVar( "gta3_weather", Help = "GTA III: the map's weather: 0 sunny, 1 cloudy, 2 rainy, 3 foggy, -1 changing as in the game" )]
	public static int Weather { get; set; } = -1;

	/// The weather right now.
	public static WeatherNow Sky { get; private set; }

	/// The map's lights in play.
	internal static MapLights Current { get; private set; }

	/// The hour in effect, for <see cref="TimedObject"/>.
	public static float Now { get; private set; } = 12f;

	/// The hour of day the clock starts at, 0 to 24. Night lights are on from 19:00 to 07:00.
	[Property, Range( 0, 24 )] public float Hour { get; set; } = 12f;

	[Property] public int MaxCoronas { get; set; } = 200;

	/// How many real lights the nearest lamps get at night.
	[Property] public int MaxLamps { get; set; } = 32;

	/// How near a lamp has to be for a real light, metres.
	[Property] public float LampDistance { get; set; } = 90f;

	/// Corona size in GTA III's units to sprite size.
	[Property] public float CoronaScale { get; set; } = 2.5f;

	/// A lamp's real light at full night (it's a pool of light under the lamp in the game).
	[Property] public float LampBrightness { get; set; } = 20f;

	/// The corona texture (particle.txd's coronastar).
	[Property] public string CoronaTexture { get; set; } = "mount://gta3/models/txd/particle.txd/coronastar.vtex";

	/// The lights, packed by <see cref="Pack"/>.
	[Property, Hide] public string Lights { get; set; }

	public static string Pack( IReadOnlyList<PlacedLight> lights )
	{
		using var stream = new MemoryStream();
		using var w = new BinaryWriter( stream );
		w.Write( lights.Count );
		foreach ( var l in lights )
		{
			w.Write( l.Position.x ); w.Write( l.Position.y ); w.Write( l.Position.z );
			w.Write( l.Colour.r ); w.Write( l.Colour.g ); w.Write( l.Colour.b ); w.Write( l.Mode );
			w.Write( l.Size ); w.Write( l.Distance ); w.Write( l.Range ); w.Write( l.Pool ); w.Write( l.PoolStrength );
		}
		w.Flush();
		return Convert.ToBase64String( stream.ToArray() );
	}

	static PlacedLight[] Unpack( string packed )
	{
		if ( string.IsNullOrEmpty( packed ) ) return Array.Empty<PlacedLight>();
		using var r = new BinaryReader( new MemoryStream( Convert.FromBase64String( packed ) ) );
		var result = new PlacedLight[r.ReadInt32()];
		for ( int i = 0; i < result.Length; i++ )
		{
			var p = new Vector3( r.ReadSingle(), r.ReadSingle(), r.ReadSingle() );
			var c = new Color32( r.ReadByte(), r.ReadByte(), r.ReadByte(), 255 );
			byte mode = r.ReadByte();
			result[i] = new PlacedLight( p, c, r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), mode, r.ReadSingle(), r.ReadSingle() );
		}
		return result;
	}

	/// Whether the light is lit at this hour and moment: the game's light modes. The flickering ones
	/// (2, 3, and 10, 11, which the double street lamps have) stay steady; only signs and beacons flash.
	public static bool IsOn( int mode, float hour, float time )
	{
		bool night = hour >= 19f || hour < 7f;
		if ( mode >= TrafficLights.FirstMode ) return TrafficLights.IsOn( mode, time );
		if ( mode is 13 or 14 ) return LiftBridge.Flash( mode, time );
		bool nightOnly = mode is 1 or 3 or 5 or 7 or 9 or 11 or 12;
		if ( nightOnly && !night ) return false;

		return mode switch
		{
			4 or 5 => time % 1f < 0.5f,
			6 or 7 => time % 2f < 1f,
			8 or 9 => time % 3f < 1.5f,
			_ => true,
		};
	}

	/// 0 by day, 1 at night: dark from 21:00 to 05:00, dusk and dawn two hours each.
	public static float Darkness( float hour )
	{
		hour = ((hour % 24f) + 24f) % 24f;
		float t = hour >= 12f ? (hour - 19f) / 2f : (7f - hour) / 2f;
		t = Math.Clamp( t, 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	PlacedLight[] lights = Array.Empty<PlacedLight>();
	readonly List<SpriteRenderer> coronas = new();
	int[] coronaLight = Array.Empty<int>();
	readonly List<PointLight> lamps = new();
	int[] lampLights = Array.Empty<int>(), lampLight = Array.Empty<int>();
	readonly List<(float Distance, int Index)> near = new();
	TimeSince sinceAssigned = 10f;

	DirectionalLight sun;
	Color sunColour, skyColour;
	Rotation sunAngle;
	readonly Dictionary<Component, Color> skies = new();
	float appliedDarkness = -1f;

	/// Lights whose post has been knocked down.
	bool[] broken = Array.Empty<bool>();

	MapSky sky;
	NightGlow glow;
	float clock;

	/// Game hours since the start, which the weather goes by.
	double passed;
	TimeSince sinceTold = 100f;

	/// Puts lights out, or back on, as their post falls (<see cref="StreetProp"/>).
	internal void SetBroken( int first, int count, bool isBroken )
	{
		for ( int i = Math.Max( 0, first ); i < first + count && i < broken.Length; i++ )
		{
			broken[i] = isBroken;
			glow?.SetBroken( i, isBroken );
		}
	}

	protected override void OnStart()
	{
		Current = this;
		clock = Hour;
		lights = Unpack( Lights );
		broken = new bool[lights.Length];
		lampLights = LampLights( lights );
		lampLight = new int[MaxLamps];
		Array.Fill( lampLight, -1 );
		var texture = Texture.Load( CoronaTexture );
		var sprite = texture is not null && texture.IsValid ? Sprite.FromTexture( texture ) : null;

		coronaLight = new int[MaxCoronas];
		for ( int i = 0; i < MaxCoronas; i++ )
		{
			var go = new GameObject( GameObject, false, "corona" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var r = go.Components.Create<SpriteRenderer>();
			if ( sprite is not null ) r.Sprite = sprite;
			r.Additive = true;
			r.Lighting = false;
			r.Shadows = false;
			r.Billboard = SpriteRenderer.BillboardMode.Always;
			r.DepthFeather = 12f;
			r.FogStrength = 0f;
			coronas.Add( r );
			coronaLight[i] = -1;
		}

		for ( int i = 0; i < MaxLamps; i++ )
		{
			var go = new GameObject( GameObject, false, "lamp" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var l = go.Components.Create<PointLight>();
			l.Shadows = false;
			lamps.Add( l );
		}

		if ( GTA3Mount.Current is { } mount ) glow = NightGlow.Create( GameObject, lights, lampLights, mount );

		sun = Scene.GetAllComponents<DirectionalLight>().FirstOrDefault();
		if ( sun is not null ) { sunColour = sun.LightColor; skyColour = sun.SkyColor; sunAngle = sun.WorldRotation; }
	}

	protected override void OnDestroy()
	{
		// Leave the sun and sky as the day had them.
		ApplyDarkness( 0f );
		if ( sun.IsValid() ) { sun.LightColor = sunColour; sun.SkyColor = skyColour; sun.WorldRotation = sunAngle; }
		sky?.Destroy();
		sky = null;
		glow?.Destroy();
		glow = null;
		if ( Current == this ) Current = null;
	}

	/// So many hours go by at once. The host's.
	internal void Pass( float hours )
	{
		if ( !TimeOn ) return;
		clock = (clock + hours) % 24f;
		passed += hours;
		sinceTold = 100f;
	}

	protected override void OnUpdate()
	{
		var session = CitySession.Get( Scene );
		bool told = session.IsValid() && session.IsProxy;
		// The clock and the weather are the host's.
		float speed = told ? session.Clock.z : TimeOn ? ClockSpeed : 0f, fixedHour = told ? session.FixedHour : ConsoleHour;
		int fixedWeather = told ? session.FixedWeather : Weather;
		if ( told && session.ClockTold )
		{
			session.ClockTold = false;
			// It may have been told a while ago, to somebody who's just come.
			float since = MathF.Max( 0f, Time.Now - session.Clock.w ) * speed / 60f;
			clock = (session.Clock.x + since + 24f) % 24f;
			passed = session.Clock.y + since;
		}
		float hours = Time.Delta * speed / 60f;
		clock = (clock + hours + 24f) % 24f;
		passed = Math.Max( 0, passed + hours );
		if ( session.IsValid() && !told )
		{
			session.FixedHour = ConsoleHour;
			session.FixedWeather = Weather;
			if ( sinceTold > 5f || session.Clock.z != speed )
			{
				sinceTold = 0;
				session.Clock = new Vector4( clock, (float)passed, speed, Time.Now );
			}
		}
		float hour = fixedHour >= 0f ? fixedHour % 24f : clock;
		Now = hour;
		float dark = Darkness( hour );
		if ( MathF.Abs( dark - appliedDarkness ) > 0.001f ) ApplyDarkness( dark );
		if ( GTA3Mount.Current is { TimeCycle: { } cycle } host )
		{
			Sky = fixedWeather is >= 0 and <= 3 ? new WeatherNow( fixedWeather, fixedWeather, 0f ) : host.SkyTables.At( passed );
			var look = cycle.At( hour, Sky );
			ApplySun( hour, look, dark );
			sky ??= new MapSky( GameObject, host.SkyTables, host.EffectImage );
			sky.Update( look, hour, Sky );
			glow?.Update( dark, sky.FogEnd );
		}

		var camera = Scene.Camera;
		if ( camera is null ) return;
		var eye = camera.WorldPosition;

		if ( sinceAssigned > 0.15f )
		{
			sinceAssigned = 0;
			Assign( eye, hour );
		}
		LightLamps( eye, dark );

		// Each frame: pull the glow out of the lamp towards the camera, fade it with distance, flash it.
		float time = Time.Now;
		for ( int i = 0; i < coronas.Count; i++ )
		{
			int index = coronaLight[i];
			if ( index < 0 ) continue;
			var light = lights[index];
			var r = coronas[i];
			var toEye = eye - light.Position;
			float distance = toEye.Length;
			float far = light.Distance * Metre;
			float fade = 1f - Math.Clamp( (distance / far - 0.7f) / 0.3f, 0f, 1f );
			bool on = !broken[index] && IsOn( light.Mode, hour, time );
			float strength = on ? fade * (0.35f + 0.65f * dark) : 0f;
			r.GameObject.WorldPosition = light.Position + toEye / MathF.Max( distance, 1f ) * MathF.Min( 30f, distance * 0.5f );
			r.Color = new Color( light.Colour.r / 255f * strength, light.Colour.g / 255f * strength, light.Colour.b / 255f * strength, 1f );
		}
	}

	/// Gives the coronas to the nearest lights that are on.
	void Assign( Vector3 eye, float hour )
	{
		near.Clear();
		float time = Time.Now;
		for ( int i = 0; i < lights.Length; i++ )
		{
			var l = lights[i];
			if ( broken[i] || (l.Mode >= TrafficLights.FirstMode && !TrafficLights.IsOn( l.Mode, time )) ) continue;
			if ( l.Mode is 13 or 14 && !LiftBridge.Closed ) continue;
			bool nightOnly = l.Mode is 1 or 3 or 5 or 7 or 9 or 11 or 12;
			if ( nightOnly && !(hour >= 19f || hour < 7f) ) continue;
			float d = (l.Position - eye).LengthSquared;
			float far = l.Distance * Metre;
			if ( d > far * far ) continue;
			near.Add( (d, i) );
		}
		near.Sort( ( a, b ) => a.Distance.CompareTo( b.Distance ) );

		for ( int i = 0; i < coronas.Count; i++ )
		{
			bool use = i < near.Count;
			coronaLight[i] = use ? near[i].Index : -1;
			if ( use )
			{
				var l = lights[near[i].Index];
				float size = MathF.Max( l.Size, 0.5f ) * CoronaScale * Metre;
				coronas[i].Size = new Vector2( size, size );
			}
			if ( coronas[i].GameObject.Enabled != use ) coronas[i].GameObject.Enabled = use;
		}
	}

	/// At night, gives the real lights to the nearest lamps: bright nearby, fading to nothing at their
	/// reach. Every frame, or they'd dim in steps as you go past.
	void LightLamps( Vector3 eye, float dark )
	{
		near.Clear();
		if ( dark > 0f )
			foreach ( int index in lampLights )
			{
				if ( broken[index] ) continue;
				float d = (lights[index].Position - eye).Length, far = MathF.Min( LampDistance, lights[index].Distance ) * Metre;
				if ( d < far ) near.Add( (d, index) );
			}
		near.Sort( ( a, b ) => a.Distance.CompareTo( b.Distance ) );

		// With more about than there are lights for, they fade out where the first one left out is.
		float reach = near.Count > lamps.Count ? near[lamps.Count].Distance : float.MaxValue;
		if ( near.Count > lamps.Count ) near.RemoveRange( lamps.Count, near.Count - lamps.Count );

		// A lamp keeps the light it has.
		for ( int i = 0; i < lamps.Count; i++ )
		{
			int at = lampLight[i] < 0 ? -1 : near.FindIndex( n => n.Index == lampLight[i] );
			if ( at < 0 ) { lampLight[i] = -1; continue; }
			Light( i, near[at].Distance );
			near.RemoveAt( at );
		}
		for ( int i = 0; i < lamps.Count; i++ )
		{
			if ( lampLight[i] >= 0 ) continue;
			bool use = near.Count > 0;
			if ( use )
			{
				lampLight[i] = near[^1].Index;
				lamps[i].WorldPosition = lights[lampLight[i]].Position;
				lamps[i].Radius = lights[lampLight[i]].Range;
				Light( i, near[^1].Distance );
				near.RemoveAt( near.Count - 1 );
			}
			if ( lamps[i].GameObject.Enabled != use ) lamps[i].GameObject.Enabled = use;
		}

		void Light( int i, float distance )
		{
			var l = lights[lampLight[i]];
			float far = MathF.Min( reach, MathF.Min( LampDistance, l.Distance ) * Metre );
			float fade = 1f - Math.Clamp( (distance / far - 0.7f) / 0.3f, 0f, 1f );
			lamps[i].LightColor = new Color( l.Colour.r / 255f, l.Colour.g / 255f, l.Colour.b / 255f ) * (LampBrightness * dark * fade);
		}
	}

	/// The lights that get a real one: those that light their surroundings, one for a cluster (a double
	/// lamp's heads), or they add up to a glare. Always the same one, so the light doesn't hop between them.
	static int[] LampLights( PlacedLight[] lights )
	{
		const float Apart = 4f * Metre;
		static (int, int) Cell( Vector3 p ) => ((int)MathF.Floor( p.x / Apart ), (int)MathF.Floor( p.y / Apart ));
		var taken = new Dictionary<(int, int), List<int>>();
		var result = new List<int>();
		for ( int i = 0; i < lights.Length; i++ )
		{
			if ( lights[i].Range <= 0 ) continue;
			var (x, y) = Cell( lights[i].Position );
			bool covered = false;
			for ( int cx = x - 1; cx <= x + 1 && !covered; cx++ )
				for ( int cy = y - 1; cy <= y + 1 && !covered; cy++ )
					covered = taken.TryGetValue( (cx, cy), out var others ) && others.Any( o => (lights[o].Position - lights[i].Position).LengthSquared < Apart * Apart );
			if ( covered ) continue;
			result.Add( i );
			if ( !taken.TryGetValue( (x, y), out var here ) ) taken[(x, y)] = here = new List<int>();
			here.Add( i );
		}
		return result.ToArray();
	}

	/// Moves the sun across the sky as the game does, and lights the city with timecyc.dat's colours for the
	/// hour and the weather: its direct light is the sun's, gone once it's set, when a faint blue moon takes
	/// its place; its ambient light is the sky's, with some of the sky's own colour, less of it at night.
	void ApplySun( float hour, in SkyLook look, float dark )
	{
		MapWater.Lit( look );
		if ( !sun.IsValid() ) return;
		var towards = TimeCycle.SunDirection( hour );
		float height = towards.z, clouds = MathF.Max( Sky.Clouds, Sky.Fog );
		if ( height > 0f )
		{
			// Low, it's dim and orange; the file only starts on that at six.
			float strength = Math.Clamp( height / 0.25f, 0f, 1f ) * (1f - 0.75f * clouds);
			var tint = Color.Lerp( new Color( 1f, 0.6f, 0.32f ), Color.White, Math.Clamp( height / 0.5f + clouds * 0.5f, 0f, 1f ) );
			sun.LightColor = new Color( look.Direct.r * tint.r, look.Direct.g * tint.g, look.Direct.b * tint.b ) * strength;
			sun.WorldRotation = Rotation.LookAt( -towards.WithZ( MathF.Max( height, 0.08f ) ) );
		}
		else
		{
			sun.LightColor = new Color( 0.16f, 0.19f, 0.3f ) * (Math.Clamp( -height / 0.2f, 0f, 1f ) * (1f - 0.6f * clouds));
			sun.WorldRotation = Rotation.LookAt( new Vector3( 0.45f, 0.4f, -0.8f ) );
		}

		var day = look.Ambient * 0.72f + look.SkyTop * (0.12f + 0.12f * clouds);
		var night = look.Ambient * 0.26f + new Color( 0.012f, 0.025f, 0.075f );
		sun.SkyColor = Color.Lerp( day, night, dark ).WithAlpha( 1f );
		if ( CityRain.Flash ) sun.SkyColor = (sun.SkyColor + new Color( 0.55f, 0.6f, 0.75f ) * (0.4f + 0.6f * dark)).WithAlpha( 1f );
	}

	/// Turns down any other sky there is, and what's behind it, towards a blue moonlit night.
	void ApplyDarkness( float dark )
	{
		appliedDarkness = dark;

		// The sky: the camera's clear colour, and any 2D skybox's tint.
		if ( Scene is null ) return;
		foreach ( var camera in Scene.GetAllComponents<CameraComponent>() )
		{
			if ( !skies.TryGetValue( camera, out var day ) ) skies[camera] = day = camera.BackgroundColor;
			camera.BackgroundColor = Color.Lerp( day, new Color( 0.025f, 0.035f, 0.07f ), dark );
		}
		foreach ( var sky in Scene.GetAllComponents<SkyBox2D>() )
		{
			if ( sky == this.sky?.Box ) continue;
			if ( !skies.TryGetValue( sky, out var day ) ) skies[sky] = day = sky.Tint;
			sky.Tint = Color.Lerp( day, new Color( 0.03f, 0.035f, 0.06f ), dark );
		}
	}
}

/// A tobj placement: drawn only between the hours its .ide entry gives (night window glows, lit signs).
[Title( "GTA III Timed Object" ), Category( "GTA III" ), Icon( "schedule" )]
public sealed class TimedObject : Component
{
	[Property] public int On { get; set; }
	[Property] public int Off { get; set; } = 24;

	bool? shown;

	public static bool VisibleAt( int on, int off, float hour ) => on == off
		|| (on < off ? hour >= on && hour < off : hour >= on || hour < off);

	protected override void OnUpdate()
	{
		bool visible = VisibleAt( On, Off, MapLights.Now );
		if ( visible == shown ) return;
		shown = visible;
		// Disabled ones too: hidden is how the scene leaves the night ones.
		foreach ( var r in GetComponents<ModelRenderer>( true ) ) r.Enabled = visible;
	}
}

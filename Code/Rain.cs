using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// The game's rain, with its own pictures from particle.txd: streaks (raindrop4) further off, many to a sheet, single
/// drops close by, and where they land, rings (splash1 to 5) and spatters (splash_up1 and 2). The game scatters them
/// anew thirty times a second round the camera; here each falls through the city by itself, every frame, so they stay
/// put as the camera moves and turns. With it go its rain sound, the drumming on cars, and once it has set in,
/// lightning and thunder. Each player sees their own; how hard it rains goes by the same time for all.
sealed class CityRain
{
	const float Metre = DffModelLoader.Scale;
	const string Shader = "shaders/gta3_glow.shader";

	/// How often it's looked where drops land, seconds.
	const float Tick = 1f / 30f;

	/// Sheets of streaks and single drops, at most, and the box of air round the camera that each kind fills, metres: whatever leaves it on one side comes back in on the other.
	const int Sheets = 130, Drops = 560;
	static readonly Vector3 SheetBox = new( 44f, 44f, 26f ), DropBox = new( 11f, 11f, 9f );

	/// How far a sheet reaches sideways and up, metres.
	const float SheetWide = 5f, SheetHigh = 6.5f;

	/// How fast it comes down, metres a second, and how much wind there is, sideways for each metre down.
	const float SheetFall = 17f, DropFall = 11f;

	/// How much light streaks, drops, and what splashes up add to what's behind them, which is to be seen through all of it: as
	/// the game's particle.cfg has them, a drop is twice as bright as a splash.
	const float StreakShine = 0.5f, DropShine = 0.42f, SplashShine = 0.3f;

	/// The most splashes and drops at once.
	const int Most = 360;

	/// How far round a place ahead of the camera it's looked where drops land, and how far round that they do, metres.
	const float SplashReach = 7f, SplashSpread = 2f, SplashAhead = 3f;

	static readonly string[] Pictures = { "raindrop1", "raindrop2", "raindrop3", "raindrop4", "splash1", "splash2", "splash3", "splash4", "splash5", "splash_up1", "splash_up2" };
	const int Cell = 64, Across = 4, Down = 3, FirstRing = 4, FirstSpatter = 9;

	struct Splash { public Vector3 At; public float Born; public bool Up; }

	readonly GameObject root;
	readonly List<Splash> splashes = new();
	readonly Vertex[] sheetVertices = new Vertex[Sheets * 12], spriteVertices = new Vertex[(Most + Drops) * 6];
	static readonly Vector3[] sheetPlaces = Scatter( Sheets, 11 ), dropPlaces = Scatter( Drops, 12 );
	int sheetsDrawn, spritesDrawn;
	// New every frame, which a mesh isn't for: once drawn, it stays as it was.
	SceneDynamicObject sheetObject, spriteObject;
	readonly List<Material> materials = new();
	readonly Texture streaks, pictures;
	readonly SfxVoice sound = new( "rain", 100f, 0.6f ), drumming = new( "car_rain_1", 22f, 2f );
	float strength, since;
	Vector3 fallen;
	float flashFor, flashChange, flashed, thunderAt;
	int thunderLength;
	CarBody nearCar;
	TimeSince sinceCar = 10f;

	/// How hard it's raining, 0 to 1.
	public static float Strength { get; private set; }

	/// There's lightning this moment.
	public static bool Flash { get; private set; }

	public static CityRain Create( GameObject parent, GTA3Mount host )
	{
		if ( !Materials.HasShader( Shader ) || host.EffectTexture( "raindrop4" ) is not { IsValid: true } streaks ) return null;
		return new CityRain( parent, streaks, Atlas( host ) );
	}

	/// The pictures side by side.
	static Texture Atlas( GTA3Mount host )
	{
		var rgba = new byte[Across * Cell * Down * Cell * 4];
		for ( int i = 0; i < Pictures.Length; i++ )
		{
			if ( host.EffectImage( Pictures[i] ) is not { } image ) continue;
			for ( int y = 0; y < Cell; y++ )
				for ( int x = 0; x < Cell; x++ )
				{
					// An empty edge, so they don't run into each other further off.
					if ( x < 1 || y < 1 || x >= Cell - 1 || y >= Cell - 1 ) continue;
					int from = (y * image.Height / Cell * image.Width + x * image.Width / Cell) * 4;
					int to = ((i / Across * Cell + y) * Across * Cell + i % Across * Cell + x) * 4;
					for ( int c = 0; c < 4; c++ ) rgba[to + c] = image.Rgba[from + c];
				}
		}
		return Texture.Create( Across * Cell, Down * Cell ).WithName( "gta3_rain" ).WithData( rgba ).Finish();
	}

	CityRain( GameObject parent, Texture streaks, Texture pictures )
	{
		this.streaks = streaks;
		this.pictures = pictures;
		root = new GameObject( parent, true, "Rain" );
		root.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		root.WorldTransform = global::Transform.Zero;
	}

	/// So many places in a box a metre across.
	static Vector3[] Scatter( int count, int seed )
	{
		var random = new Random( seed );
		return Enumerable.Range( 0, count ).Select( _ => new Vector3( random.NextSingle(), random.NextSingle(), random.NextSingle() ) ).ToArray();
	}

	SceneDynamicObject Object( string name, Texture texture )
	{
		var material = Material.Create( name, Shader, true );
		material.SetFeature( "F_ADDITIVE_BLEND", 1 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		material.Set( "Color", texture );
		material.Set( "NearShare", 1f );
		material.Set( "Strength", 1f );
		materials.Add( material );
		return new SceneDynamicObject( root.Scene.SceneWorld ) { Material = material, Transform = global::Transform.Zero, Bounds = BBox.FromPositionAndSize( Vector3.Zero, 400000f ) };
	}

	static void Draw( SceneDynamicObject what, Span<Vertex> vertices )
	{
		what.RenderingEnabled = vertices.Length > 0;
		what.Init( Graphics.PrimitiveType.Triangles );
		what.AddVertex( vertices );
	}

	/// How hard it ought to rain: half to begin with, then, every sixteen seconds, a little, half, most and all of it, and
	/// in the hours after none, a third, two thirds and all. Weather that's been set to rain doesn't stop in between.
	static float Wanted( WeatherNow sky )
	{
		if ( sky.To != 2 ) return 0f;
		int step = (int)((long)(Time.Now * 1000f) >> 14 & 3);
		if ( sky.From != 2 ) return sky.Blend < 0.4f ? 0.5f : 0.25f + step * 0.25f;
		return MapLights.Weather == 2 ? MathF.Max( step, 2 ) * 0.33f : step * 0.33f;
	}

	/// <param name="roof">How high what the rain lands on is, at a place.</param>
	public void Update( CameraComponent camera, WeatherNow sky, float daylight, Func<Vector3, float> roof )
	{
		var eye = camera.WorldPosition;
		strength = strength.Approach( Wanted( sky ), Time.Delta * 0.15f );
		Strength = strength;
		Lightning( sky.From == 2 && sky.To == 2, eye );

		bool raining = strength > 0.01f, covered = raining && roof( eye ) > eye.z + 20f;
		sound.Update( eye, strength * (covered ? 0.2f : 0.45f) );
		Drum( eye );
		if ( !raining )
		{
			if ( sheetObject is not null ) sheetObject.RenderingEnabled = spriteObject.RenderingEnabled = false;
			splashes.Clear();
			since = 0f;
			return;
		}
		// Only once it rains: along with the city the shader isn't quite there yet, and the materials forget what they're told.
		sheetObject ??= Object( "gta3_rain_streaks", streaks );
		spriteObject ??= Object( "gta3_rain_drops", pictures );
		// Light's added here the way it is in life, and so counts for less against anything bright than in the game.
		foreach ( var material in materials ) material.Set( "Strength", 2.2f + 5f * daylight );

		since = MathF.Min( since + Time.Delta, 3f * Tick );
		var turn = camera.WorldRotation;
		if ( since > Tick )
		{
			since -= Tick;
			Land( eye, turn, covered, roof );
		}
		// The wind veers a little, slowly.
		var wind = new Vector3( 0.16f + 0.08f * MathF.Sin( Time.Now * 0.23f ), 0.12f + 0.08f * MathF.Sin( Time.Now * 0.17f + 2f ), 0f );
		fallen += (wind + Vector3.Down) * Time.Delta;
		// As far as it takes for every box to have come round the same.
		if ( fallen.z < -4000f ) fallen = Vector3.Zero;
		DrawSheets( eye, turn, wind, covered );
		DrawSprites( eye, turn, wind, covered );
	}

	/// Where one of them is now: its place in the box, however far it has fallen, on whichever side of the camera that's nearest.
	static Vector3 Place( Vector3 place, Vector3 box, Vector3 moved, Vector3 eye )
	{
		static float Round( float at, float eye, float size ) => eye + (at - eye) - size * MathF.Floor( (at - eye) / size + 0.5f );
		var at = place * box + moved;
		eye /= Metre;
		return new Vector3( Round( at.x, eye.x, box.x ), Round( at.y, eye.y, box.y ), Round( at.z, eye.z, box.z ) ) * Metre;
	}

	/// Nothing at the sides of the box, where they come in and go out, all of it in the middle.
	static float Inside( Vector3 from, Vector3 box )
	{
		from /= Metre;
		float edge = MathF.Max( MathF.Sqrt( from.x * from.x + from.y * from.y ) / (box.x * 0.5f), MathF.Abs( from.z ) / (box.z * 0.5f) );
		return Math.Clamp( (1f - edge) * 4f, 0f, 1f );
	}

	static Color32 Bright( float share )
	{
		share = Math.Clamp( share, 0f, 1f );
		return new Color32( (byte)(200 * share), (byte)(200 * share), (byte)(255 * share), 255 );
	}

	void DrawSheets( Vector3 eye, Rotation turn, Vector3 wind, bool covered )
	{
		sheetsDrawn = 0;
		int count = covered ? 0 : (int)(sheetPlaces.Length * MathF.Min( 1f, 0.35f + strength * 0.65f ));
		var down = (wind + Vector3.Down).Normal;
		var none = new Color32( 0, 0, 0, 0 );
		for ( int i = 0; i < count; i++ )
		{
			var at = Place( sheetPlaces[i], SheetBox, fallen * SheetFall, eye );
			var away = at - eye;
			// Those close by are the single drops' business.
			float share = strength * StreakShine * Inside( away, SheetBox ) * Math.Clamp( (away.Length / Metre - 4f) / 4f, 0f, 1f );
			if ( share < 0.01f || away.Dot( turn.Forward ) < -SheetHigh * Metre ) continue;
			// Upright along the way it falls, and square to whoever's looking.
			var side = down.Cross( away ).Normal;
			if ( side.Length < 0.5f ) continue;
			Vector3 up = -down * SheetHigh * Metre, right = side * SheetWide * Metre;
			float u = 5.5f, w = 5.5f, du = sheetPlaces[i].x * 7f, dv = sheetPlaces[i].y * 7f;
			var top = At( at + up, none, u * 0.5f + du, -w * 0.5f + dv );
			var left = At( at - right, none, du, dv );
			var middle = At( at, Bright( share ), u * 0.5f + du, dv );
			var other = At( at + right, none, u + du, dv );
			var bottom = At( at - up, none, u * 0.5f + du, w * 0.5f + dv );
			foreach ( var v in new[] { top, middle, left, top, other, middle, left, middle, bottom, middle, other, bottom } ) sheetVertices[sheetsDrawn++] = v;
		}
		Draw( sheetObject, sheetVertices.AsSpan( 0, sheetsDrawn ) );
	}

	static Vertex At( Vector3 position, Color32 colour, float u, float v ) => new()
	{
		Position = position,
		Normal = Vector3.Up,
		Tangent = new Vector4( 1, 0, 0, 1 ),
		TexCoord0 = new Vector4( u, v, 0, 0 ),
		Color = colour,
	};

	/// Drops land round about a few metres ahead.
	void Land( Vector3 eye, Rotation turn, bool covered, Func<Vector3, float> roof )
	{
		float now = Time.Now;
		splashes.RemoveAll( s => now - s.Born > (s.Up ? 0.1f : 0.25f) || s.Born > now );
		if ( covered || strength <= 0.1f ) return;
		var ahead = eye + turn.Forward * SplashAhead * Metre;
		int looks = (int)(3f * strength) + 1, each = (int)(3f * strength) + 4;
		for ( int i = 0; i < looks; i++ )
		{
			var spot = ahead + new Vector3( Random.Shared.Float( -SplashReach, SplashReach ), Random.Shared.Float( -SplashReach, SplashReach ), 0f ) * Metre;
			float floor = roof( spot );
			for ( int j = 0; j < each && splashes.Count < Most; j++ )
				splashes.Add( new Splash { At = (spot + new Vector3( Random.Shared.Float( -SplashSpread, SplashSpread ), Random.Shared.Float( -SplashSpread, SplashSpread ), 0f ) * Metre).WithZ( floor + 0.1f * Metre ), Born = now, Up = Random.Shared.Next( 2 ) == 0 } );
		}
	}

	void DrawSprites( Vector3 eye, Rotation turn, Vector3 wind, bool covered )
	{
		float now = Time.Now;
		spritesDrawn = 0;
		foreach ( var s in splashes )
		{
			float t = Math.Clamp( (now - s.Born) / (s.Up ? 0.1f : 0.25f), 0f, 0.99f );
			int picture = s.Up ? FirstSpatter + (int)(t * 2f) : FirstRing + (int)(t * 5f);
			float half = (s.Up ? 0.1f : 0.08f) * Metre;
			Sprite( picture, s.At, turn.Right * half, turn.Up * half, Bright( SplashShine ) );
		}

		var down = (wind + Vector3.Down).Normal;
		int count = covered ? 0 : (int)(dropPlaces.Length * MathF.Min( 1f, 0.3f + strength * 0.7f ));
		for ( int i = 0; i < count; i++ )
		{
			var at = Place( dropPlaces[i], DropBox, fallen * DropFall, eye );
			var away = at - eye;
			float share = DropShine * Inside( away, DropBox ) * Math.Clamp( (away.Length / Metre - 0.7f) / 0.8f, 0f, 1f );
			if ( share < 0.01f || away.Dot( turn.Forward ) < 0f ) continue;
			var side = down.Cross( away ).Normal;
			Sprite( i & 3, at, side * (0.05f * Metre), -down * (0.16f * Metre), Bright( share ) );
		}
		Draw( spriteObject, spriteVertices.AsSpan( 0, spritesDrawn ) );
	}

	void Sprite( int picture, Vector3 at, Vector3 right, Vector3 up, Color32 colour )
	{
		if ( spritesDrawn + 6 > spriteVertices.Length ) return;
		float u = picture % Across / (float)Across, v = picture / Across / (float)Down;
		const float W = 1f / Across, H = 1f / Down;
		var a = At( at - right + up, colour, u, v );
		var b = At( at + right + up, colour, u + W, v );
		var c = At( at + right - up, colour, u + W, v + H );
		var d = At( at - right - up, colour, u, v + H );
		foreach ( var corner in new[] { a, b, c, a, c, d } ) spriteVertices[spritesDrawn++] = corner;
	}

	/// The rain on the nearest car.
	void Drum( Vector3 eye )
	{
		if ( sinceCar > 0.5f )
		{
			sinceCar = 0;
			nearCar = strength > 0.01f ? root.Scene.GetAllComponents<CarBody>().Where( c => (c.WorldPosition - eye).Length < 22f * Metre ).MinBy( c => (c.WorldPosition - eye).LengthSquared ) : null;
		}
		drumming.Update( nearCar.IsValid() ? nearCar.WorldPosition : eye, nearCar.IsValid() ? strength * 0.35f : 0f );
	}

	/// Now and then a flicker, and the thunder after it: the shorter, the further off and the later.
	void Lightning( bool stormy, Vector3 eye )
	{
		if ( thunderAt > 0f && Time.Now > thunderAt )
		{
			thunderAt = 0f;
			var sample = thunderLength < 10 ? "explosion_2" : "explosion_1";
			int rate = GTA3Mount.Current?.SampleRate( sample ) ?? 0;
			Sfx.Play( sample, eye + new Vector3( Random.Shared.Float( -9f, 9f ), Random.Shared.Float( -9f, 9f ), 15f ) * Metre, Random.Shared.Float( 0.4f, 0.6f ), rate > 0 ? 4000f / rate : 0.3f, 300f );
		}
		if ( !stormy ) { Flash = false; flashFor = 0f; return; }

		flashChange += Time.Delta;
		if ( flashFor <= 0f )
		{
			// About every five seconds, as the game has it.
			if ( Random.Shared.Float( 0f, 1f ) > Time.Delta * 30f * 200f / 32768f ) return;
			flashFor = Random.Shared.Float( 0.05f, 0.66f );
			flashed = flashChange = 0f;
			Flash = true;
			return;
		}
		flashed += Time.Delta;
		if ( flashed >= flashFor )
		{
			thunderLength = Math.Clamp( (int)(flashed * 30f), 1, 20 );
			thunderAt = Time.Now + 0.15f * (20 - thunderLength);
			flashFor = 0f;
			Flash = false;
		}
		else if ( flashChange > 0.05f && Random.Shared.Float( 0f, 1f ) < Time.Delta * 15f ) { Flash = !Flash; flashChange = 0f; }
	}

	public void Destroy()
	{
		sound.Stop();
		drumming.Stop();
		sheetObject?.Delete();
		spriteObject?.Delete();
		root?.Destroy();
		Strength = 0f;
		Flash = false;
	}
}

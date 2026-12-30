using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;

namespace GTA3;

/// What the sky and light are like at an hour: a line of data/timecyc.dat, colours 0 to 1, distances in metres.
public readonly record struct SkyLook( Color Ambient, Color Direct, Color SkyTop, Color SkyBottom, Color SunCore, Color SunGlow, float SunSize, float FarClip, float FogStart, Color LowClouds, Color CloudTops, Color CloudBottoms )
{
	public static SkyLook Lerp( in SkyLook a, in SkyLook b, float t ) => new(
		Color.Lerp( a.Ambient, b.Ambient, t ), Color.Lerp( a.Direct, b.Direct, t ),
		Color.Lerp( a.SkyTop, b.SkyTop, t ), Color.Lerp( a.SkyBottom, b.SkyBottom, t ),
		Color.Lerp( a.SunCore, b.SunCore, t ), Color.Lerp( a.SunGlow, b.SunGlow, t ),
		a.SunSize + (b.SunSize - a.SunSize) * t, a.FarClip + (b.FarClip - a.FarClip) * t, a.FogStart + (b.FogStart - a.FogStart) * t,
		Color.Lerp( a.LowClouds, b.LowClouds, t ), Color.Lerp( a.CloudTops, b.CloudTops, t ), Color.Lerp( a.CloudBottoms, b.CloudBottoms, t ) );
}

/// The weather at a moment, on its way from one kind (0 sunny, 1 cloudy, 2 rainy, 3 foggy) to the next.
public readonly record struct WeatherNow( int From, int To, float Blend )
{
	float Mix( Func<int, float> of ) => of( From ) + (of( To ) - of( From )) * Blend;

	/// How overcast it is, 0 to 1.
	public float Clouds => Mix( w => w is 1 or 2 ? 1f : 0f );
	public float Fog => Mix( w => w == 3 ? 1f : 0f );

	/// How hard it rains: it starts once the clouds are there, and stops before they go.
	public float Rain => Math.Clamp( Mix( w => w == 2 ? 1f : 0f ) * 2f - 1f, 0f, 1f );
	public float Wind => Mix( w => w switch { 0 => 0.25f, 1 => 0.7f, 2 => 1f, _ => 0f } );
}

/// What the game keeps in gta3.exe about its sky: where the clouds and the stars are, and the
/// weather for each of 64 hours, over and over.
public sealed class SkyTables
{
	public Vector3[] LowClouds = Array.Empty<Vector3>(), Clouds = Array.Empty<Vector3>();

	/// The stars that aren't there by chance: across, up, and their size.
	public Vector3[] Stars = Array.Empty<Vector3>();
	public int[] Weather = { 0 };

	/// The tables are found by how they start; whatever isn't there stays empty.
	public static SkyTables Read( ReadOnlySpan<byte> exe )
	{
		var result = new SkyTables();
		int clouds = Find( exe, 1f, 0.7f, 0f, -0.7f, -1f, -0.7f, 0f, 0.7f, 0.8f );
		if ( clouds > 0 && clouds + 183 * 4 <= exe.Length )
		{
			result.LowClouds = Table( exe, clouds, 12 );
			result.Clouds = Table( exe, clouds + 36 * 4, 37 );
			result.Stars = Table( exe, clouds + 147 * 4, 9 );
		}

		var start = new ushort[] { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 1, 0, 0, 0, 1, 3, 3, 1 };
		var bytes = new byte[start.Length * 2];
		for ( int i = 0; i < start.Length; i++ ) bytes[i * 2] = (byte)start[i];
		int list = exe.IndexOf( bytes ) - 16;
		if ( list > 0 && list + 128 <= exe.Length )
		{
			result.Weather = new int[64];
			for ( int i = 0; i < 64; i++ ) result.Weather[i] = Math.Min( (int)Rw.U16( exe, list + i * 2 ), 3 );
		}
		return result;
	}

	static int Find( ReadOnlySpan<byte> exe, params float[] start )
	{
		var bytes = new byte[start.Length * 4];
		for ( int i = 0; i < start.Length; i++ ) BitConverter.TryWriteBytes( bytes.AsSpan( i * 4 ), start[i] );
		return exe.IndexOf( bytes );
	}

	/// All the xs, then all the ys, then all the zs.
	static Vector3[] Table( ReadOnlySpan<byte> exe, int at, int count )
	{
		var result = new Vector3[count];
		for ( int i = 0; i < count; i++ ) result[i] = new Vector3( Rw.F32( exe, at + i * 4 ), Rw.F32( exe, at + (count + i) * 4 ), Rw.F32( exe, at + (count * 2 + i) * 4 ) );
		return result;
	}

	/// The weather so many game hours in: a kind an hour, each turning into the next.
	public WeatherNow At( double hours )
	{
		long hour = (long)Math.Floor( hours );
		return new WeatherNow( Weather[hour % Weather.Length], Weather[(hour + 1) % Weather.Length], (float)(hours - hour) );
	}
}

/// data/timecyc.dat: 24 lines, an hour each, for each of four kinds of weather (sunny, cloudy,
/// rainy, foggy): ambient, direct light, sky top, sky bottom, sun core and corona colours, the
/// sun's size, two sprite sizes, three shadow strengths, far clip, fog start, the light on the
/// ground, and the colours of the low clouds and of the others' tops and bottoms.
public sealed class TimeCycle
{
	const int Hours = 24;
	readonly List<SkyLook> looks = new();

	public int Weathers => looks.Count / Hours;

	public static TimeCycle Read( string text )
	{
		var result = new TimeCycle();
		foreach ( var raw in text.Split( '\n' ) )
		{
			var line = raw.Trim();
			if ( line.Length == 0 || line.StartsWith( "//" ) ) continue;
			var f = line.Split( new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );
			if ( f.Length < 26 ) continue;
			float F( int i ) => i < f.Length ? float.Parse( f[i], NumberStyles.Float, CultureInfo.InvariantCulture ) : 0f;
			Color C( int i ) => new( F( i ) / 255f, F( i + 1 ) / 255f, F( i + 2 ) / 255f );
			try { result.looks.Add( new SkyLook( C( 0 ), C( 3 ), C( 6 ), C( 9 ), C( 12 ), C( 15 ), F( 18 ), F( 24 ), F( 25 ), C( 27 ), C( 30 ), C( 33 ) ) ); }
			catch ( FormatException ) { }
		}
		return result;
	}

	/// The look at an hour of the day (0 to 24), between the lines either side of it.
	public SkyLook At( float hour, int weather )
	{
		weather = Math.Clamp( weather, 0, Math.Max( 0, Weathers - 1 ) );
		hour = ((hour % Hours) + Hours) % Hours;
		int a = (int)hour % Hours, b = (a + 1) % Hours;
		return SkyLook.Lerp( looks[weather * Hours + a], looks[weather * Hours + b], hour - MathF.Floor( hour ) );
	}

	public SkyLook At( float hour, in WeatherNow weather ) =>
		weather.From == weather.To ? At( hour, weather.From ) : SkyLook.Lerp( At( hour, weather.From ), At( hour, weather.To ), weather.Blend );

	/// Towards the sun at an hour, as the game works it out: up at about five, highest at noon, down before seven.
	public static Vector3 SunDirection( float hour )
	{
		float angle = hour / Hours * MathF.PI * 2f;
		return new Vector3( 0.7f + MathF.Sin( angle ), -0.7f, 0.2f - MathF.Cos( angle ) ).Normal;
	}
}

/// The sky and the haze for the hour and the weather, as the game draws them: timecyc.dat's gradient
/// from the horizon up, the sun, the moon and stars at night, and particle.txd's clouds where gta3.exe
/// puts them, in timecyc.dat's colours. The game has no sky texture: this paints one, again and again.
sealed class MapSky
{
	const int Size = 384, Pixels = Size * Size * 6, Shades = 512;

	/// How far up the sky the horizon's colour reaches, as the sine of the angle.
	const float Gradient = 0.55f;

	/// How fast the clouds go round in a full wind, radians a second.
	const float Drift = 0.006f;

	/// Each face's middle and how directions change across and down it.
	static readonly (Vector3 Middle, Vector3 Across, Vector3 Down)[] Faces =
	{
		(new( 1, 0, 0 ), new( 0, 0, -1 ), new( 0, -1, 0 )),
		(new( -1, 0, 0 ), new( 0, 0, 1 ), new( 0, -1, 0 )),
		(new( 0, 1, 0 ), new( 1, 0, 0 ), new( 0, 0, 1 )),
		(new( 0, -1, 0 ), new( 1, 0, 0 ), new( 0, 0, -1 )),
		(new( 0, 0, 1 ), new( 1, 0, 0 ), new( 0, -1, 0 )),
		(new( 0, 0, -1 ), new( -1, 0, 0 ), new( 0, -1, 0 )),
	};

	static Vector3[] directions;
	static short[] heights;
	static byte[] stars;

	readonly GameObject root;
	readonly SkyTables tables;
	readonly Func<string, TxdTexture> image;
	readonly Material material;
	readonly Fog fog;
	Texture texture, previous;

	/// The drawn sky's colour along the horizon, once there's one; whether the haze has taken it on.
	Color? horizon;
	bool tinted;

	/// The sky's own, which draws the night itself: nothing else should dim it.
	public SkyBox2D Box { get; }

	Task<byte[]> drawing;
	float drawnHour = -100f, drawnRound, round, spin;
	WeatherNow drawnWeather;

	// Only the drawing touches these.
	float[] light;
	byte[] output;
	TxdTexture[] low;
	TxdTexture cloud, edge, moon, star;

	public MapSky( GameObject parent, SkyTables tables, Func<string, TxdTexture> image )
	{
		this.tables = tables;
		this.image = image;
		root = new GameObject( parent, true, "Sky" );
		root.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		material = Material.Create( "gta3_sky", "shaders/sky.shader", true );
		// 8-bit RGB, read as sRGB.
		material.SetFeature( "F_TEXTURE_FORMAT2", 1 );

		// The scene's own light is what lights the ground: a new sky every few seconds shouldn't.
		Box = root.Components.Create<SkyBox2D>( false );
		Box.SkyIndirectLighting = false;
		Box.SkyMaterial = material;

		fog = root.Components.Create<Fog>();
		fog.Mode = Sandbox.Rendering.FogMode.Distance;
		fog.DistanceEnabled = true;
		fog.HeightEnabled = false;
		fog.ColorSource = FogColorSource.Constant;
		fog.FalloffExponent = 1.1f;
		fog.MaximumOpacity = 0.9f;
		fog.SkyAffect = 0f;
		// It would light the haze beyond the sky's colour, and by the moon too: towers would stand out pale in thick fog.
		fog.SunLightingEnabled = false;
	}

	/// How far away the haze is at its thickest, inches.
	public float FogEnd { get; private set; } = 2700f * DffModelLoader.Scale;

	/// What the distance fades into: the sky's colour at the horizon, but never as black as the file has it on a clear
	/// night, when nothing of the haze would show; the city's own light keeps it a dusky blue.
	static Color Haze( in SkyLook look ) => new( MathF.Max( look.SkyBottom.r, 0.11f ), MathF.Max( look.SkyBottom.g, 0.12f ), MathF.Max( look.SkyBottom.b, 0.17f ) );

	public void Update( in SkyLook look, float hour, in WeatherNow weather )
	{
		// The haze is mixed in linear light, the sky's picture is sRGB: the same colour takes converting.
		static float Linear( float c ) => MathF.Pow( MathF.Max( c, 0f ), 2.2f );
		// The horizon as it was last drawn, clouds and all, so that far hills and towers melt into it.
		var haze = horizon ?? Haze( look );
		var wanted = new Color( Linear( haze.r ), Linear( haze.g ), Linear( haze.b ) );
		fog.Color = tinted ? Color.Lerp( fog.Color, wanted, MathF.Min( 1f, Time.Delta * 2f ) ) : wanted;
		tinted |= horizon is not null;
		// The game's own distances for the hour and the weather, a little further, for the skyline: clear weather's 2 km
		// goes furthest, rain and fog close in.
		// It's a little thicker at night, when there's less to see it by.
		FogEnd = look.FarClip * (1.35f - 0.3f * MapLights.Darkness( hour )) * DffModelLoader.Scale;
		fog.DistanceRange = new Vector2( MathF.Max( look.FogStart, 60f ) * (1f - 0.7f * weather.Fog) * DffModelLoader.Scale, FogEnd );
		fog.MaximumOpacity = 0.9f + 0.1f * weather.Fog;

		round = (round + weather.Wind * Drift * Time.Delta) % (MathF.PI * 2f);
		spin = (spin + weather.Wind * Drift * 0.5f * Time.Delta) % (MathF.PI * 2f);

		// Not in the ground by the subway.
		if ( Box.Enabled == CityDetail.Buried && texture is not null ) Box.Enabled = !CityDetail.Buried;

		if ( drawing is { IsCompleted: true } )
		{
			if ( drawing.IsCompletedSuccessfully ) Show( drawing.Result );
			else Log.Warning( $"GTA III sky: {drawing.Exception?.InnerException?.Message}" );
			drawing = null;
		}

		float moved = MathF.Abs( hour - drawnHour );
		bool stale = MathF.Min( moved, 24f - moved ) >= 0.05f || MathF.Abs( round - drawnRound ) > 0.004f
			|| weather.From != drawnWeather.From || weather.To != drawnWeather.To || MathF.Abs( weather.Blend - drawnWeather.Blend ) > 0.02f;
		if ( drawing is not null || !stale ) return;
		drawnHour = hour;
		drawnRound = round;
		drawnWeather = weather;
		var (l, w, r, s) = (look, weather, round, spin);
		drawing = GameTask.RunInThreadAsync( () => Draw( l, hour, w, r, s ) );
	}

	void Show( byte[] pixels )
	{
		previous?.Dispose();
		previous = texture;
		texture = Texture.CreateCube( Size, Size, ImageFormat.RGBA8888 ).WithName( "gta3_sky" ).WithData( pixels ).Finish();
		material.Set( "SkyTexture", texture );
		if ( !Box.Enabled && !CityDetail.Buried ) Box.Enabled = true;
	}

	public void Destroy()
	{
		root?.Destroy();
		texture?.Dispose();
		previous?.Dispose();
		texture = previous = null;
	}

	/// On a worker thread, one at a time.
	byte[] Draw( SkyLook look, float hour, WeatherNow weather, float round, float spin )
	{
		Prepare();
		if ( light is null )
		{
			light = new float[Pixels * 3];
			output = new byte[Pixels * 4];
			low = new[] { image( "cloud1" ), image( "cloud2" ), image( "cloud3" ) };
			cloud = image( "cloudmasked" );
			edge = image( "cloudhilit" );
			moon = image( "coronamoon" );
			star = image( "coronastar" );
		}

		float covered = MathF.Max( weather.Clouds, weather.Fog ), clear = 1f - covered;
		var sun = TimeCycle.SunDirection( hour );

		var haze = Haze( look );
		var shades = new Color[Shades];
		for ( int i = 0; i < Shades; i++ )
		{
			float up = i / (Shades - 1f) * 2f - 1f;
			float t = Math.Clamp( up / Gradient, 0f, 1f );
			// The haze lies along the horizon, so that what fades into it leaves no edge against the sky.
			shades[i] = Color.Lerp( haze, Color.Lerp( look.SkyBottom, look.SkyTop, t * (2f - t) ), Math.Clamp( up / 0.2f, 0f, 1f ) );
		}

		// The sun fades out as it sets, and behind clouds. The stars are out from ten to five.
		float sunlight = (1f - 0.9f * covered) * Math.Clamp( (sun.z + 0.12f) / 0.15f, 0f, 1f );
		float starlight = clear * (hour >= 12f ? Math.Clamp( (hour - 21f) / 2f, 0f, 1f ) : Math.Clamp( (6f - hour) / 1.5f, 0f, 1f ));
		float core = 1f - 0.00025f * MathF.Max( 1f, look.SunSize );
		for ( int i = 0; i < Pixels; i++ )
		{
			var c = shades[heights[i]];
			float d = Vector3.Dot( directions[i], sun );
			if ( sunlight > 0f && d > 0.7f && directions[i].z > -0.05f )
			{
				float glow = MathF.Pow( (d - 0.7f) / 0.3f, 6f ) * 0.35f * sunlight;
				float disc = Math.Clamp( (d - core) / (1f - core) * 3f, 0f, 1f ) * sunlight;
				c = new Color( c.r + look.SunCore.r * glow, c.g + look.SunCore.g * glow, c.b + look.SunCore.b * glow );
				c = Color.Lerp( c, new Color( 1f, 0.97f, 0.88f ), disc );
			}
			float s = stars[i] / 255f * starlight;
			light[i * 3] = c.r + s;
			light[i * 3 + 1] = c.g + s;
			light[i * 3 + 2] = c.b + s;
		}

		// The moon comes and goes over six hours, fullest at three.
		float moonlight = clear * (1f - MathF.Abs( hour - 3f ) / 3f);
		if ( moonlight > 0f )
		{
			// Its picture is a dull grey, which the game's own screen made more of.
			var white = Color.White * (MathF.Min( 1f, moonlight * 1.6f ) * 4.5f);
			Sprite( moon, new Vector3( 0f, -100f, 30f ), 5f, 5f, 0f, white, white, 1f, true );
		}

		// Nine stars in the shape of an R, and a big one by them: the makers' initial.
		if ( starlight > 0f )
		{
			var white = Color.White * starlight;
			foreach ( var s in tables.Stars )
				Sprite( star, new Vector3( 100f, -90f * s.x, 10f + 80f * s.y ), 1.6f * s.z, 1.6f * s.z, 0f, white, white, 1f, true );
			if ( tables.Stars.Length > 0 ) Sprite( star, new Vector3( 100f, 100f, 25f ), 5f, 5f, 0f, white, white, 1f, true );
		}

		// Long thin ones low down, adding light; gone when it's overcast.
		if ( clear > 0f )
			for ( int i = 0; i < tables.LowClouds.Length; i++ )
			{
				var at = tables.LowClouds[i];
				var c = look.LowClouds * clear;
				Sprite( low[i % 3], new Vector3( 800f * at.x, 800f * at.y, 60f * at.z + 40f ), 320f, 40f, 0f, c, c, 1f, true );
			}

		// The big soft ones, going round with the wind: brighter towards the sun, with a lit edge near it.
		float thick = 160f / 255f * (1f - weather.Fog);
		if ( thick > 0f )
		{
			var (sin, cos) = MathF.SinCos( round );
			foreach ( var o in tables.Clouds )
			{
				var at = new Vector3( 2f * (o.x * cos + o.y * sin), 2f * (o.x * sin - o.y * cos), 40f * o.z + 40f );
				float near = Math.Clamp( (at.Normal.Dot( sun ) - 0.6f) / 0.4f, 0f, 1f ) * clear * Math.Clamp( sun.z * 5f, 0f, 1f );
				var warm = new Color( 1f, 190f / 255f, 190f / 255f );
				Sprite( cloud, at, 55f, 55f, spin, Color.Lerp( look.CloudTops, warm, near ), Color.Lerp( look.CloudBottoms, warm, near ), thick, false );
				if ( near > 0.3f )
				{
					var rim = warm * ((near - 0.3f) * 0.8f);
					Sprite( edge, at, 55f, 55f, spin, rim, rim, 1f, true );
				}
			}
		}

		for ( int i = 0; i < Pixels; i++ )
		{
			output[i * 4] = (byte)(Math.Clamp( light[i * 3], 0f, 1f ) * 255f);
			output[i * 4 + 1] = (byte)(Math.Clamp( light[i * 3 + 1], 0f, 1f ) * 255f);
			output[i * 4 + 2] = (byte)(Math.Clamp( light[i * 3 + 2], 0f, 1f ) * 255f);
			output[i * 4 + 3] = 255;
		}

		// What the distance fades into: this sky, along the horizon.
		double hr = 0, hg = 0, hb = 0;
		int along = 0;
		for ( int i = 0; i < Pixels; i += 3 )
		{
			if ( directions[i].z is < 0.01f or > 0.09f ) continue;
			hr += output[i * 4]; hg += output[i * 4 + 1]; hb += output[i * 4 + 2];
			along++;
		}
		horizon = new Color( (float)(hr / along / 255), (float)(hg / along / 255), (float)(hb / along / 255) );
		return output;
	}

	/// Paints a picture facing the viewer at a place around them, so big either side of its middle, turned by
	/// an angle; its colour goes from top to bottom. Added to what's there, or laid over it by its alpha.
	void Sprite( TxdTexture picture, Vector3 at, float width, float height, float turn, Color top, Color bottom, float alpha, bool add )
	{
		if ( picture is null ) return;
		float distance = at.Length;
		var towards = at / distance;
		var right = towards.Cross( Vector3.Up ).Normal;
		var up = right.Cross( towards );
		var (sin, cos) = MathF.SinCos( turn );
		float reach = turn == 0f ? 1f : 1.42f;
		var rgba = picture.Rgba;
		int w = picture.Width, h = picture.Height;

		for ( int face = 0; face < 6; face++ )
		{
			var (middle, across, down) = Faces[face];
			float left = 1f, last = -1f, first = 1f, lowest = -1f;
			int behind = 0;
			for ( int c = 0; c < 4; c++ )
			{
				var corner = at + right * (width * reach * ((c & 1) * 2 - 1)) + up * (height * reach * ((c & 2) - 1));
				float f = corner.Dot( middle );
				if ( f < distance * 0.02f ) { behind++; continue; }
				float s = corner.Dot( across ) / f, t = corner.Dot( down ) / f;
				left = MathF.Min( left, s ); last = MathF.Max( last, s );
				first = MathF.Min( first, t ); lowest = MathF.Max( lowest, t );
			}
			if ( behind == 4 ) continue;
			if ( behind > 0 ) { left = first = -1f; last = lowest = 1f; }
			int x0 = Math.Max( 0, (int)((left + 1f) * 0.5f * Size) - 1 ), x1 = Math.Min( Size - 1, (int)((last + 1f) * 0.5f * Size) + 1 );
			int y0 = Math.Max( 0, (int)((first + 1f) * 0.5f * Size) - 1 ), y1 = Math.Min( Size - 1, (int)((lowest + 1f) * 0.5f * Size) + 1 );

			for ( int y = y0; y <= y1; y++ )
				for ( int x = x0; x <= x1; x++ )
				{
					int i = (face * Size + y) * Size + x;
					var d = directions[i];
					float facing = d.Dot( towards );
					if ( facing < 0.05f ) continue;
					float u = d.Dot( right ) / facing * distance, v = d.Dot( up ) / facing * distance;
					float px = (u * cos - v * sin) / width, py = (u * sin + v * cos) / height;
					if ( px <= -1f || px >= 1f || py <= -1f || py >= 1f ) continue;

					float tx = Math.Clamp( (px + 1f) * 0.5f * w - 0.5f, 0f, w - 1.001f ), ty = Math.Clamp( (1f - py) * 0.5f * h - 0.5f, 0f, h - 1.001f );
					int ix = (int)tx, iy = (int)ty;
					float fx = tx - ix, fy = ty - iy;
					int a = (iy * w + ix) * 4, b = a + w * 4;
					float Of( int o ) => ((rgba[a + o] * (1 - fx) + rgba[a + 4 + o] * fx) * (1 - fy) + (rgba[b + o] * (1 - fx) + rgba[b + 4 + o] * fx) * fy) / 255f;

					// Most of what's seen of a cloud is its underside: the top's colour reaches well down it.
					float high = Math.Clamp( v / height * 0.6f + 0.72f, 0f, 1f );
					float r = Of( 0 ) * (bottom.r + (top.r - bottom.r) * high), g = Of( 1 ) * (bottom.g + (top.g - bottom.g) * high), bl = Of( 2 ) * (bottom.b + (top.b - bottom.b) * high);
					float over = alpha * Of( 3 );
					if ( add )
					{
						light[i * 3] += r * over; light[i * 3 + 1] += g * over; light[i * 3 + 2] += bl * over;
						continue;
					}
					light[i * 3] += (r - light[i * 3]) * over;
					light[i * 3 + 1] += (g - light[i * 3 + 1]) * over;
					light[i * 3 + 2] += (bl - light[i * 3 + 2]) * over;
				}
		}
	}

	static readonly object prepareLock = new();

	/// The direction through every texel (faces +X, -X, +Y, -Y, +Z, -Z in s&box's axes, each seen from the centre), once.
	static void Prepare()
	{
		lock ( prepareLock )
		{
			if ( directions is not null ) return;
			var d = new Vector3[Pixels];
			var h = new short[Pixels];
			var random = new Random( 1997 );
			var dots = new byte[Pixels];
			for ( int i = 0; i < Pixels; i++ )
			{
				var (middle, across, down) = Faces[i / (Size * Size)];
				int x = i % Size, y = i / Size % Size;
				d[i] = (middle + across * (2 * (x + 0.5f) / Size - 1) + down * (2 * (y + 0.5f) / Size - 1)).Normal;
				h[i] = (short)Math.Clamp( (int)((d[i].z + 1f) * 0.5f * (Shades - 1)), 0, Shades - 1 );
				if ( d[i].z > 0.08f && random.Next( 700 ) == 0 ) dots[i] = (byte)random.Next( 90, 256 );
			}
			heights = h;
			stars = dots;
			directions = d;
		}
	}
}

/// The game's traffic lights: two sets, for roads running either way, taking turns, then a while
/// for the pedestrians, sixteen seconds and a bit in all.
public static class TrafficLights
{
	/// Light modes for traffic lights, past the .ide files' own: this, plus 3 for the roads running
	/// east and west, plus 0 red, 1 amber, 2 green.
	public const int FirstMode = 100;

	const int Cycle = 16384;

	/// Which lamp is lit (0 red, 1 amber, 2 green) for a set at a moment, seconds.
	public static int Lit( int set, float time )
	{
		int t = (int)((long)(time * 1000f) % Cycle);
		if ( set == 0 ) return t < 5000 ? 2 : t < 6000 ? 1 : 0;
		return t < 6000 ? 0 : t < 11000 ? 2 : t < 12000 ? 1 : 0;
	}

	/// The set a light belongs to, by the way it faces.
	public static int SetFor( Vector3 facing ) => MathF.Abs( facing.x ) > MathF.Abs( facing.y ) ? 1 : 0;

	public static bool IsOn( int mode, float time ) => Lit( (mode - FirstMode) / 3, time ) == (mode - FirstMode) % 3;

	/// The lamp's colour by its place on the post: red at the top.
	public static Color32 Colour( int lamp ) => lamp switch { 0 => new Color32( 255, 20, 10 ), 1 => new Color32( 255, 140, 10 ), _ => new Color32( 20, 255, 60 ) };
}

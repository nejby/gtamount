using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// How the water looks: flat sheets with the game's own picture of ripples (particle.txd's water_old) over them,
/// drifting, in the colour of the hour; the murk under it; and splashes. The sheets are opaque, as the game's are:
/// what's just under the sea (tunnels, the bridges' footings) mustn't show through.
public sealed partial class MapWater
{
	const string Shader = "shaders/gta3_water.shader";

	/// A piece of water, by its middle and its size, inches.
	sealed record Sheet( GameObject Object, Vector2 Size );

	static Material water;
	static Model square;

	/// What the picture's grey ripples are multiplied by in full light, linear. The game lays a blue cast over
	/// everything, so its sea at noon is a slate of 44, 45, 56; these come out at that after s&box's own processing,
	/// which darkens the dark (measured: about 50 for every 1 here).
	static readonly Vector3 Cast = new( 1.42f, 1.46f, 1.85f );

	static Color light = Color.White;

	/// What's left of it at night, when the game's own numbers would have it black.
	static readonly Vector3 Least = new( 0.22f, 0.25f, 0.38f );

	/// The hour's light on the water, as the game has it: the ambient and half the sun's, though not as strongly coloured at dusk.
	internal static void Lit( in SkyLook look )
	{
		static float Linear( float v ) => MathF.Pow( Math.Clamp( v, 0f, 1f ), 2.2f );
		var hour = new Vector3( Linear( look.Ambient.r + look.Direct.r * 0.5f ), Linear( look.Ambient.g + look.Direct.g * 0.5f ), Linear( look.Ambient.b + look.Direct.b * 0.5f ) );
		var (h, least) = (Vector3.Lerp( hour, new Vector3( (hour.x + hour.y + hour.z) / 3f ), 0.65f ) * Cast, Least);
		light = new Color( MathF.Max( h.x, least.x ), MathF.Max( h.y, least.y ), MathF.Max( h.z, least.z ) );
		if ( water is not null && water.IsValid ) water.Set( "Light", new Vector3( light.r, light.g, light.b ) );
	}

	static Material WaterMaterial()
	{
		if ( water is not null && water.IsValid ) return water;
		water = Material.Create( "gta3_water", Shader, true );
		if ( GTA3Mount.Current?.EffectTexture( "water_old" ) is { IsValid: true } ripples ) water.Set( "Color", ripples );
		water.Set( "Light", new Vector3( light.r, light.g, light.b ) );
		return water;
	}

	/// An inch square, facing up.
	static Model Square()
	{
		if ( square is not null && square.IsValid ) return square;
		const int n = 16;
		var vertices = new List<SimpleVertex>();
		var indices = new List<int>();
		for ( int y = 0; y <= n; y++ )
			for ( int x = 0; x <= n; x++ )
				vertices.Add( new SimpleVertex( new Vector3( x / (float)n - 0.5f, y / (float)n - 0.5f, 0f ), Vector3.Up, Vector3.Forward, new Vector2( x, y ) ) );
		for ( int y = 0; y < n; y++ )
			for ( int x = 0; x < n; x++ )
			{
				int i = y * (n + 1) + x;
				indices.AddRange( new[] { i, i + 1, i + n + 2, i, i + n + 2, i + n + 1 } );
			}
		var mesh = new Mesh( WaterMaterial() );
		mesh.CreateVertexBuffer( vertices.Count, vertices.ToArray().AsSpan() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
		mesh.Bounds = new BBox( new Vector3( -0.5f, -0.5f, -0.5f ), new Vector3( 0.5f, 0.5f, 0.5f ) );
		return square = Model.Builder.WithName( "gta3_water" ).AddMesh( mesh ).Create();
	}

	static Sheet AddSheet( GameObject parent, string name, float minX, float minY, float maxX, float maxY, float height )
	{
		var size = new Vector2( maxX - minX, maxY - minY ) * Scale;
		var go = new GameObject( parent, true, name );
		go.WorldPosition = new Vector3( (minX + maxX) / 2, (minY + maxY) / 2, height ) * Scale;
		go.LocalScale = new Vector3( size.x, size.y, 1f );
		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = Square();
		renderer.MaterialOverride = WaterMaterial();
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		return new Sheet( go, size );
	}

	/// Under it: a body of s&box's own water, there only while the camera is.
	WaterBody murk;
	object submerged;
	TimeSince sinceRoof;
	bool roofed;

	/// The murk under the surface. Tunnels under the sea stay dry: it's only there while the camera's truly in the
	/// water, under the sheet that's overhead.
	void LookUnder()
	{
		object found = null;
		Vector3 middle = default;
		Vector2 across = default;
		if ( Game.IsPlaying && Scene.Camera is { } camera )
		{
			// Where it's looked from, not where the camera's owner is: in a boat seen from behind that's the driver, whose head dips
			// under now and then, and then this water broke through the sea's surface.
			var eye = camera.View.Position;
			if ( LevelAt( eye ) is { } level && eye.z < level * Scale + 1f )
			{
				// Under a roof, it's a tunnel.
				if ( sinceRoof > 0.2f )
				{
					sinceRoof = 0;
					roofed = Scene.Trace.Ray( eye, eye.WithZ( level * Scale + 4f ) ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().Run().Hit;
				}
				if ( PoolWater.At( eye ) is { } pool && pool.Surface.IsValid() )
				{
					found = pool;
					middle = pool.Bounds.Center;
					across = pool.Bounds.Size;
				}
				else if ( !roofed )
					foreach ( var sheet in sea.Concat( lakes ?? new() ) )
					{
						if ( !sheet.Object.IsValid() || MathF.Abs( sheet.Object.WorldPosition.z - level * Scale ) > 4f ) continue;
						var from = eye - sheet.Object.WorldPosition;
						if ( MathF.Abs( from.x ) <= sheet.Size.x / 2f && MathF.Abs( from.y ) <= sheet.Size.y / 2f ) 
						{
							found = sheet;
							middle = sheet.Object.WorldPosition;
							across = sheet.Size;
							break;
						}
					}
			}
			else sinceRoof = 1f;
		}
		if ( found == submerged && murk.IsValid() == found is not null ) return;
		submerged = found;
		if ( murk.IsValid() ) murk.GameObject.Destroy();
		murk = null;
		if ( found is null || created is null ) return;

		var go = new GameObject( created, false, "Under water" );
		go.WorldPosition = middle;
		murk = go.Components.Create<WaterBody>();
		var material = Material.Load( "materials/water/blue.water.vmat" ).CreateCopy();
		material.Set( "SurfaceColor", new Color( 0.02f, 0.07f, 0.1f ) );
		material.Set( "Opacity", 1f );
		murk.Material = material;
		murk.Effects = false;
		murk.Size = across;
		murk.Depth = (found is PoolWater.Water shallow ? shallow.Deep + 0.5f : 90f) * Scale;
		murk.OverrideUnderwaterFogColor = true;
		murk.UnderwaterFogColor = new Color( 0.03f, 0.11f, 0.14f );
		murk.UnderwaterFogNearDistance = 2f * Scale;
		murk.UnderwaterFogAttenuationDistance = 16f * Scale;
		murk.UnderwaterFogMaximumOpacity = 1f;
		murk.Underwater = true;
		if ( found is PoolWater.Water )
		{
			// Clear enough to see the other side, and the pool's own water overhead.
			go.WorldPosition += Vector3.Up * 1.5f;
			murk.UnderwaterFogColor = new Color( 0.05f, 0.2f, 0.25f );
			murk.UnderwaterFogAttenuationDistance = 30f * Scale;
			murk.UnderwaterColorGrade = 0f;
			murk.UnderwaterVignette = 0.1f;
			murk.UnderwaterFogMaximumOpacity = 0.75f;
		}
		go.Enabled = true;
	}

	void ShowNearLakes()
	{
		var camera = Scene.Camera;
		var eye = camera?.WorldPosition ?? default;
		foreach ( var sheet in lakes )
		{
			if ( !sheet.Object.IsValid() ) continue;
			var from = eye - sheet.Object.WorldPosition;
			float dx = MathF.Max( MathF.Abs( from.x ) - sheet.Size.x / 2f, 0f ), dy = MathF.Max( MathF.Abs( from.y ) - sheet.Size.y / 2f, 0f );
			bool near = camera is null || MathF.Sqrt( dx * dx + dy * dy ) / Scale <= LakeDrawDistance + (sheet.Object.Enabled ? 50 : 0);
			if ( sheet.Object.Enabled != near ) sheet.Object.Enabled = near;
		}
	}

	// Splashes

	readonly Dictionary<Rigidbody, (Vector3 At, bool Over)> floating = new();
	TimeSince sinceSplash;

	/// Whatever falls into the water makes the game's splash.
	void UpdateSplashes()
	{
		if ( !Game.IsPlaying || sinceSplash < 0.1f || Scene.Camera is not { } camera ) return;
		float since = sinceSplash;
		sinceSplash = 0;
		var eye = camera.WorldPosition;
		foreach ( var gone in floating.Keys.Where( b => !b.IsValid() ).ToList() ) floating.Remove( gone );
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
		{
			var at = body.WorldPosition;
			if ( !body.Active || body.Tags.Has( "boat" ) || (at - eye).Length > 90f * Scale || LevelAt( at ) is not { } level ) { floating.Remove( body ); continue; }
			bool over = at.z > level * Scale, known = floating.TryGetValue( body, out var was );
			floating[body] = (at, over);
			if ( !known || !was.Over || over ) continue;
			float speed = (at - was.At).Length / MathF.Max( since, 0.02f );
			if ( speed < 60f || speed > 6000f ) continue;
			float size = Math.Clamp( body.GetComponent<ModelRenderer>()?.Model?.Bounds.Size.Length ?? 60f, 20f, 260f );
			var place = at.WithZ( level * Scale + 2f );
			float hard = Math.Clamp( speed / 500f, 0.25f, 1f ) * Math.Clamp( size / 90f, 0.4f, 1f );
			Sfx.Play( "splash_1", place, hard, Random.Shared.Float( 0.92f, 1.08f ) * (size > 150f ? 0.8f : 1f), 60f );
			MapParticles.Current?.Splash( place, size, hard );
		}
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox;

namespace GTA3;

/// The papers and leaves lying about the streets: two newspapers and two kinds of leaf from particle.txd, flat on the ground.
/// The wind moves one now and then, and a car driving over them takes them along behind it. By the game's rules, further off.
/// Only pictures: nothing touches them. Each player's computer has its own, round its own view.
[Title( "GTA III Litter" ), Category( "GTA III" ), Icon( "newspaper" )]
public sealed class MapLitter : Component
{
	const float Metre = DffModelLoader.Scale;

	/// How far off they lie, and from where they fade, metres. The game's 64 are within 18.
	const float Reach = 30f, FadeFrom = 25f;
	const int Count = 160;

	/// How big one is: the game has their corners 0.4 metres from the middle.
	const float Size = 0.4f * 1.41421f * Metre;

	/// How much of the ground under them they hide.
	const float Solid = 0.7f;

	/// The game thinks of them thirty times a second.
	const float Step = 1f / 30f;

	static readonly string[] Pictures = { "gameleaf01_64", "gameleaf02_64", "newspaper01_64", "newspaper02_64" };

	/// How far along, and how high up, in sixteen steps: moved by the wind or a slow car, and by a fast one, which it's drawn after and then falls back from.
	static readonly float[] Along = { 0f, 0.05f, 0.12f, 0.25f, 0.42f, 0.57f, 0.68f, 0.8f, 0.86f, 0.9f, 0.93f, 0.95f, 0.96f, 0.97f, 0.98f, 0.99f, 1f };
	static readonly float[] AlongFast = { 0f, 0.05f, 0.12f, 0.25f, 0.42f, 0.57f, 0.68f, 0.8f, 0.95f, 1.1f, 1.15f, 1.18f, 1.15f, 1.1f, 1.05f, 1.03f, 1f };
	static readonly float[] Up = { 0f, 0.35f, 0.6f, 0.9f, 1.2f, 1.25f, 1.3f, 1.2f, 1.1f, 0.95f, 0.8f, 0.6f, 0.45f, 0.3f, 0.2f, 0.1f, 0f };

	sealed class Sheet
	{
		public ModelRenderer Picture;
		public bool Placed, Moving, Fast;
		public Vector3 At, To, Normal, ToNormal;
		public float Turned, Height, Started, Lasts;
	}

	readonly List<Sheet> sheets = new();
	readonly List<BBox> indoors = new();

	/// Where each thing with wheels was, to tell how fast it goes: only the host's have a speed of their own.
	readonly Dictionary<Rigidbody, (Vector3 At, float Time)> seen = new();
	MapWater water;
	Vector3 lastEye = float.MaxValue;
	float debt, nextCars;
	int filling, checking;

	/// For testing.
	internal (int Placed, int Moving) Now => (sheets.Count( s => s.Placed ), sheets.Count( s => s.Moving ));

	protected override void OnStart()
	{
		if ( GTA3Mount.Current is not { } host ) { Enabled = false; return; }
		foreach ( int i in Enumerable.Range( 0, Count ) )
		{
			var name = Pictures[i * Pictures.Length / Count];
			if ( Card( host, name ) is not { } card ) continue;
			var go = new GameObject( GameObject, true, name );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var picture = go.Components.Create<ModelRenderer>( false );
			picture.Model = card;
			picture.RenderType = ModelRenderer.ShadowRenderType.Off;
			sheets.Add( new Sheet { Picture = picture } );
		}
		indoors.AddRange( Indoors( host ) );
	}

	static readonly Dictionary<string, Model> cards = new();

	/// A flat square with one of the pictures. The engine draws each sprite that takes the light on its own, which cost more than
	/// everything else in the street together.
	static Model Card( GTA3Mount host, string name )
	{
		if ( cards.TryGetValue( name, out var made ) && made is { IsValid: true } ) return made;
		if ( host.EffectTexture( name ) is not { IsValid: true } image ) return null;
		var material = Material.Create( $"gta3_{name}", "shaders/standard.shader", true );
		material.Set( "Color", image );
		material.Set( "Normal", Defaults.FlatNormal );
		material.Set( "Roughness", Defaults.Roughness );
		material.Set( "AmbientOcclusion", Defaults.White );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		var vertices = new SimpleVertex[4];
		for ( int i = 0; i < 4; i++ )
		{
			float u = i is 1 or 2 ? 1f : 0f, v = i >= 2 ? 1f : 0f;
			vertices[i] = new SimpleVertex( new Vector3( 0f, 0.5f - u, 0.5f - v ) * Size, Vector3.Forward, Vector3.Right, new Vector2( u, v ) );
		}
		var indices = new[] { 0, 1, 2, 0, 2, 3 };
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( 4, vertices.AsSpan() );
		mesh.CreateIndexBuffer( 6, indices.AsSpan() );
		mesh.Bounds = BBox.FromPositionAndSize( 0, Size );
		return cards[name] = Model.Builder.WithName( $"gta3_{name}" ).AddMesh( mesh ).Create();
	}

	/// The places the game says it doesn't rain in (8 in cull.ipl): tunnels, halls, the subway.
	static IEnumerable<BBox> Indoors( GTA3Mount host ) => Zones( host, 8 );

	/// The boxes in cull.ipl of a kind.
	internal static IEnumerable<BBox> Zones( GTA3Mount host, int wanted )
	{
		string text;
		try { text = host.ReadText( "data/maps/cull.ipl" ); }
		catch ( Exception ) { yield break; }
		foreach ( var line in text.Split( '\n' ) )
		{
			var f = line.Split( ',', StringSplitOptions.TrimEntries );
			if ( f.Length < 10 || !int.TryParse( f[9], out int kind ) || (kind & wanted) != wanted ) continue;
			float F( int i ) => float.Parse( f[i], CultureInfo.InvariantCulture ) * Metre;
			yield return new BBox( new Vector3( F( 3 ), F( 4 ), F( 5 ) ), new Vector3( F( 6 ), F( 7 ), F( 8 ) ) );
		}
	}

	/// The ground at or under a place, if litter can lie there.
	(Vector3 At, Vector3 Normal)? Ground( Vector3 from, float down )
	{
		var hit = Scene.Trace.Ray( from, from + Vector3.Down * down ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().IgnoreKeyframed().Run();
		if ( !hit.Hit || hit.StartedSolid || hit.Normal.z < 0.75f ) return null;
		var at = hit.HitPosition;
		water ??= Scene.GetAllComponents<MapWater>().FirstOrDefault();
		if ( water?.LevelAt( at ) is { } level && level * Metre > at.z - 4f ) return null;
		foreach ( var box in indoors ) if ( box.Contains( at + Vector3.Up * 4f ) ) return null;
		return (at + hit.Normal * 1.5f, hit.Normal);
	}

	protected override void OnUpdate()
	{
		if ( Scene.Camera is not { } camera || sheets.Count == 0 ) return;
		var eye = camera.View.Position;
		// Somewhere else altogether: lay them out all over, not only at the edge.
		if ( (eye - lastEye).WithZ( 0 ).Length > Reach * 0.8f * Metre ) filling = Count * 2;
		lastEye = eye;

		debt = MathF.Min( debt + Time.Delta, Step * 4f );
		for ( ; debt >= Step; debt -= Step )
		{
			Lay( eye, camera.WorldRotation.Forward );
			Blow();
			Clear( eye );
		}
		if ( Time.Now >= nextCars )
		{
			nextCars = Time.Now + 0.06f;
			StirUp( eye );
		}
		foreach ( var sheet in sheets ) if ( sheet.Placed ) Draw( sheet, eye );
	}

	/// New ones, just out of sight at the edge, more of them ahead.
	void Lay( Vector3 eye, Vector3 forward )
	{
		int tries = filling > 0 ? 12 : 3;
		foreach ( var sheet in sheets )
		{
			if ( tries == 0 ) break;
			if ( sheet.Placed ) continue;
			tries--;
			float far = filling-- > 0 ? MathF.Sqrt( Random.Shared.Float() ) * Reach : Reach + Random.Shared.Float();
			float angle = filling <= 0 && Random.Shared.Float() < 0.5f ? forward.EulerAngles.yaw + Random.Shared.Float( -46f, 46f ) : Random.Shared.Float( 0f, 360f );
			if ( Ground( eye + Rotation.FromYaw( angle ).Forward * far * Metre, 25f * Metre ) is not { } ground ) continue;
			(sheet.At, sheet.Normal, sheet.Turned) = (ground.At, ground.Normal, Random.Shared.Float( 0f, 360f ));
			sheet.Placed = true;
			sheet.Moving = false;
		}
		filling = Math.Max( 0, filling );
	}

	/// The wind takes one a little way, the oftener the harder it blows.
	void Blow()
	{
		float wind = MapLights.Sky.Wind;
		float often = wind < 0.1f ? 1f / 32f : wind < 0.4f ? 1f / 8f : wind < 0.7f ? 1f / 2f : 1f;
		// As often for each of them as when there are 64.
		for ( float chance = often * Count / 64f; chance > 0f; chance-- )
		{
			if ( Random.Shared.Float() > chance ) return;
			var sheet = Random.Shared.FromList( sheets );
			if ( sheet.Placed && !sheet.Moving ) Send( sheet, new Vector3( 1f, 1f, 0f ) * 3f * wind * Metre, 0.2f * Metre, 1f + wind * 1.5f, false );
		}
	}

	/// Off to somewhere, if there's somewhere to come down.
	void Send( Sheet sheet, Vector3 way, float height, float lasts, bool fast )
	{
		if ( way.Length < 1f ) return;
		// Not through a wall.
		var from = sheet.At + Vector3.Up * 14f;
		var wall = Scene.Trace.Ray( from, from + way * (fast ? 1.18f : 1f) ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().IgnoreKeyframed().Run();
		if ( wall.Hit ) way *= wall.StartedSolid ? 0f : MathF.Max( 0f, wall.Fraction - 0.15f );
		if ( way.Length < 6f || Ground( sheet.At + way + Vector3.Up * 3f * Metre, 8f * Metre ) is not { } ground ) return;
		(sheet.To, sheet.ToNormal, sheet.Height, sheet.Started, sheet.Lasts, sheet.Fast) = (ground.At, ground.Normal, height, Time.Now, lasts, fast);
		sheet.Moving = true;
	}

	/// The ones just behind a car go after it.
	void StirUp( Vector3 eye )
	{
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
		{
			if ( !body.IsValid() || body.Tags.Has( "player" ) || (body.WorldPosition - eye).WithZ( 0 ).Length > (Reach + 5f) * Metre ) continue;
			var at = body.WorldPosition;
			bool known = seen.TryGetValue( body, out var was );
			seen[body] = (at, Time.Now);
			float passed = Time.Now - was.Time;
			if ( !known || passed is <= 0f or > 0.5f ) continue;
			var velocity = ((at - was.At) / passed).WithZ( 0 );
			float speed = velocity.Length;
			// The game's speeds are metres in a fiftieth of a second: 2.5 metres a second, and 7.5.
			if ( speed < 2.5f * Metre || speed > 100f * Metre || body.GetComponent<ModelRenderer>()?.Model is not { } model ) continue;
			var half = model.Bounds.Size * 0.5f;
			if ( half.y < 20f ) continue;

			var ahead = body.WorldRotation.Forward.WithZ( 0 ).Normal;
			var side = ahead.Cross( Vector3.Up );
			float going = velocity.Dot( ahead ) > 0f ? 1f : -1f;
			foreach ( var sheet in sheets )
			{
				if ( !sheet.Placed || sheet.Moving ) continue;
				var to = sheet.At - at;
				if ( MathF.Abs( to.z ) > 2.5f * Metre ) continue;
				float behind = -to.Dot( ahead ) * going, beside = MathF.Abs( to.Dot( side ) );
				if ( behind < half.x * 0.5f || behind > half.x * 1.5f + speed * passed || beside > half.y * 1.5f ) continue;
				float felt = beside < half.y ? speed : speed * 0.5f;
				if ( felt > 2.5f * Metre ) Send( sheet, velocity * 0.5f, speed * 0.06f, 2f, felt > 7.5f * Metre );
			}
		}
		if ( seen.Count < 200 ) return;
		foreach ( var body in seen.Keys.Where( b => !b.IsValid() || Time.Now - seen[b].Time > 2f ).ToArray() ) seen.Remove( body );
	}

	/// Those left behind lie elsewhere next.
	void Clear( Vector3 eye )
	{
		for ( int i = 0; i < 12; i++ )
		{
			var sheet = sheets[checking++ % sheets.Count];
			if ( !sheet.Placed || sheet.Moving || (sheet.At - eye).WithZ( 0 ).Length < (Reach + 1f) * Metre && MathF.Abs( sheet.At.z - eye.z ) < 30f * Metre ) continue;
			sheet.Placed = false;
			sheet.Picture.Enabled = false;
		}
	}

	void Draw( Sheet sheet, Vector3 eye )
	{
		var at = sheet.At;
		var normal = sheet.Normal;
		if ( sheet.Moving )
		{
			float t = (Time.Now - sheet.Started) / sheet.Lasts;
			if ( t >= 1f )
			{
				(sheet.At, sheet.Normal, sheet.Moving) = (sheet.To, sheet.ToNormal, false);
				(at, normal) = (sheet.At, sheet.Normal);
			}
			else
			{
				var way = sheet.To - sheet.At;
				float along = At( sheet.Fast ? AlongFast : Along, t );
				at = (sheet.At + way * along).WithZ( sheet.At.z + way.z * t + At( Up, t ) * sheet.Height );
				normal = Vector3.Lerp( sheet.Normal, sheet.ToNormal, t ).Normal;
				// Two radians a second.
				sheet.Turned = (sheet.Turned + Time.Delta * 115f) % 360f;
			}
		}

		float far = (at - eye).WithZ( 0 ).Length / Metre;
		float shown = Solid * Math.Clamp( (Reach - far) / (Reach - FadeFrom), 0f, 1f );
		sheet.Picture.Enabled = shown > 0.01f;
		if ( shown <= 0.01f ) return;
		sheet.Picture.WorldPosition = at;
		sheet.Picture.WorldRotation = Rotation.LookAt( normal, Rotation.FromYaw( sheet.Turned ).Forward );
		sheet.Picture.Tint = Color.White.WithAlpha( shown );
	}

	static float At( float[] steps, float t )
	{
		float place = Math.Clamp( t, 0f, 1f ) * (steps.Length - 1);
		int i = Math.Min( (int)place, steps.Length - 2 );
		return steps[i] + (steps[i + 1] - steps[i]) * (place - i);
	}

	protected override void OnDisabled()
	{
		foreach ( var sheet in sheets ) sheet.Picture?.GameObject?.Destroy();
		sheets.Clear();
		seen.Clear();
	}
}

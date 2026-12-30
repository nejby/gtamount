using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// Draws the city in full nearby and with the game's own stand-ins (its LOD models) further off, as the game does,
/// only from much further away than it did: the whole city at full detail is some 27,000 pieces to draw, the
/// stand-ins of all of it 2,600. A building changes places with its stand-in; a stand-in for a stretch of road with
/// all the road pieces it covers. What has none is drawn until it's tiny on screen, and large pieces (hills, the
/// ground) always. Each player's computer does this for its own view.
[Title( "GTA III City Detail" ), Category( "GTA III" ), Icon( "location_city" )]
public sealed class CityDetail : Component
{
	const float Metre = DffModelLoader.Scale;

	/// The name of the object the scene keeps the stand-ins under, switched off until this starts.
	internal const string FarName = "Far city";

	[ConVar( "gta3_detail", ConVarFlags.Saved, Help = "GTA III: how far the city is drawn in full detail, 1 is normal, 2 twice as far, 0 everywhere (slow)" )]
	public static float Detail { get; set; } = 1f;

	/// How many times further than in the game things are drawn in full.
	[Property] public float Further { get; set; } = 2.5f;

	/// A building is never swapped for its stand-in nearer than this, metres.
	[Property] public float NearestSwap { get; set; } = 400f;

	/// What has no stand-in is drawn at least until it's this many times its size away.
	[Property] public float Sizes { get; set; } = 60f;

	/// Pieces this big, metres across, with no stand-in are always drawn, unless they're under the ground.
	[Property] public float Large { get; set; } = 60f;

	/// Things that are drawn, or not, together.
	sealed class Piece
	{
		public BBox Box;
		/// From how far away it's no longer drawn in full, inches.
		public float Until;
		public readonly List<ModelRenderer> Full = new();
		/// What stands in for it further off, if anything does.
		public ModelRenderer Far;
		public StreetProp Prop;
		public bool Away;
		/// Something in it comes and goes by the hour.
		public bool Timed;
	}

	/// Where the game has its subway (8 and 128 in cull.ipl), with some room round it.
	readonly List<BBox> subway = new();

	/// All of the city that isn't the subway's.
	readonly List<ModelRenderer> above = new();

	readonly List<Piece> pieces = new();
	int next, round;
	Vector3 lastEye;
	float lastDetail = -1f;

	/// How many pieces are drawn in full just now, and how many stand-ins.
	internal (int Full, int Far) Shown => (pieces.Count( p => !p.Away ), pieces.Count( p => p.Away && p.Far is not null ));

	protected override void OnStart()
	{
		if ( GTA3Mount.Current is not { } host ) { Enabled = false; return; }

		var far = new List<ModelRenderer>();
		var full = new List<ModelRenderer>();
		foreach ( var area in GameObject.Parent.Children )
		{
			if ( area == GameObject ) continue;
			foreach ( var go in area.Children )
				if ( host.Definition( go.Name ) is not null && go.GetComponent<ModelRenderer>( true ) is { } r && r.Model is not null )
					(area.Name == FarName ? far : full).Add( r );
		}

		// The game pairs them by name: all but the first three letters are the same.
		var byName = full.Where( r => r.GameObject.Name.Length > 3 ).ToLookup( r => r.GameObject.Name[3..] );
		var taken = new HashSet<ModelRenderer>();
		var stretches = new List<ModelRenderer>();
		var placed = new HashSet<(string, Vector3Int)>();
		foreach ( var r in far.ToList() )
		{
			// The lift bridge's are in the map twice.
			var at = r.WorldPosition / Metre;
			if ( !placed.Add( (r.GameObject.Name, new Vector3Int( (int)MathF.Round( at.x ), (int)MathF.Round( at.y ), (int)MathF.Round( at.z ) )) ) ) { far.Remove( r ); continue; }
			var own = byName[r.GameObject.Name[3..]].Where( x => !taken.Contains( x ) ).MinBy( x => (x.WorldPosition - r.WorldPosition).LengthSquared );
			if ( own is null || (own.WorldPosition - r.WorldPosition).Length > 5f * Metre ) { stretches.Add( r ); continue; }
			taken.Add( own );
			var piece = new Piece { Box = own.Bounds.AddBBox( r.Bounds ), Far = r, Until = Reach( own ) };
			piece.Full.Add( own );
			pieces.Add( piece );
		}

		// The rest stand in for everything of some size within them: roads, mostly.
		var others = full.Where( r => !taken.Contains( r ) && r.Bounds.Size.Length > 15f * Metre && !IsOverlay( r ) ).ToList();
		foreach ( var r in stretches )
		{
			// The coast on the horizon is nothing but a stand-in: without it there'd be a hole, so it stays however near.
			if ( !StandsForSomething( r ) ) continue;
			var piece = new Piece { Box = r.Bounds, Far = r, Until = NearestSwap * Metre };
			var within = r.Bounds.Grow( 3f * Metre );
			foreach ( var o in others )
			{
				if ( taken.Contains( o ) || !within.Contains( o.Bounds.Mins ) || !within.Contains( o.Bounds.Maxs ) ) continue;
				taken.Add( o );
				piece.Full.Add( o );
				piece.Until = MathF.Max( piece.Until, Reach( o ) );
			}
			pieces.Add( piece );
		}

		foreach ( var r in full )
		{
			if ( taken.Contains( r ) ) continue;
			float size = r.Bounds.Size.Length;
			bool near = IsOverlay( r ) || IsCovered( r.Bounds );
			if ( size >= Large * Metre && !near ) continue;
			var piece = new Piece { Box = r.Bounds, Prop = r.GetComponent<StreetProp>(), Until = near ? Reach( r ) : MathF.Max( Distance( r ) * Further * Metre, size * Sizes ) };
			piece.Full.Add( r );
			pieces.Add( piece );
		}

		foreach ( var zone in MapLitter.Zones( host, 8 | 128 ) ) subway.Add( new BBox( zone.Mins - new Vector3( 25f, 25f, 10f ) * Metre, zone.Maxs + new Vector3( 25f, 25f, 6f ) * Metre ) );
		foreach ( var r in full.Concat( far ) ) if ( !IsSubway( r.GameObject ) ) above.Add( r );
		foreach ( var piece in pieces ) piece.Timed = piece.Full.Any( r => r.GetComponent<TimedObject>( true ) is not null );
		foreach ( var r in far ) r.Enabled = true;
		lastEye = Vector3.One * float.MaxValue;

		float Distance( ModelRenderer r ) => host.Definition( r.GameObject.Name )?.DrawDistance ?? 100f;
		float Reach( ModelRenderer r ) => MathF.Max( Distance( r ) * Further, NearestSwap ) * Metre;
		// Whether there's anything of the city proper where this is: something solid behind a few of its triangles.
		bool StandsForSomething( ModelRenderer r )
		{
			var (vertices, indices) = (r.Model.GetVertices(), r.Model.GetIndices());
			int triangles = indices.Length / 3, step = Math.Max( 1, triangles / 40 ), tried = 0, solid = 0;
			for ( int t = 0; t < triangles; t += step )
			{
				Vector3 Corner( int i ) => r.WorldTransform.PointToWorld( vertices[indices[t * 3 + i]].Position );
				var (a, b, c) = (Corner( 0 ), Corner( 1 ), Corner( 2 ));
				var outward = Vector3.Cross( b - a, c - a ).Normal * 8f * Metre;
				if ( outward.IsNearZeroLength ) continue;
				var middle = (a + b + c) / 3f;
				tried++;
				if ( Hits( middle + outward, middle - outward ) || Hits( middle - outward, middle + outward ) ) solid++;
			}
			return tried == 0 || solid > tried * 0.1f;
		}
		bool Hits( Vector3 from, Vector3 to ) => Scene.Trace.Ray( from, to ).IgnoreDynamic().WithoutTags( "player", "trigger", "water", StreetProp.Tag ).Run().Hit;
		// Under the ground, or inside something: the subway's halls and tunnels, rooms.
		bool IsCovered( BBox box )
		{
			var (middle, half) = (box.Center, box.Size * 0.4f);
			for ( int x = -1; x <= 1; x++ )
				for ( int y = -1; y <= 1; y++ )
				{
					var from = new Vector3( middle.x + half.x * x, middle.y + half.y * y, box.Maxs.z + 2f );
					if ( !Hits( from, from + Vector3.Up * 80f * Metre ) ) return false;
				}
			return true;
		}
		// Light and shadow laid over what's below.
		bool IsOverlay( ModelRenderer r ) => ((host.Definition( r.GameObject.Name )?.Flags ?? 0) & (ObjectFlags.Additive | ObjectFlags.NoDepthWrite)) != 0;
	}

	/// The subway's own pieces, and its stairs down from the street, which the game doesn't mark.
	static bool IsSubway( GameObject go ) => ((GTA3Mount.Current?.Definition( go.Name )?.Flags ?? 0) & ObjectFlags.Subway) != 0 || go.Name.Contains( "subentrance" ) || go.Name.Contains( "subntrnce" );

	/// The camera's in the ground round the subway, outside its walls. The city above would show from underneath, as every
	/// face in it is drawn from both sides, so there only the subway's drawn, in the dark. The game never has to think of it:
	/// nobody gets there without noclip.
	public static bool Buried { get; private set; }

	/// What isn't a piece of the city but is up there too: cars, lamps, the sea.
	internal const string AboveTag = "gta3above";
	static readonly string[] Others = { AboveTag, Ped.Tag, StreetProp.Tag };

	/// In noclip, with nothing whatever below and something above: anywhere else there's a floor of some kind. Plain collision
	/// checks; tracing the drawn models works in the editor only, and finds nothing in the normal game.
	bool InTheGround( Vector3 eye )
	{
		if ( !subway.Any( b => b.Contains( eye ) ) ) return false;
		bool Any( Vector3 way ) => Scene.Trace.Ray( eye, eye + way * 120f * Metre ).IgnoreDynamic().WithoutTags( "player", "trigger", "water", StreetProp.Tag ).Run().Hit;
		return !Any( Vector3.Down ) && Any( Vector3.Up ) && Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy ) is { } player && MapWanted.Flying( player.GameObject );
	}

	Color behind;

	void Bury( bool buried, CameraComponent camera )
	{
		Buried = buried;
		if ( buried ) (behind, camera.BackgroundColor) = (camera.BackgroundColor, Color.Black);
		else camera.BackgroundColor = behind;
		foreach ( var r in above ) Draw( r, !buried );
		foreach ( var tag in Others )
		{
			if ( buried ) camera.RenderExcludeTags.Add( tag );
			else camera.RenderExcludeTags.Remove( tag );
		}
	}

	protected override void OnDisabled()
	{
		if ( Buried && Scene.Camera is { } camera ) Bury( false, camera );
		Buried = false;
		foreach ( var piece in pieces ) Show( piece, false );
	}

	protected override void OnPreRender()
	{
		if ( pieces.Count == 0 || Scene.Camera is not { } camera ) return;
		var eye = camera.WorldPosition;
		float scale = Detail <= 0f ? float.MaxValue : Detail * Zoom( camera );

		// A share of them each frame; all of them after a jump.
		bool all = (eye - lastEye).Length > 30f * Metre || Detail != lastDetail;
		(lastEye, lastDetail) = (eye, Detail);
		if ( InTheGround( eye ) != Buried )
		{
			Bury( !Buried, camera );
			all = !Buried;
		}
		if ( Buried ) return;
		int count = all ? pieces.Count : pieces.Count / 8 + 1;
		for ( int i = 0; i < count; i++ )
		{
			if ( ++next >= pieces.Count ) { next = 0; round++; }
			var piece = pieces[next];
			float distance = (piece.Box.ClosestPoint( eye ) - eye).LengthSquared;
			// It takes a few steps back to change again, or something right at the edge would flicker.
			float until = scale == float.MaxValue ? scale : piece.Until * scale * (piece.Away ? 0.97f : 1f);
			bool away = distance > until * until && piece.Prop is not { Loose: true };
			// Always looked at: an object switched off and on by the hour comes back as a new one. The rest only now and then.
			if ( away != piece.Away || piece.Timed || all || (round + next) % 8 == 0 ) Show( piece, away );
		}
	}

	/// Looking through a scope brings things nearer.
	static float Zoom( CameraComponent camera ) => MathF.Max( 1f, MathF.Tan( 30f.DegreeToRadian() ) / MathF.Tan( (Math.Clamp( camera.FieldOfView, 2f, 120f ) * 0.5f).DegreeToRadian() ) );

	static void Show( Piece piece, bool away )
	{
		piece.Away = away;
		foreach ( var r in piece.Full ) Draw( r, !away );
		if ( piece.Far is not null ) Draw( piece.Far, away );
	}

	static void Draw( ModelRenderer r, bool draw )
	{
		if ( r.IsValid() && r.SceneObject is { } shown && shown.IsValid() && shown.RenderingEnabled != draw ) shown.RenderingEnabled = draw;
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// GTA III's water (data/waterpro.dat, 32 m blocks) as s&box water, made a few frames after
/// the map is in: building it into the map scene itself freezes the editor once the city is open.
/// <list type="bullet">
/// <item>The sea: a few large water bodies at sea level reaching past the horizon. Land above sea
/// level hides the water under it; the dry spots below sea level that are open at sea level
/// (sunken roads, tunnel ramps, subway entrances and stations, found by tracing once the map's
/// collision is in) are cut out of it when the camera comes near.</item>
/// <item>Swimming: invisible trigger boxes tagged "water" over the game's sea blocks (the player
/// controller swims in those), shallow, so tunnels below stay dry.</item>
/// <item>Lakes above sea level (the dam in Shoreside Vale): water bodies on the game's lake
/// blocks, on only near the camera, since each water body draws its own reflections.</item>
/// </list>
[Title( "GTA III water" ), Category( "Rendering" ), Icon( "water" )]
public sealed partial class MapWater : Component, Component.ExecuteInEditor
{
	/// The water grid, as <see cref="WaterGrid.Write"/> gives it.
	[Property, TextArea] public string Grid { get; set; }

	/// How deep the swimming triggers go, in metres.
	[Property] public float SwimDepth { get; set; } = 5;

	/// Ground further than this below a lake is outside it (past a dam or a cliff), in metres.
	[Property] public float LakeFloorDrop { get; set; } = 16;

	/// How far from the camera lakes are drawn, in metres.
	[Property] public float LakeDrawDistance { get; set; } = 400;

	/// Lake pieces smaller than this, in square metres, are left out (slivers past a dam or shore).
	[Property] public float MinLakeArea { get; set; } = 3000;

	/// How far past the map the sea reaches, in metres.
	[Property] public float SeaReach { get; set; } = 12000;

	const float Scale = DffModelLoader.Scale;
	const int WaitFrames = 3;

	/// How near the camera a dry spot below sea level has to be for the sea to be cut around it, in metres.
	[Property] public float HoleDistance { get; set; } = 350;

	/// Dry spots within this many blocks of each other are cut out together.
	const int HoleGap = 4;

	int frames;
	TimeSince sinceCheck;

	/// How long the sea last took to lay out, milliseconds.
	public float RebuildTime { get; private set; }
	GameObject created;
	List<Sheet> lakes;
	readonly List<Sheet> sea = new();

	WaterGrid seaGrid;
	bool[,] dry;
	GameObject seaRoot;
	List<(int X0, int Y0, int X1, int Y1)> holeBoxes;
	HashSet<int> activeHoles;

	protected override void OnEnabled() => frames = 0;

	protected override void OnDisabled()
	{
		created?.Destroy();
		created = null;
		lakes = null;
		sea.Clear();
		seaRoot = null;
		holeBoxes = null;
		activeHoles = null;
	}

	protected override void OnUpdate()
	{
		if ( created is null )
		{
			if ( ++frames < WaitFrames ) return;
			Create();
		}

		LookUnder();
		UpdateSplashes();
		if ( sinceCheck < 0.25f ) return;
		sinceCheck = 0;
		ShowNearLakes();
		UpdateSea();
	}

	static float Edge( int block ) => WaterGrid.Origin + block * WaterGrid.CellSize;

	void Create()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		created = new GameObject( GameObject, true, "Water (generated)" );
		// Everyone makes their own: its sheets are models of this computer's, which anyone sent them would see as missing (bright orange).
		created.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		sea.Clear();
		lakes = new List<Sheet>();

		var grid = WaterGrid.Parse( Grid );
		if ( grid is null ) return;
		const int N = WaterGrid.Cells;

		bool IsSea( int x, int y ) => grid.Blocks[x, y] >= 0 && MathF.Abs( grid.Levels[grid.Blocks[x, y]] ) < 0.01f;

		// Dry spots below sea level the sea would show in (sunken roads, tunnel ramps, subway
		// entrances and stations), grouped into boxes. Only the boxes near the camera are cut out
		// of the sea (see UpdateSea): cutting them all takes dozens of water bodies, and each
		// visible one costs a screen capture.
		seaGrid = grid;
		var low = new bool[N, N];
		for ( int x = 0; x < N; x++ )
			for ( int y = 0; y < N; y++ )
				low[x, y] = grid.Blocks[x, y] < 0 && (BelowSeaLevel( x, y ) || IndoorsAtSeaLevel( x, y ));
		dry = low;
		holeBoxes = GroupIntoBoxes( low, HoleGap );
		seaRoot = new GameObject( created, true, "Sea" );
		seaRoot.Tags.Add( CityDetail.AboveTag );
		activeHoles = null;
		UpdateSea();

		// Swimming: the game's sea blocks, and all around the map.
		var swim = new GameObject( created, true, "Swimming" );
		foreach ( var (x0, y0, x1, y1) in WaterGrid.Rectangles( IsSea ) )
		{
			float minX = x0 == 0 ? -SeaReach : Edge( x0 ), maxX = x1 == N ? SeaReach : Edge( x1 );
			float minY = y0 == 0 ? -SeaReach : Edge( y0 ), maxY = y1 == N ? SeaReach : Edge( y1 );
			AddTrigger( swim, minX, minY, maxX, maxY );
		}

		// Lakes: as few bodies as possible (each keeps its own screen captures, and a few dozen
		// in view ran the dam at 20 fps and out of video memory). The game splits the dam
		// reservoir into several entries at the same height; they're one lake here.
		var lakeRoot = new GameObject( created, true, "Lakes" );
		foreach ( var height in grid.Levels.Where( v => MathF.Abs( v ) >= 0.01f ).Distinct() )
		{
			bool AtLevel( int x, int y ) => grid.Blocks[x, y] >= 0 && MathF.Abs( grid.Levels[grid.Blocks[x, y]] - height ) < 0.01f;
			bool SeaAt( int x, int y ) => grid.Blocks[x, y] >= 0 && MathF.Abs( grid.Levels[grid.Blocks[x, y]] ) < 0.01f;

			int lx0 = N, ly0 = N, lx1 = -1, ly1 = -1;
			for ( int x = 0; x < N; x++ )
				for ( int y = 0; y < N; y++ )
					if ( AtLevel( x, y ) ) { lx0 = Math.Min( lx0, x ); ly0 = Math.Min( ly0, y ); lx1 = Math.Max( lx1, x ); ly1 = Math.Max( ly1, y ); }
			if ( lx1 < 0 ) continue;

			foreach ( var (x0, y0, x1, y1) in LakeRectangles( grid, height, lx0, ly0, lx1, ly1, AtLevel, SeaAt ) )
				lakes.Add( AddSheet( lakeRoot, $"Lake {height:0.#} m", x0, y0, x1, y1, height ) );

			// Swimming only where the game has the lake.
			foreach ( var (x0, y0, x1, y1) in WaterGrid.Rectangles( AtLevel ) )
				AddTrigger( lakeRoot, Edge( x0 ), Edge( y0 ), Edge( x1 ), Edge( y1 ), height );
		}

		int holes = 0;
		for ( int x = 0; x < N; x++ ) for ( int y = 0; y < N; y++ ) if ( low[x, y] ) holes++;
		Log.Info( $"GTA III water: {seaRoot.Children.Count} sea bodies here, {lakes.Count} lake bodies, {holes} dry blocks below sea level in {holeBoxes.Count} places, cut out near the camera ({timer.Elapsed.TotalSeconds:0.0}s)" );
	}

	void AddTrigger( GameObject parent, float minX, float minY, float maxX, float maxY, float height = 0 )
	{
		var go = new GameObject( parent, true, "Swim trigger" );
		go.WorldPosition = new Vector3( (minX + maxX) / 2, (minY + maxY) / 2, height ) * Scale;
		go.Tags.Add( "water" );
		var box = go.Components.Create<BoxCollider>();
		box.IsTrigger = true;
		box.Static = true;
		box.Scale = new Vector3( (maxX - minX) * Scale, (maxY - minY) * Scale, SwimDepth * Scale );
		box.Center = new Vector3( 0, 0, -SwimDepth * Scale / 2 );
#pragma warning disable CS0618
		go.Components.Create<WaterVolume>().IgnoreTags.Add( "boat" );
#pragma warning restore CS0618
	}

	/// Whether a block holds a dry floor below sea level that's open at sea level, so the sea
	/// would show over it: traced down every 4 m through everything (subway entrances and
	/// tunnel mouths are under the street). Floors deeper than 6 m are left out: their ceilings
	/// are below the sea's surface too (subway tunnels).
	bool BelowSeaLevel( int x, int y )
	{
		for ( int i = 0; i < 8; i++ )
			for ( int j = 0; j < 8; j++ )
			{
				float wx = Edge( x ) + 2 + i * 4, wy = Edge( y ) + 2 + j * 4;
				var hits = Scene.Trace.Ray( new Vector3( wx, wy, 300 ) * Scale, new Vector3( wx, wy, -60 ) * Scale )
					.IgnoreGameObjectHierarchy( GameObject )
					.RunAll();
				bool first = true;
				foreach ( var hit in hits )
				{
					float z = hit.EndPosition.z / Scale;
					if ( first && z < -0.3f ) return true;
					first = false;
					if ( z < -0.3f && z > -6f && hit.Normal.z > 0.5f ) return true;
				}
			}
		return false;
	}

	/// Whether a block has a room or a tunnel that sea level runs through, however deep its floor is: at sea
	/// level, something overhead, something underfoot, and walls most of the way round. The gap between a street
	/// and the roof of a tunnel under it has the first two, but no walls.
	bool IndoorsAtSeaLevel( int x, int y )
	{
		bool Solid( Vector3 from, Vector3 to ) => Scene.Trace.Ray( from, to ).WithoutTags( "player", "trigger", "water", Ped.Tag )
			.IgnoreGameObjectHierarchy( GameObject ).IgnoreDynamic().Run().Hit;

		for ( int i = 0; i < 8; i++ )
			for ( int j = 0; j < 8; j++ )
			{
				var at = new Vector3( Edge( x ) + 2 + i * 4, Edge( y ) + 2 + j * 4, 0.02f ) * Scale;
				if ( !Solid( at, at + Vector3.Down * 16f * Scale ) || !Solid( at, at + Vector3.Up * 14f * Scale ) ) continue;
				int walls = 0;
				for ( int d = 0; d < 8; d++ )
					if ( Solid( at, at + Rotation.FromYaw( d * 45f + 10f ).Forward * 25f * Scale ) ) walls++;
				if ( walls >= 5 ) return true;
			}
		return false;
	}

	/// Bounding boxes (block coordinates, inclusive) of the connected patches of <paramref name="cells"/>, merged while two are within <paramref name="gap"/> blocks.
	static List<(int X0, int Y0, int X1, int Y1)> GroupIntoBoxes( bool[,] cells, int gap )
	{
		int n = cells.GetLength( 0 );
		var boxes = new List<(int X0, int Y0, int X1, int Y1)>();
		var seen = new bool[n, n];
		for ( int sx = 0; sx < n; sx++ )
			for ( int sy = 0; sy < n; sy++ )
			{
				if ( !cells[sx, sy] || seen[sx, sy] ) continue;
				int x0 = sx, x1 = sx, y0 = sy, y1 = sy;
				var stack = new Stack<(int, int)>();
				stack.Push( (sx, sy) );
				seen[sx, sy] = true;
				while ( stack.Count > 0 )
				{
					var (x, y) = stack.Pop();
					x0 = Math.Min( x0, x ); x1 = Math.Max( x1, x ); y0 = Math.Min( y0, y ); y1 = Math.Max( y1, y );
					for ( int dx = -1; dx <= 1; dx++ )
						for ( int dy = -1; dy <= 1; dy++ )
						{
							int qx = x + dx, qy = y + dy;
							if ( qx < 0 || qy < 0 || qx >= n || qy >= n || seen[qx, qy] || !cells[qx, qy] ) continue;
							seen[qx, qy] = true;
							stack.Push( (qx, qy) );
						}
				}
				boxes.Add( (x0, y0, x1, y1) );
			}

		for ( bool merged = true; merged; )
		{
			merged = false;
			for ( int i = 0; i < boxes.Count && !merged; i++ )
				for ( int j = i + 1; j < boxes.Count && !merged; j++ )
				{
					var a = boxes[i];
					var b = boxes[j];
					if ( a.X0 - gap > b.X1 || b.X0 - gap > a.X1 || a.Y0 - gap > b.Y1 || b.Y0 - gap > a.Y1 ) continue;
					boxes[i] = (Math.Min( a.X0, b.X0 ), Math.Min( a.Y0, b.Y0 ), Math.Max( a.X1, b.X1 ), Math.Max( a.Y1, b.Y1 ));
					boxes.RemoveAt( j );
					merged = true;
				}
		}
		return boxes;
	}

	/// Cuts the sea around the dry spots near the camera: the sea is rebuilt whenever the set of
	/// nearby spots changes. Every sea block is covered, by as few sheets as it takes: each reaches
	/// as far as it can under the land, which hides it, and out past the horizon, but never over a
	/// nearby dry block. They may overlap; it's one flat, opaque surface.
	void UpdateSea()
	{
		if ( seaRoot is null || !seaRoot.IsValid() || holeBoxes is null || seaGrid is null || dry is null ) return;

		var camera = Scene.Camera;
		var active = new HashSet<int>();
		if ( camera is not null )
		{
			var eye = camera.WorldPosition / Scale;
			for ( int i = 0; i < holeBoxes.Count; i++ )
			{
				var b = holeBoxes[i];
				float dx = Math.Max( Math.Max( Edge( b.X0 ) - eye.x, eye.x - Edge( b.X1 + 1 ) ), 0 );
				float dy = Math.Max( Math.Max( Edge( b.Y0 ) - eye.y, eye.y - Edge( b.Y1 + 1 ) ), 0 );
				bool wasActive = activeHoles?.Contains( i ) == true;
				if ( MathF.Sqrt( dx * dx + dy * dy ) <= HoleDistance + (wasActive ? 100 : 0) ) active.Add( i );
			}
		}
		if ( activeHoles is not null && active.SetEquals( activeHoles ) ) return;
		activeHoles = active;

		var timer = System.Diagnostics.Stopwatch.StartNew();
		foreach ( var child in seaRoot.Children.ToList() ) child.Destroy();
		sea.Clear();

		const int N = WaterGrid.Cells;
		var grid = seaGrid;
		bool Dry( int x, int y )
		{
			if ( !dry[x, y] ) return false;
			foreach ( var i in active )
			{
				var b = holeBoxes[i];
				if ( x >= b.X0 && x <= b.X1 && y >= b.Y0 && y <= b.Y1 ) return true;
			}
			return false;
		}

		// The map's edge counts as sea, so the horizon has no gaps.
		bool Needed( int x, int y ) => !Dry( x, y ) && (x == 0 || y == 0 || x == N - 1 || y == N - 1
			|| grid.Blocks[x, y] >= 0 && MathF.Abs( grid.Levels[grid.Blocks[x, y]] ) < 0.01f);

		foreach ( var (x0, y0, x1, y1) in SeaSheets( N, Needed, ( x, y ) => !Dry( x, y ) ) )
		{
			float minX = x0 == 0 ? -SeaReach : Edge( x0 ), maxX = x1 == N ? SeaReach : Edge( x1 );
			float minY = y0 == 0 ? -SeaReach : Edge( y0 ), maxY = y1 == N ? SeaReach : Edge( y1 );
			sea.Add( AddSheet( seaRoot, "Sea", minX, minY, maxX, maxY, 0 ) );
		}

		RebuildTime = (float)timer.Elapsed.TotalMilliseconds;
	}

	/// Few rectangles (block coordinates, max exclusive) that cover every needed block and touch none that isn't
	/// allowed; they may overlap. Each time, of the largest that can be grown from a spread of the blocks still
	/// bare, the one that covers most of them. Running totals make the checks quick: this happens as the camera moves.
	static List<(int X0, int Y0, int X1, int Y1)> SeaSheets( int n, Func<int, int, bool> needed, Func<int, int, bool> allowed )
	{
		const int Tries = 60;
		var bare = new bool[n, n];
		var blocked = new bool[n, n];
		for ( int x = 0; x < n; x++ )
			for ( int y = 0; y < n; y++ )
			{
				bare[x, y] = needed( x, y );
				blocked[x, y] = !allowed( x, y );
			}

		int[,] Totals( bool[,] cells )
		{
			var sum = new int[n + 1, n + 1];
			for ( int x = 0; x < n; x++ )
				for ( int y = 0; y < n; y++ )
					sum[x + 1, y + 1] = sum[x, y + 1] + sum[x + 1, y] - sum[x, y] + (cells[x, y] ? 1 : 0);
			return sum;
		}
		static int Count( int[,] sum, int x0, int y0, int x1, int y1 ) => sum[x1, y1] - sum[x0, y1] - sum[x1, y0] + sum[x0, y0];

		var walls = Totals( blocked );
		(int X0, int Y0, int X1, int Y1) Grow( int x, int y, bool xFirst )
		{
			int x0 = x, y0 = y, x1 = x + 1, y1 = y + 1;
			for ( int pass = 0; pass < 2; pass++ )
			{
				if ( (pass == 0) == xFirst )
				{
					while ( x1 < n && Count( walls, x1, y0, x1 + 1, y1 ) == 0 ) x1++;
					while ( x0 > 0 && Count( walls, x0 - 1, y0, x0, y1 ) == 0 ) x0--;
				}
				else
				{
					while ( y1 < n && Count( walls, x0, y1, x1, y1 + 1 ) == 0 ) y1++;
					while ( y0 > 0 && Count( walls, x0, y0 - 1, x1, y0 ) == 0 ) y0--;
				}
			}
			return (x0, y0, x1, y1);
		}

		var sheets = new List<(int X0, int Y0, int X1, int Y1)>();
		while ( sheets.Count < 64 )
		{
			var left = new List<(int X, int Y)>();
			for ( int x = 0; x < n; x++ ) for ( int y = 0; y < n; y++ ) if ( bare[x, y] ) left.Add( (x, y) );
			if ( left.Count == 0 ) break;

			var totals = Totals( bare );
			(int X0, int Y0, int X1, int Y1) best = default;
			int most = 0;
			for ( int i = 0; i < left.Count; i += Math.Max( 1, left.Count / Tries ) )
				for ( int way = 0; way < 2; way++ )
				{
					var r = Grow( left[i].X, left[i].Y, way == 0 );
					int covers = Count( totals, r.X0, r.Y0, r.X1, r.Y1 );
					if ( covers > most ) { most = covers; best = r; }
				}
			if ( most == 0 ) break;
			sheets.Add( best );
			for ( int x = best.X0; x < best.X1; x++ ) for ( int y = best.Y0; y < best.Y1; y++ ) bare[x, y] = false;
		}
		return sheets;
	}

	/// Where a lake's water bodies go, in world metres (min x, min y, max x, max y). Worked out in
	/// 4 m cells, since the game's 32 m blocks stick out past curved shores such as the dam wall,
	/// by tracing down in each cell:
	/// <list type="bullet">
	/// <item>Water: cells in the lake's blocks with nothing standing above the waterline (the
	/// reservoir's floor has no collision, so finding nothing counts), joined only where nothing
	/// solid stands between them at the waterline; pieces with no shoreline (ground just under the
	/// waterline) are inside collision-less hills and left out.</item>
	/// <item>Outside: ground far below the lake (past the dam, down a cliff) and the low ground
	/// next to it, such as the top of the dam's outer face.</item>
	/// <item>Bodies cover the water and may reach over anything that hides it (solid ground above
	/// the lake, collision-less hills), but never next to the outside or over the game's sea.
	/// They may overlap, which keeps them few.</item>
	/// </list>
	List<(float, float, float, float)> LakeRectangles( WaterGrid grid, float height, int lx0, int ly0, int lx1, int ly1,
		Func<int, int, bool> atLevel, Func<int, int, bool> seaAt )
	{
		const int N = WaterGrid.Cells;
		const int Sub = 8;
		const float CellSize = WaterGrid.CellSize / (float)Sub;
		int ox = (lx0 - 1) * Sub, oy = (ly0 - 1) * Sub, w = (lx1 - lx0 + 3) * Sub, h = (ly1 - ly0 + 3) * Sub;
		float EdgeX( int i ) => WaterGrid.Origin + (ox + i) * CellSize;
		float EdgeY( int j ) => WaterGrid.Origin + (oy + j) * CellSize;
		bool Block( int i, int j, Func<int, int, bool> test )
		{
			int bx = Math.Clamp( (ox + i) / Sub, 0, N - 1 ), by = Math.Clamp( (oy + j) / Sub, 0, N - 1 );
			return test( bx, by );
		}
		bool InLake( int i, int j ) => Block( i, j, atLevel );

		// 0 nothing (no collision), 1 ground below the lake, 2 solid above it, 3 ground far below it.
		var kind = new byte[w, h];
		for ( int i = 0; i < w; i++ )
			for ( int j = 0; j < h; j++ )
			{
				float cx = EdgeX( i ) + CellSize / 2, cy = EdgeY( j ) + CellSize / 2;
				var down = Scene.Trace.Ray( new Vector3( cx, cy, height + 300 ) * Scale, new Vector3( cx, cy, height - 80 ) * Scale )
					.IgnoreGameObjectHierarchy( GameObject ).Run();
				kind[i, j] = !down.Hit ? (byte)0
					: down.EndPosition.z > (height + 0.3f) * Scale ? (byte)2
					: down.EndPosition.z < (height - LakeFloorDrop) * Scale ? (byte)3
					: (byte)1;
			}

		// Outside: far-below ground, and low ground within a few cells of it.
		var outside = new bool[w, h];
		var steps = new int[w, h];
		var queue = new Queue<(int, int)>();
		for ( int i = 0; i < w; i++ )
			for ( int j = 0; j < h; j++ )
				if ( kind[i, j] == 3 ) { outside[i, j] = true; queue.Enqueue( (i, j) ); }
		while ( queue.Count > 0 )
		{
			var (i, j) = queue.Dequeue();
			if ( steps[i, j] >= 3 ) continue;
			for ( int di = -1; di <= 1; di++ )
				for ( int dj = -1; dj <= 1; dj++ )
				{
					int ni = i + di, nj = j + dj;
					if ( ni < 0 || nj < 0 || ni >= w || nj >= h || outside[ni, nj] || kind[ni, nj] != 1 ) continue;
					outside[ni, nj] = true;
					steps[ni, nj] = steps[i, j] + 1;
					queue.Enqueue( (ni, nj) );
				}
		}

		bool Joined( int i0, int j0, int i1, int j1 )
		{
			var from = new Vector3( EdgeX( i0 ) + CellSize / 2, EdgeY( j0 ) + CellSize / 2, height - 0.5f ) * Scale;
			var to = new Vector3( EdgeX( i1 ) + CellSize / 2, EdgeY( j1 ) + CellSize / 2, height - 0.5f ) * Scale;
			return !Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( GameObject ).Run().Hit;
		}

		bool Open( int i, int j ) => kind[i, j] < 2 && !outside[i, j] && InLake( i, j );
		var water = new bool[w, h];
		var seen = new bool[w, h];
		for ( int si = 0; si < w; si++ )
			for ( int sj = 0; sj < h; sj++ )
			{
				if ( seen[si, sj] || !Open( si, sj ) ) continue;
				var piece = new List<(int, int)>();
				var stack = new Stack<(int, int)>();
				stack.Push( (si, sj) );
				seen[si, sj] = true;
				while ( stack.Count > 0 )
				{
					var (i, j) = stack.Pop();
					piece.Add( (i, j) );
					foreach ( var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) } )
					{
						int ni = i + di, nj = j + dj;
						if ( ni < 0 || nj < 0 || ni >= w || nj >= h || seen[ni, nj] || !Open( ni, nj ) ) continue;
						if ( !Joined( i, j, ni, nj ) ) continue;
						seen[ni, nj] = true;
						stack.Push( (ni, nj) );
					}
				}
				if ( piece.Count * CellSize * CellSize < MinLakeArea ) continue;
				if ( !piece.Any( c => kind[c.Item1, c.Item2] == 1 ) ) continue;
				foreach ( var (i, j) in piece ) water[i, j] = true;
			}

		bool NearOutside( int i, int j )
		{
			for ( int di = -1; di <= 1; di++ )
				for ( int dj = -1; dj <= 1; dj++ )
				{
					int ni = i + di, nj = j + dj;
					if ( ni >= 0 && nj >= 0 && ni < w && nj < h && outside[ni, nj] && !water[ni, nj] ) return true;
				}
			return false;
		}

		bool Allowed( int i, int j ) => water[i, j] || (!NearOutside( i, j ) &&
			(kind[i, j] == 2 || (kind[i, j] == 0 && !Block( i, j, seaAt )) || (kind[i, j] == 1 && InLake( i, j ))));

		// A shore cell counts by its middle: where that's on a sloping bank, such as the dam's inner face, the
		// water still reaches into it. So the bank's first cells are covered too; the bank itself hides the rest.
		bool Shore( int i, int j )
		{
			if ( kind[i, j] != 2 || !Allowed( i, j ) ) return false;
			for ( int di = -1; di <= 1; di++ )
				for ( int dj = -1; dj <= 1; dj++ )
					if ( i + di >= 0 && j + dj >= 0 && i + di < w && j + dj < h && water[i + di, j + dj] ) return true;
			return false;
		}

		return CoverOverlapping( w, h, ( i, j ) => water[i, j] || Shore( i, j ), Allowed )
			.Select( r => (EdgeX( r.X0 ), EdgeY( r.Y0 ), EdgeX( r.X1 ), EdgeY( r.Y1 )) )
			.ToList();
	}

	/// Rectangles (cell coordinates, max exclusive) covering every cell where
	/// <paramref name="required"/> holds, each grown as far as <paramref name="allowed"/> lets it.
	/// They may overlap; any whose required cells are all covered by others is dropped.
	static List<(int X0, int Y0, int X1, int Y1)> CoverOverlapping( int w, int h, Func<int, int, bool> required, Func<int, int, bool> allowed )
	{
		var count = new int[w, h];
		var rects = new List<(int X0, int Y0, int X1, int Y1)>();
		bool Column( int x, int y0, int y1 ) { if ( x < 0 || x >= w ) return false; for ( int y = y0; y <= y1; y++ ) if ( !allowed( x, y ) ) return false; return true; }
		bool Row( int y, int x0, int x1 ) { if ( y < 0 || y >= h ) return false; for ( int x = x0; x <= x1; x++ ) if ( !allowed( x, y ) ) return false; return true; }

		(int, int, int, int) Grow( int sx, int sy, bool xFirst )
		{
			int x0 = sx, x1 = sx, y0 = sy, y1 = sy;
			for ( bool grew = true; grew; )
			{
				grew = false;
				for ( int pass = 0; pass < 2; pass++ )
				{
					if ( (pass == 0) == xFirst )
					{
						while ( Column( x1 + 1, y0, y1 ) ) { x1++; grew = true; }
						while ( Column( x0 - 1, y0, y1 ) ) { x0--; grew = true; }
					}
					else
					{
						while ( Row( y1 + 1, x0, x1 ) ) { y1++; grew = true; }
						while ( Row( y0 - 1, x0, x1 ) ) { y0--; grew = true; }
					}
				}
			}
			return (x0, y0, x1, y1);
		}

		int Gain( (int X0, int Y0, int X1, int Y1) r )
		{
			int n = 0;
			for ( int x = r.X0; x <= r.X1; x++ ) for ( int y = r.Y0; y <= r.Y1; y++ ) if ( required( x, y ) && count[x, y] == 0 ) n++;
			return n;
		}

		for ( int sy = 0; sy < h; sy++ )
			for ( int sx = 0; sx < w; sx++ )
			{
				if ( !required( sx, sy ) || count[sx, sy] > 0 || !allowed( sx, sy ) ) continue;
				var a = Grow( sx, sy, true );
				var b = Grow( sx, sy, false );
				var r = Gain( a ) >= Gain( b ) ? a : b;
				for ( int x = r.Item1; x <= r.Item3; x++ ) for ( int y = r.Item2; y <= r.Item4; y++ ) count[x, y]++;
				rects.Add( r );
			}

		for ( int k = rects.Count - 1; k >= 0; k-- )
		{
			var r = rects[k];
			bool needed = false;
			for ( int x = r.X0; x <= r.X1 && !needed; x++ )
				for ( int y = r.Y0; y <= r.Y1; y++ )
					if ( required( x, y ) && count[x, y] == 1 ) { needed = true; break; }
			if ( needed ) continue;
			for ( int x = r.X0; x <= r.X1; x++ ) for ( int y = r.Y0; y <= r.Y1; y++ ) count[x, y]--;
			rects.RemoveAt( k );
		}

		return rects.Select( r => (r.X0, r.Y0, r.X1 + 1, r.Y1 + 1) ).ToList();
	}

	/// The sea's been made.
	internal bool HasSea => seaGrid is not null && dry is not null;

	/// Whether a block of the grid is the open sea, not a lake above it or somewhere dry.
	internal bool IsSea( int x, int y ) => seaGrid.Blocks[x, y] >= 0 && !dry[x, y] && MathF.Abs( seaGrid.Levels[seaGrid.Blocks[x, y]] ) < 0.5f;

	/// The water's level at a place in the world, metres; null where there's none (a tunnel, a sunken road).
	public float? LevelAt( Vector3 place )
	{
		if ( PoolWater.At( place ) is { } pool ) return pool.Level;
		if ( seaGrid is null || dry is null ) return null;
		int x = (int)MathF.Floor( (place.x / Scale - WaterGrid.Origin) / WaterGrid.CellSize ), y = (int)MathF.Floor( (place.y / Scale - WaterGrid.Origin) / WaterGrid.CellSize );
		if ( x < 0 || y < 0 || x >= WaterGrid.Cells || y >= WaterGrid.Cells ) return 0f;
		if ( seaGrid.Blocks[x, y] >= 0 ) return seaGrid.Levels[seaGrid.Blocks[x, y]];
		return dry[x, y] ? null : 0f;
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

/// The whole of GTA III's Liberty City: every placement in the .ipl files gta3.dat lists, one
/// GameObject each, colliding where the model has collision. The game's LOD models (stand-ins
/// it draws from afar) are there too, apart: <see cref="CityDetail"/> shows whichever is called for.
sealed class LibertyCitySceneLoader : SceneLoader<GTA3Mount>
{
	public override string Title => "Liberty City (GTA III)";

	/// Where players start: spread over the yard outside the Portland safehouse, so that nobody lands on
	/// somebody else (game coordinates, metres; just above the ground).
	static readonly Vector3[] Spawns =
	{
		new( 883f, -308f, 7.95f ), new( 883f, -304.5f, 7.95f ), new( 883f, -311.5f, 7.95f ), new( 887f, -306f, 7.95f ),
		new( 887f, -310f, 7.95f ), new( 879f, -306f, 7.95f ), new( 879f, -310f, 8f ), new( 887f, -314f, 8f ),
	};

	/// The gap between the buildings that leads from the yard to the street: they start facing it.
	static readonly Vector3 WayOut = new( 857f, -301f, 7.95f );

	/// Roadblocks the game keeps up until a story mission opens the next island (barriers with
	/// flashing lights across the Callahan Bridge's Portland ramps, and in Shoreside Vale). The
	/// map here is open, so they're left out.
	static readonly HashSet<string> IslandBlockers = new() { "indhelix_barrier", "helix_barrier" };

	/// Models the game draws only within this many metres: traffic and pedestrian path markers
	/// (nullpathpoint..., pathnodepoly...), coloured triangles never meant to be seen.
	const float HiddenDrawDistance = 2f;

	/// The light of lamps higher than this above their foot, metres, reaches further, for the street under them to be lit as well.
	const float LampHeight = 6.5f;

	List<(string File, List<Instance> Instances)> areas;

	/// The stand-ins for buildings and stretches of road seen from afar.
	List<Instance> far;

	/// The game's water grid (data/waterpro.dat).
	WaterGrid water;

	/// The sounds the game's script places around the city.
	List<PlacedSound> sounds;


	protected override async Task<object> LoadAsync()
	{
		GTA3Mount.ExposeTypes();
		var timer = System.Diagnostics.Stopwatch.StartNew();
		areas = new List<(string, List<Instance>)>();
		far = new List<Instance>();
		var missing = new HashSet<string>();

		foreach ( var file in Host.MapFiles )
		{
			try
			{
				var all = MapText.ReadIpl( Host.ReadText( file ) );
				// LOD stand-ins: "lod..." for single buildings and stretches of road. The ones for whole islands
				// ("islandlod...") would only double those up.
				far.AddRange( all.Where( x => x.Name.StartsWith( "lod" ) && Host.FindModel( x.Name ) is not null ) );
				var instances = all
					.Where( x => !x.Name.StartsWith( "lod" ) && !x.Name.StartsWith( "islandlod" ) )
					.Where( x => !IslandBlockers.Contains( x.Name ) )
					.Where( x => Host.Definition( x.Name ) is not { DrawDistance: <= HiddenDrawDistance } )
					.ToList();
				foreach ( var x in instances )
					if ( Host.FindModel( x.Name ) is null ) missing.Add( x.Name );
				areas.Add( (file, instances) );
			}
			catch ( Exception e )
			{
				Log.Warning( $"{file}: {e.Message}" );
			}
		}

		// The back door of Luigi's club, which the script puts there. The others it does would shut places that are open here.
		try
		{
			if ( Host.ScriptObject( "backdoor" ) is { } door && Host.Definition( "backdoor" ) is { } what )
				areas.Add( ("script", new() { new Instance( what.Id, what.Name, new( door.x, door.y, door.z ), System.Numerics.Vector3.One, System.Numerics.Quaternion.Identity ) }) );
		}
		catch ( Exception e ) { Log.Warning( $"main.scm: {e.Message}" ); }

		try { water = WaterGrid.Read( Host.ReadBytes( "data/waterpro.dat" ) ); }
		catch ( Exception e ) { Log.Warning( $"waterpro.dat: {e.Message}" ); }

		try { sounds = PlacedSound.Read( Host.ReadBytes( "data/main.scm" ) ); }
		catch ( Exception e ) { Log.Warning( $"main.scm: {e.Message}" ); }

		try { Log.Info( $"Liberty City: {Grounding.Stand( Host, areas )} things stood on the ground" ); }
		catch ( Exception e ) { Log.Warning( $"Grounding: {e.Message}" ); }

		var loaders = areas.SelectMany( a => a.Instances ).Concat( far ).Select( x => Host.FindModel( x.Name ) ).Where( x => x is not null ).Distinct().ToList();

		// Read the models in parallel (blocking: awaiting would need this thread back, which
		// deadlocks if the engine is blocking it waiting for the scene), then create them here.
		Workers.For( loaders.Count, i => loaders[i].Prepare() );

		foreach ( var loader in loaders )
		{
			try { await loader.GetOrCreate(); }
			catch ( Exception e ) { Log.Warning( $"{loader.RelativePath}: {e.Message}" ); }
		}

		Host.MakeReady();

		if ( missing.Count > 0 )
			Log.Info( $"Liberty City: {missing.Count} models not found, e.g. {string.Join( ", ", missing.Take( 5 ) )}" );
		Log.Info( $"Liberty City: {loaders.Count} models for {areas.Sum( a => a.Instances.Count )} placements loaded in {timer.Elapsed.TotalSeconds:0.0}s" );

		return await base.LoadAsync();
	}

	protected override void BuildScene()
	{
		var top = new GameObject( true, "Liberty City" );

		var sun = new GameObject( top, true, "Sun" );
		sun.WorldRotation = new Rotation( -0.0729315f, 0.4822396f, 0.1305433f, 0.8631827f );
		var sunLight = sun.Components.Create<DirectionalLight>();
		sunLight.LightColor = new Color( 0.944f, 0.978f, 1f );
		sunLight.SkyColor = new Color( 0.253f, 0.32f, 0.353f );
		sunLight.Shadows = true;

		foreach ( var place in Spawns )
		{
			var spawn = new GameObject( top, true, "Spawn point" );
			spawn.WorldPosition = place * DffModelLoader.Scale;
			spawn.WorldRotation = Rotation.LookAt( (WayOut - place).WithZ( 0 ) );
			spawn.Components.Create<SpawnPoint>();
		}

		// Only the grid: MapWater makes the water itself a few frames later.
		if ( water is not null )
			new GameObject( top, true, "Water" ).Components.Create<MapWater>().Grid = water.Write();

		new GameObject( top, true, "Sounds" ).Components.Create<MapSounds>().Sounds = PlacedSound.Write( sounds ?? new List<PlacedSound>() );
		new GameObject( top, true, "Street props" ).Components.Create<StreetProps>();
		new GameObject( top, true, "People" ).Components.Create<MapPeds>();
		new GameObject( top, true, "Traffic" ).Components.Create<MapTraffic>();
		new GameObject( top, true, "Parked cars" ).Components.Create<ParkedCars>();
		new GameObject( top, true, "Boats" ).Components.Create<MapBoats>();
		new GameObject( top, true, "Trains" ).Components.Create<MapTrains>();
		new GameObject( top, true, "Planes" ).Components.Create<MapPlanes>();
		new GameObject( top, true, "Lift bridge" ).Components.Create<LiftBridge>();
		new GameObject( top, true, "Police bribes" ).Components.Create<MapBribes>();

		int placed = 0, timed = 0, breakable = 0;
		var lights = new List<PlacedLight>();
		var vents = new List<(Vector3, int, Vector3, float)>();
		foreach ( var (file, instances) in areas )
		{
			var area = new GameObject( top, true, System.IO.Path.GetFileNameWithoutExtension( file ) );

			foreach ( var instance in instances )
			{
				var loader = Host.FindModel( instance.Name );
				var task = loader?.GetOrCreate();
				if ( task is null || !task.IsCompletedSuccessfully || task.Result is not Model model ) continue;

				// .ipl rotations are stored inverted.
				var q = instance.Rotation;
				var go = new GameObject( area, true, instance.Name )
				{
					LocalPosition = new Vector3( instance.Position.X, instance.Position.Y, instance.Position.Z ) * DffModelLoader.Scale,
					LocalRotation = new Rotation( -q.X, -q.Y, -q.Z, q.W ),
				};

				var scale = new Vector3( instance.Scale.X, instance.Scale.Y, instance.Scale.Z );
				if ( scale != Vector3.One && scale.x > 0 && scale.y > 0 && scale.z > 0 )
					go.LocalScale = scale;

				var renderer = go.Components.Create<ModelRenderer>();
				renderer.Model = model;

				if ( PoolPatch.Has( instance.Name ) ) go.Components.Create<PoolWater>().Kind = instance.Name;

				// Light overlays and baked shadow decals cast no shadows of their own; timed
				// objects (night window glows, lit signs) show only in their hours.
				var definition = Host.Definition( instance.Name );
				if ( definition is not null )
				{
					if ( (definition.Flags & (ObjectFlags.Additive | ObjectFlags.NoDepthWrite)) != 0 )
						renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
					if ( definition.Timed && definition.TimeOn != definition.TimeOff )
					{
						var t = go.Components.Create<TimedObject>();
						t.On = definition.TimeOn;
						t.Off = definition.TimeOff;
						renderer.Enabled = TimedObject.VisibleAt( t.On, t.Off, 12f );
						timed++;
					}
				}

				foreach ( var vent in Host.VentsOf( instance.Id ) )
					vents.Add( (go.LocalPosition / DffModelLoader.Scale + go.LocalRotation * (vent.Offset * go.LocalScale), vent.Kind, go.LocalRotation * vent.Direction, vent.Scale) );

				int firstLight = lights.Count;
				var modelLights = Host.LightsOf( instance.Id );
				float foot = modelLights.Count > 0 && Host.CollisionBounds( instance.Name ) is { } around ? around.Min.Z : 0f;
				// Red, amber, green from the top; the posts along and across take turns.
				bool traffic = modelLights.Count >= 3 && instance.Name.StartsWith( "trafficlight" );
				var heights = traffic ? modelLights.Select( l => l.Offset.Z ).Distinct().OrderByDescending( z => z ).ToList() : null;
				var facing = go.LocalRotation * Vector3.Left;
				foreach ( var light in modelLights )
				{
					var offset = new Vector3( light.Offset.X, light.Offset.Y, light.Offset.Z ) * go.LocalScale * DffModelLoader.Scale;
					lights.Add( new PlacedLight( go.LocalPosition + go.LocalRotation * offset,
						new Color32( light.Colour.R, light.Colour.G, light.Colour.B, 255 ), light.Size, light.Distance,
						light.Range * MathF.Max( 1f, (light.Offset.Z - foot) / LampHeight ) * DffModelLoader.Scale, (byte)Math.Clamp( light.Mode, 0, 255 ), light.ShadowSize, light.ShadowStrength ) );
					if ( !traffic ) continue;
					int lamp = Math.Min( 2, heights.IndexOf( light.Offset.Z ) );
					lights[^1] = lights[^1] with
					{
						Colour = TrafficLights.Colour( lamp ),
						Size = 0.6f,
						Range = 0f,
						Mode = (byte)(TrafficLights.FirstMode + TrafficLights.SetFor( facing ) * 3 + lamp),
					};
				}

				if ( model.Physics is not null )
				{
					var collider = go.Components.Create<ModelCollider>();
					collider.Static = true;
					collider.Model = model;

					if ( Host.ObjectOf( instance.Name ) is { } data )
					{
						var prop = go.Components.Create<StreetProp>();
						prop.Number = breakable;
						prop.Mass = data.Mass;
						prop.Uproot = data.Uproot;
						prop.DamageMultiplier = data.DamageMultiplier;
						prop.Effect = data.Effect;
						prop.Glass = Materials.IsGlass( instance.Name );
						prop.Surface = Host.SurfaceOf( instance.Name );
						prop.FirstLight = firstLight;
						prop.LightCount = lights.Count - firstLight;
						go.Tags.Add( StreetProp.Tag );
						breakable++;
					}
					// As s&box's own maps are tagged. The Sandbox game's cameras, behind a car or a seat, stop at that and nothing else.
					// Lamp posts and the like aren't: the view would jump at every one it passes.
					else go.Tags.Add( "world" );
				}

				placed++;
			}
		}

		// Off until CityDetail starts: until then everything's drawn in full.
		var distance = new GameObject( top, true, CityDetail.FarName );
		foreach ( var instance in far )
		{
			if ( Host.FindModel( instance.Name )?.GetOrCreate() is not { IsCompletedSuccessfully: true, Result: Model { MeshCount: > 0 } model } ) continue;
			var q = instance.Rotation;
			var go = new GameObject( distance, true, instance.Name )
			{
				LocalPosition = new Vector3( instance.Position.X, instance.Position.Y, instance.Position.Z ) * DffModelLoader.Scale,
				LocalRotation = new Rotation( -q.X, -q.Y, -q.Z, q.W ),
			};
			var renderer = go.Components.Create<ModelRenderer>( false );
			renderer.Model = model;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		new GameObject( top, true, "Detail" ).Components.Create<CityDetail>();

		var lamps = new GameObject( top, true, "Lights" );
		lamps.Tags.Add( CityDetail.AboveTag );
		lamps.Components.Create<MapLights>().Lights = MapLights.Pack( lights );

		new GameObject( top, true, "Litter" ).Components.Create<MapLitter>();
		new GameObject( top, true, "Blood" ).Components.Create<BloodLimit>();
		new GameObject( top, true, "Particles" ).Components.Create<MapParticles>().Vents = MapParticles.Pack( vents );

		Log.Info( $"Liberty City: {placed} objects placed, {timed} timed, {lights.Count} lights, {breakable} breakable, {sounds?.Count ?? 0} sounds" );
	}

	protected override void OnSceneUnloaded()
	{
		areas = null;
		far = null;
		water = null;
		sounds = null;
	}
}

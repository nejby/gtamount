using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;

namespace GTA3;

/// Roadblocks, from three stars, for whoever's being chased in a car: police cars across the road ahead, with two
/// behind each who shoot at whoever comes, and come out from there once they've got to it.
public sealed partial class MapTraffic
{
	sealed class Roadblock
	{
		public GameObject Suspect;
		public Vector3 At;
		public readonly List<GameObject> Cars = new();
		public readonly List<Ped> Crew = new();
		public bool Loose;
	}

	/// How many of 128 stretches of road there's one on, by the stars; only one in eight of the narrow ones is tried at all.
	static readonly int[] BlockChance = { 0, 0, 0, 4, 8, 10, 12 };

	/// How near a stretch of road has to come to be tried, and how near it's too late, metres.
	const float BlockFar = 95f, BlockNear = 45f;

	readonly List<Roadblock> roadblocks = new();
	readonly HashSet<(Guid, int)> passed = new();
	TimeSince sinceBlocks;
	bool blocking;

	/// For testing: one at the nearest place that would do.
	internal bool BlockNow;
	internal IEnumerable<string> Describe() => roadblocks.Select( b => $"{b.Cars.Count( c => c.IsValid() )} cars, {b.Crew.Count( p => p.IsValid() && !p.Dead )} police at {b.At / Metre:0}{(b.Loose ? " (let go)" : "")}" );

	void UpdateRoadblocks()
	{
		if ( sinceBlocks < 0.4f ) return;
		sinceBlocks = 0;
		for ( int i = roadblocks.Count - 1; i >= 0; i-- )
		{
			var block = roadblocks[i];
			if ( !block.Loose && (!block.Suspect.IsValid() || Reached( block )) )
			{
				block.Loose = true;
				foreach ( var ped in block.Crew ) if ( ped.IsValid() ) ped.Guarding = false;
			}
			if ( Viewers.Distance( Scene, block.At ) < 190f * Metre ) continue;
			// One that's been driven off in is somebody's.
			foreach ( var car in block.Cars ) if ( car.IsValid() && (car.WorldPosition - block.At).Length < 25f * Metre && car.GetComponent<BaseChair>() is not { IsOccupied: true } ) car.Destroy();
			foreach ( var ped in block.Crew ) if ( ped.IsValid() ) ped.GameObject.Destroy();
			roadblocks.RemoveAt( i );
		}
		if ( passed.Count > 4000 ) passed.Clear();
		if ( blocking || roadblocks.Count >= 3 || !MapPeds.PedsOn ) return;

		foreach ( var viewer in Viewers.Of( Scene ) )
		{
			var suspect = viewer.Player;
			int stars = suspect.IsValid() ? Math.Clamp( MapWanted.LevelOf( suspect ), 0, 6 ) : 0;
			if ( BlockChance[stars] == 0 || !suspect.Parent.IsValid() || suspect.Parent == Scene ) continue;
			var here = suspect.WorldPosition / Metre;
			var course = (PassengerSeat.RideOf( suspect )?.GetComponent<Rigidbody>()?.Velocity.WithZ( 0 ) ?? Vector3.Zero) / Metre;
			for ( int n = 0; n < roads.Nodes.Count; n++ )
			{
				var links = roads.Links[n];
				float distance = (roads.Nodes[n] - here).Length;
				if ( links.Count != 2 ) continue;
				if ( distance > BlockFar + 40f ) { passed.Remove( (viewer.Id, n) ); continue; }
				if ( distance is > BlockFar or < BlockNear || MathF.Abs( roads.Nodes[n].z - here.z ) > 9f || passed.Contains( (viewer.Id, n) ) ) continue;
				// Only where it's straight, and somewhere they're on their way to.
				var way = (roads.Nodes[links[1].To] - roads.Nodes[links[0].To]).Normal;
				if ( MathF.Abs( way.z ) > 0.15f || (roads.Nodes[links[1].To] - roads.Nodes[n]).Normal.Dot( way ) < 0.95f ) continue;
				if ( course.Length < 4f || course.Normal.Dot( (roads.Nodes[n] - here).Normal ) < 0.3f ) continue;
				var place = roads.Nodes[n] * Metre;
				if ( Watched( place, BlockNear, 70f ) || LiftBridge.IsOn( place, 25f ) ) continue;
				passed.Add( (viewer.Id, n) );
				int lanes = links[0].Lanes + links[0].Back;
				bool wide = lanes >= 4 || n % 8 == 0;
				if ( !BlockNow && (!wide || Random.Shared.Next( 128 ) >= BlockChance[stars]) ) continue;
				BlockNow = false;
				if ( (roads.Nodes[n] - here).Dot( way ) < 0f ) way = -way;
				_ = Block( suspect, stars, n, way, Math.Max( 2, lanes ) );
				return;
			}
		}
	}

	/// They've come up to it, or are past it: time to come out from behind the cars.
	static bool Reached( Roadblock block )
	{
		var to = (block.At - block.Suspect.WorldPosition).WithZ( 0 ) / Metre;
		var going = (PassengerSeat.RideOf( block.Suspect )?.GetComponent<Rigidbody>()?.Velocity.WithZ( 0 ) ?? Vector3.Zero) / Metre;
		if ( MapWanted.LevelOf( block.Suspect ) == 0 ) return true;
		return to.Length > 30f ? to.Length > 60f && going.Dot( to.Normal ) < -2f : going.Length < 5f || going.Dot( to.Normal ) < 0f;
	}

	async Task Block( GameObject suspect, int stars, int node, Vector3 way, int lanes )
	{
		blocking = true;
		try
		{
			var (name, who) = stars switch { 6 => ("barracks", "army"), 5 => ("fbicar", "fbi"), 4 => ("enforcer", "swat"), _ => ("police", "cop") };
			if ( GTA3Mount.Current is not { } host || host.CarPrefab( name ) is not { } path || roads.Models.Find( m => m.Car.Name == name )?.Car is not { } car || host.CarLayout( car ) is not { } layout ) return;
			var prefab = ResourceLibrary.Get<PrefabFile>( path ) ?? await ResourceLibrary.LoadAsync<PrefabFile>( path );
			if ( prefab is null || !this.IsValid() || !Active || !suspect.IsValid() ) return;
			if ( Scene.GetAllComponents<MapPeds>().FirstOrDefault() is not { } crowd ) return;

			var middle = roads.Nodes[node];
			var side = way.Cross( Vector3.Up ).Normal;
			float width = lanes * RoadData.Lane, length = layout.Max.Y - layout.Min.Y, height = -(layout.Wheels.Min( w => w.Z ) - layout.WheelRadius) * Metre + 2f;
			int count = Math.Clamp( (int)(width / (length + 0.25f)), 1, 5 );
			var block = new Roadblock { Suspect = suspect, At = middle * Metre };
			for ( int i = 0; i < count; i++ )
			{
				var at = (middle + side * ((i - (count - 1) * 0.5f) * (width / count))) * Metre;
				foreach ( var other in Users ) if ( other.Car.IsValid() && !other.Car.Taken && other.Car.Mission is null && (other.At - at).Length < 7f * Metre ) other.Car.GameObject.Destroy();
				var hit = Scene.Trace.Ray( at + Vector3.Up * 60f, at + Vector3.Down * 100f ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().Run();
				if ( !hit.Hit || hit.StartedSolid || hit.Normal.z < 0.6f ) continue;
				var turned = Rotation.LookAt( Random.Shared.Float() < 0.5f ? side : -side ) * Rotation.FromYaw( Random.Shared.Float( -22f, 22f ) );
				var go = GameObject.Clone( prefab, new CloneConfig { Transform = new Transform( hit.HitPosition + Vector3.Up * height, turned ), StartEnabled = false, Name = car.Name } );
				if ( !go.IsValid() ) continue;
				go.Flags |= GameObjectFlags.NotSaved;
				go.Enabled = true;
				if ( Networking.IsActive ) go.NetworkSpawn();
				if ( go.GetComponent<CarSounds>() is { } sounds ) sounds.Siren = Random.Shared.Float() < 0.5f;
				block.Cars.Add( go );
				// Two behind it, away from whoever's coming.
				foreach ( float along in new[] { -0.32f, 0.32f } )
				{
					var stand = hit.HitPosition + turned.Forward * along * length * Metre + way * ((layout.Max.X - layout.Min.X) * 0.5f + 0.8f) * Metre;
					if ( Ped.Ground( Scene, stand + Vector3.Up * 20f ) is not { } ground || crowd.Make( who, ground ) is not { } ped ) continue;
					ped.WorldRotation = Rotation.LookAt( -way );
					ped.Guard( suspect );
					block.Crew.Add( ped );
				}
			}
			if ( block.Cars.Count > 0 ) roadblocks.Add( block );
		}
		catch ( Exception e ) { Log.Warning( $"GTA III roadblock: {e.Message}\n{e.StackTrace}" ); }
		finally { blocking = false; }
	}
}

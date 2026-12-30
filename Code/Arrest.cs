using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

public sealed partial class MapWanted
{
	/// How long it takes, seconds: standing there, and then the screen going dark, both of the game's two seconds.
	internal const float BustTime = 4f;

	/// Half a day goes by at the station.
	const float HoursHeld = 12f;

	/// A policeman's got hold of a player: out of the car, and once the screen's gone dark, outside the nearest police
	/// station, without their guns or their stars. The tools of s&box's own aren't guns.
	internal static void Arrest( GameObject who, Ped by )
	{
		if ( !On || Of( who ) is not { Busted: false, Level: > 0 } r || GTA3Mount.Current is not { } host || !current.Crowd.IsValid() ) return;
		var stations = host.PoliceStations;
		if ( stations.Count == 0 ) return;
		r.Busted = true;
		r.SinceBusted = 0;
		Release( who );
		var (at, yaw) = stations.MinBy( s => (s.At - who.WorldPosition / Metre).WithZ( 0 ).LengthSquared );
		// The script leaves the height to the ground.
		var place = (at.z > -50f ? at : at.WithZ( current.Crowd.Data.Nodes.MinBy( n => (n - at).WithZ( 0 ).LengthSquared ).z )) * Metre;
		place = (Ped.Ground( current.Scene, place + Vector3.Up * 60f ) ?? place) + Vector3.Up * 4f;
		if ( CitySession.Current is not { } session ) return;
		if ( who.Network.Owner is { } owner && owner != Connection.Local ) { using ( Rpc.FilterInclude( owner ) ) session.Busted( place, yaw ); }
		else session.TakeIn( place, yaw );
		by?.Arresting();
	}

	/// Out of whatever they're sitting in.
	static void Release( GameObject who )
	{
		if ( who.GetComponent<PlayerController>() is not { } player || who.GetComponentInParent<BaseChair>() is not { } chair ) return;
		// Another player's own computer has to let them out.
		if ( player.IsProxy ) chair.AskToLeave( player );
		else chair.Eject( player );
	}

	/// Whether they're being taken in just now: nobody goes on shooting at them.
	internal static bool IsBusted( GameObject who ) => Of( who ) is { Busted: true };

	void Book( Record r )
	{
		if ( !r.Busted || r.SinceBusted < BustTime ) return;
		r.Busted = false;
		r.Clear();
		if ( r.Player.GetComponent<BaseInventoryComponent>() is { } things )
			foreach ( var gun in things.Items.OfType<BaseCombatWeapon>().Where( w => (w.UsesClips || w.UsesAmmo) && w.GetType().Name is not ("Physgun" or "Toolgun") ).ToList() ) things.Remove( gun );
		if ( r.Player.GetComponents<Component>().FirstOrDefault( c => c.GetType().Name == "Player" ) is { } player && GameApi.Property( player, "Health" ) is { CanWrite: true } health )
			health.SetValue( player, 100f );
		// Not with others about, who'd have the day end on them.
		if ( records.Count == 1 ) MapLights.Current?.Pass( HoursHeld );
	}
}

public sealed partial class CitySession
{
	float bustedAt = -1f;
	bool taken;
	Vector3 heldAt, station;
	float stationYaw;

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Busted( Vector3 place, float yaw ) => TakeIn( place, yaw );

	/// This computer's own player has been arrested.
	internal void TakeIn( Vector3 place, float yaw )
	{
		(bustedAt, taken, heldAt, station, stationYaw) = (Time.Now, false, default, place, yaw);
	}

	void UpdateBust()
	{
		if ( bustedAt < 0f ) return;
		float t = Time.Now - bustedAt, all = MapWanted.BustTime;
		if ( t > all + 2f || Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy ) is not { } control ) { bustedAt = -1f; return; }

		bool seated = control.GameObject.Parent.IsValid() && control.GameObject.Parent != Scene;
		if ( t < all )
		{
			// Hands up, and no going anywhere.
			if ( !seated && t > 0.25f )
			{
				if ( heldAt == default ) heldAt = control.WorldPosition;
				control.WorldPosition = heldAt.WithZ( MathF.Min( heldAt.z, control.WorldPosition.z ) );
				if ( control.Body.IsValid() ) control.Body.Velocity = Vector3.Zero;
			}
		}
		else if ( !taken )
		{
			taken = true;
			control.WorldPosition = station;
			control.EyeAngles = new Angles( 0f, stationYaw, 0f );
			if ( control.Body.IsValid() ) control.Body.Velocity = Vector3.Zero;
			control.GameObject.Transform.ClearInterpolation();
		}

		if ( Scene.Camera is not { } camera ) return;
		var hud = camera.Hud;
		float dark = t < all * 0.5f ? 0f : t < all ? (t - all * 0.5f) / (all * 0.5f) : 1f - (t - all) / 2f;
		if ( dark > 0f ) hud.DrawRect( new Rect( 0, 0, Screen.Width, Screen.Height ), Color.Black.WithAlpha( Math.Clamp( dark, 0f, 1f ) ) );
		if ( t >= all + 0.5f ) return;
		// It comes up in half a second or so.
		GameFont.Big( hud, GTA3Mount.Current?.GameText( "BUSTED" ) ?? "busted!", Math.Clamp( t * 1.6f, 0f, 1f ) );
	}
}

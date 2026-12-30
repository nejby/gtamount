using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Rendering;

namespace GTA3;

/// The game's own big lettering, from models/fonts.txd: a sheet of sixteen characters across, from the space on, with
/// a star for a closing bracket. Measured in the game's own screen, which is 448 high.
static class GameFont
{
	/// How high the game's screen is, in its own units.
	const float ScreenHeight = 448f;

	/// How far on the next one goes after each character, from the space, out of 32.
	static readonly byte[] Widths =
	{
		15, 14, 16, 25, 19, 26, 22, 11, 18, 18, 27, 26, 13, 19,  9, 27,
		19, 18, 19, 19, 22, 19, 20, 18, 19, 20, 12, 32, 15, 32, 15, 35,
		15, 19, 19, 19, 19, 19, 16, 19, 20,  9, 19, 20, 14, 29, 19, 20,
		19, 19, 19, 19, 21, 19, 20, 32, 20, 19, 19, 33, 31, 39, 37, 39,
		37, 21, 21, 21, 23, 21, 19, 23, 23, 10, 19, 20, 16, 26, 23, 23,
		20, 20, 20, 22, 21, 22, 22, 26, 22, 22, 23, 35, 35, 35, 35, 37,
	};

	static GTA3Mount from;
	static TxdTexture sheet;
	static readonly Dictionary<char, Texture> letters = new();

	static Texture Letter( char c )
	{
		if ( GTA3Mount.Current is not { } host ) return null;
		if ( host != from )
		{
			from = host;
			letters.Clear();
			try { sheet = Txd.Decode( host.ReadBytes( "models/fonts.txd" ), "font1" ); }
			catch ( Exception e ) { sheet = null; Log.Warning( $"GTA III lettering: {e.Message}" ); }
		}
		int index = c - ' ';
		if ( sheet is null || index < 0 || index >= Widths.Length ) return null;
		if ( letters.TryGetValue( c, out var known ) && known.IsValid() ) return known;
		int wide = sheet.Width / 16, top = (int)(index / 16 / 12.8f * sheet.Height), high = (int)(sheet.Height / 12.8f), left = index % 16 * wide;
		var rgba = new byte[wide * high * 4];
		for ( int y = 0; y < high && top + y < sheet.Height; y++ )
			Array.Copy( sheet.Rgba, ((top + y) * sheet.Width + left) * 4, rgba, y * wide * 4, wide * 4 );
		return letters[c] = Texture.Create( wide, high ).WithName( $"gta3_font_{index}" ).WithData( rgba ).Finish();
	}

	/// Units of the game's screen, in pixels.
	public static float Unit => Screen.Height / ScreenHeight;

	/// Writes something ending so far from the right of the screen and starting so far from its top, at one of the game's scales.
	public static void Write( HudPainter hud, string text, float fromRight, float fromTop, Vector2 scale, Color colour )
	{
		float unit = Unit, wide = 0f;
		foreach ( char c in text ) wide += Widths[Math.Clamp( c - ' ', 0, Widths.Length - 1 )] * scale.x;
		float x = Screen.Width - (fromRight + wide) * unit;
		foreach ( char c in text )
		{
			if ( Letter( c ) is { } letter ) hud.DrawTexture( letter, new Rect( x, fromTop * unit, 32f * scale.x * unit, 20f * scale.y * unit ), colour );
			x += Widths[Math.Clamp( c - ' ', 0, Widths.Length - 1 )] * scale.x * unit;
		}
	}

	/// One character by itself, from its left side.
	public static bool Put( HudPainter hud, char c, float fromRight, float fromTop, Vector2 scale, Color colour )
	{
		if ( Letter( c ) is not { } letter ) return false;
		hud.DrawTexture( letter, new Rect( Screen.Width - fromRight * Unit, fromTop * Unit, 32f * scale.x * Unit, 20f * scale.y * Unit ), colour );
		return true;
	}

	/// "busted!" as the game's own text has it, big, at the bottom right.
	public static void Big( HudPainter hud, string text, float strength )
	{
		var scale = new Vector2( 2f, 2f );
		Write( hud, text, 16f, ScreenHeight - 78f, scale, Color.Black.WithAlpha( 0.75f * strength ) );
		Write( hud, text, 20f, ScreenHeight - 82f, scale, Color.FromBytes( 170, 123, 87 ).WithAlpha( strength ) );
	}
}

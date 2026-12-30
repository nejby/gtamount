using System;
using System.Linq;
using System.Reflection;
using Editor;
using Sandbox;

/// The engine puts a mount's console variables (gta3_...) in the console only when the mount is installed, as it is
/// in the normal game. Here in the editor it's an open project, which is passed over, so this does it: when the mount
/// has loaded, and again each time it's rebuilt. Editor only; not part of the mount.
public static class GTA3Console
{
	const string Ident = "gta3";

	static Assembly known;
	static RealTimeSince sinceLook;

	[EditorEvent.Frame]
	public static void Look()
	{
		if ( sinceLook < 1f ) return;
		sinceLook = 0;
		var mount = Sandbox.Mounting.Directory.Get( Ident );
		var assembly = mount is { IsMounted: true } ? mount.GetType().Assembly : null;
		if ( assembly == known ) return;

		var console = typeof( Sandbox.Mounting.Directory ).Assembly.GetType( "Sandbox.ConVarSystem" ) ?? typeof( Sandbox.ConsoleSystem ).Assembly.GetType( "Sandbox.ConVarSystem" );
		var methods = console?.GetMethods( BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic );
		var add = methods?.FirstOrDefault( m => m.Name == "AddAssembly" );
		var remove = methods?.FirstOrDefault( m => m.Name == "RemoveAssembly" );
		var old = known;
		known = assembly;
		if ( add is null || remove is null || add.GetParameters().Length != 3 )
		{
			Log.Warning( "GTA III: this version of the editor registers console variables differently, so the gta3_ ones aren't available in it" );
			return;
		}
		try
		{
			if ( old is not null ) remove.Invoke( null, new object[] { old } );
			if ( assembly is not null ) add.Invoke( null, new object[] { assembly, "mount", null } );
		}
		catch ( Exception e ) { Log.Warning( $"GTA III: couldn't register the console variables: {(e.InnerException ?? e).Message}" ); }
	}

	/// gta3_folder "D:\Games\GTA III": use the copy of the game there (from Rockstar's launcher or a CD), or "steam" for
	/// Steam's. With nothing, says which it's using. The same as "Choose GTA III folder.bat", which is there for the normal
	/// game: a mount's own commands only work once it has found the game.
	[ConCmd( "gta3_folder", Help = "GTA III: the folder with gta3.exe in it, in quotes, for a copy that isn't Steam's; or steam" )]
	public static void Folder( string folder = "" )
	{
		var mounts = System.IO.Path.Combine( Editor.FileSystem.Root.GetFullPath( "/" ), "mounts", "gtamount" );
		var tool = System.IO.Path.Combine( mounts, "Choose GTA III folder.bat" );
		folder = folder.Trim().Trim( '"' );
		if ( folder.Length == 0 )
		{
			var ours = System.IO.Path.Combine( Editor.FileSystem.Root.GetFullPath( "/" ), "core", "gta3_mount" );
			var link = new System.IO.DirectoryInfo( System.IO.Path.Combine( ours, "game" ) );
			var config = System.IO.Path.Combine( ours, "gta3_config.txt" );
			var copy = System.IO.File.Exists( config ) ? System.IO.File.ReadAllLines( config ).FirstOrDefault( x => x.TrimStart().StartsWith( "copy" ) )?.Split( '=' ).Last().Trim() : null;
			Log.Info( $"GTA III: set to {copy ?? "steam"}; the retail copy's folder is {(link.Exists ? link.LinkTarget ?? link.FullName : "not chosen")}" );
			return;
		}
		if ( !System.IO.File.Exists( tool ) ) { Log.Warning( $"GTA III: {tool} isn't there" ); return; }
		if ( folder.IndexOfAny( new[] { '"', '%', '\n', '\r' } ) >= 0 ) { Log.Warning( "GTA III: a folder can't have those characters in it" ); return; }

		var start = new System.Diagnostics.ProcessStartInfo( "cmd.exe" ) { Arguments = $"/d /s /c \"\"{tool}\" \"{folder.TrimEnd( '\\' )}\"\"", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		using var process = System.Diagnostics.Process.Start( start );
		var said = process.StandardOutput.ReadToEnd().Trim();
		process.WaitForExit();
		foreach ( var line in said.Split( '\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries ) )
			if ( process.ExitCode == 0 ) Log.Info( $"GTA III: {line}" ); else Log.Warning( $"GTA III: {line}" );
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using Sandbox;

namespace GTA3;

/// An entry in a GTA III archive: its name and where it is, in 2048-byte sectors.
public readonly record struct ImgEntry( string Name, int Sector, int Sectors )
{
	public long Offset => (long)Sector * ImgArchive.SectorSize;
	public int Size => Sectors * ImgArchive.SectorSize;
}

/// GTA III's archives: a .dir listing 32-byte entries (sector, sector count, a 24-byte name)
/// and the .img of the same name holding the data.
public sealed class ImgArchive
{
	public const int SectorSize = 2048;

	readonly BaseFileSystem fileSystem;

	/// The .img's path in the game folder, e.g. models/gta3.img.
	public string Path { get; }
	public IReadOnlyList<ImgEntry> Entries { get; }

	ImgArchive( BaseFileSystem fileSystem, string path, List<ImgEntry> entries )
	{
		this.fileSystem = fileSystem;
		Path = path;
		Entries = entries;
	}

	public static ImgArchive Open( BaseFileSystem fileSystem, string imgPath )
	{
		var dirPath = imgPath[..^".img".Length] + ".dir";
		var dir = fileSystem.ReadAllBytes( dirPath ).ToArray();
		var entries = new List<ImgEntry>( dir.Length / 32 );

		for ( int at = 0; at + 32 <= dir.Length; at += 32 )
		{
			int sector = Rw.I32( dir, at );
			int sectors = Rw.I32( dir, at + 4 );
			var name = Rw.Text( dir, at + 8, 24 );
			if ( name.Length == 0 || sectors <= 0 ) continue;
			entries.Add( new ImgEntry( name, sector, sectors ) );
		}

		return new ImgArchive( fileSystem, imgPath, entries );
	}

	public Stream OpenStream() => fileSystem.OpenRead( Path, FileMode.Open );

	public byte[] Read( in ImgEntry entry )
	{
		using var stream = OpenStream();
		return Read( stream, entry );
	}

	public byte[] Read( Stream stream, in ImgEntry entry )
	{
		var data = new byte[entry.Size];
		stream.Seek( entry.Offset, SeekOrigin.Begin );
		int read = 0;
		while ( read < data.Length )
		{
			int n = stream.Read( data, read, data.Length - read );
			if ( n <= 0 ) break;
			read += n;
		}
		return read == data.Length ? data : data.AsSpan( 0, read ).ToArray();
	}
}

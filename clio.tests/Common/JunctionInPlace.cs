using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Clio.Common;
using Microsoft.Win32.SafeHandles;
using PinnedPath = Clio.Common.WindowsConfinedFileAccess.PinnedPath;

namespace Clio.Tests.Common;

/// <summary>
/// Turns an existing empty folder into a junction without renaming or recreating it, so handles already open on the
/// folder stay open on what is then a link. <c>mklink</c> can only create a new one.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class JunctionInPlace {

	private const uint GenericWrite = 0x40000000;
	private const uint SetReparsePoint = 0x000900A4;

	internal static void Set(string folder, string target) {
		byte[] substituteName = Encoding.Unicode.GetBytes(@"\??\" + target);
		using MemoryStream buffer = new();
		using BinaryWriter writer = new(buffer);
		writer.Write(WindowsConfinedFileAccess.ReparseTagMountPoint);
		// The length covers everything after the 8-byte header: four name offsets and lengths, then both names, each
		// with its terminating zero.
		writer.Write((ushort)(8 + substituteName.Length + 2 + 2));
		writer.Write((ushort)0);
		writer.Write((ushort)0);
		writer.Write((ushort)substituteName.Length);
		writer.Write((ushort)(substituteName.Length + 2));
		writer.Write((ushort)0);
		writer.Write(substituteName);
		writer.Write((ushort)0);
		writer.Write((ushort)0);
		byte[] data = buffer.ToArray();
		using SafeFileHandle handle = PinnedPath.CreateFileW(folder, GenericWrite,
			PinnedPath.FileShareReadWriteDelete, IntPtr.Zero, PinnedPath.OpenExisting,
			PinnedPath.BackupSemantics | PinnedPath.OpenReparsePoint, IntPtr.Zero);
		if (handle.IsInvalid
			|| !DeviceIoControl(handle, SetReparsePoint, data, (uint)data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero)) {
			throw new Win32Exception(Marshal.GetLastWin32Error());
		}
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode, byte[] input, uint inputSize,
		IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
}

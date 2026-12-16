using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Clio.Tests.Common;

/// <summary>
/// Turns an existing empty folder into a junction without renaming or recreating it, so handles already open on the
/// folder stay open on what is then a link. <c>mklink</c> can only create a new one.
/// </summary>
internal static class JunctionInPlace {

	private const uint GenericWrite = 0x40000000;
	private const uint ShareAll = 0x00000007;
	private const uint OpenExisting = 3;
	private const uint BackupSemanticsOpenReparsePoint = 0x02200000;
	private const uint SetReparsePoint = 0x000900A4;
	private const uint MountPointTag = 0xA0000003;

	internal static void Set(string folder, string target) {
		byte[] substituteName = Encoding.Unicode.GetBytes(@"\??\" + target);
		using MemoryStream buffer = new();
		using BinaryWriter writer = new(buffer);
		writer.Write(MountPointTag);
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
		using SafeFileHandle handle = CreateFileW(folder, GenericWrite, ShareAll, IntPtr.Zero, OpenExisting,
			BackupSemanticsOpenReparsePoint, IntPtr.Zero);
		if (handle.IsInvalid
			|| !DeviceIoControl(handle, SetReparsePoint, data, (uint)data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero)) {
			throw new Win32Exception(Marshal.GetLastWin32Error());
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
		IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode, byte[] input, uint inputSize,
		IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
}

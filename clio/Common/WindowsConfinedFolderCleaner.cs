using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using PinnedPath = Clio.Common.WindowsConfinedFileAccess.PinnedPath;

namespace Clio.Common;

/// <summary>
/// Windows implementation of <see cref="IConfinedFolderCleaner"/>: opens every entry with <c>NtCreateFile</c>
/// relative to the handle of the folder above it, and deletes through the handle of the entry itself.
/// </summary>
/// <remarks>
/// Win32 has no relative open, which is why this goes to <c>ntdll</c>. <c>FILE_OPEN_REPARSE_POINT</c> opens a link
/// itself instead of its target, so a folder handle is checked before anything is opened below it. Every share mode is
/// allowed: the handles do not have to block a rename, because no later step resolves a path again.
/// <para>
/// That holds for a local disk only. An SMB request has no field for a parent handle, so the server resolves the whole
/// path at every open and follows a link swapped in. A root on a remote volume is therefore refused.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class WindowsConfinedFolderCleaner : IConfinedFolderCleaner {

	/// <inheritdoc/>
	public void EmptyAndRemove(string root, string folder, Func<string, bool> isOwnFile) {
		string[] components = ConfinedFolderCleaner.ComponentsBelow(root, folder);
		using SafeFileHandle parent = OpenParent(root, components);
		using SafeFileHandle target = OpenFolder(parent, components[^1], ListDirectory);
		foreach (string file in ConfinedFolderCleaner.OwnFileNames(folder, isOwnFile)) {
			using SafeFileHandle entry = OpenRelative(target, file, Delete, NonDirectoryFile);
			DeleteByHandle(entry, file);
		}
		// Delete access is asked for only here: a process working in the folder refuses it, and the files can go anyway.
		using SafeFileHandle emptied = OpenFolder(target, SameFolder, Delete);
		DeleteByHandle(emptied, folder);
	}

	private static SafeFileHandle OpenParent(string root, string[] components) {
		SafeFileHandle current = PinnedPath.CreateFileW(
			WithoutLengthLimit(root), ListDirectory, PinnedPath.FileShareReadWriteDelete, IntPtr.Zero, PinnedPath.OpenExisting,
			PinnedPath.BackupSemantics, IntPtr.Zero);
		if (current.IsInvalid) {
			int error = Marshal.GetLastWin32Error();
			current.Dispose();
			throw new IOException($"could not open '{root}' (error {error}).");
		}
		if (!IsOnLocalVolume(current)) {
			current.Dispose();
			throw new IOException($"'{root}' is not on a local disk; refusing to delete below it.");
		}
		foreach (string component in components[..^1]) {
			// Disposed whether the child opens or not; only the last handle is handed out.
			using SafeFileHandle above = current;
			current = OpenFolder(above, component, ListDirectory);
		}
		return current;
	}

	private static string WithoutLengthLimit(string path) {
		string full = Path.GetFullPath(path);
		return full.StartsWith(@"\\", StringComparison.Ordinal) ? full : @"\\?\" + full;
	}

	// A volume that cannot be asked counts as remote.
	private static bool IsOnLocalVolume(SafeFileHandle handle) =>
		NtQueryVolumeInformationFile(handle, out _, out DeviceInformation device,
			(uint)Marshal.SizeOf<DeviceInformation>(), FileFsDeviceInformation) >= 0
		&& (device.Characteristics & RemoteDevice) == 0;

	private static SafeFileHandle OpenFolder(SafeFileHandle parent, string name, uint access) {
		SafeFileHandle handle = OpenRelative(parent, name, access, DirectoryFile);
		if (WindowsConfinedFileAccess.TryGetReparseTag(handle, out uint tag)
			&& !WindowsConfinedFileAccess.IsLinkTag(tag)) {
			return handle;
		}
		handle.Dispose();
		throw new IOException($"{DisplayName(name)} is a symbolic link or a junction, or could not be inspected; refusing to continue.");
	}

	private static string DisplayName(string name) => name == SameFolder ? "the emptied folder" : $"'{name}'";

	private static SafeFileHandle OpenRelative(SafeFileHandle parent, string name, uint access, uint kind) {
		IntPtr buffer = Marshal.StringToHGlobalUni(name);
		IntPtr objectName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
		try {
			ushort length = checked((ushort)(name.Length * sizeof(char)));
			Marshal.StructureToPtr(
				new UnicodeString { Length = length, MaximumLength = length, Buffer = buffer }, objectName, false);
			ObjectAttributes attributes = new() {
				Length = (uint)Marshal.SizeOf<ObjectAttributes>(),
				RootDirectory = parent,
				ObjectName = objectName,
				Attributes = CaseInsensitive
			};
			int status = NtCreateFile(out SafeFileHandle handle, access | ReadAttributes | Synchronize, in attributes,
				out _, IntPtr.Zero, 0, PinnedPath.FileShareReadWriteDelete, OpenExistingOnly,
				kind | OpenReparsePoint | SynchronousIoNonAlert, IntPtr.Zero, 0);
			if (status < 0) {
				handle.Dispose();
				throw new IOException($"could not open {DisplayName(name)} relative to its folder (status 0x{status:X8}).");
			}
			return handle;
		}
		finally {
			Marshal.FreeHGlobal(objectName);
			Marshal.FreeHGlobal(buffer);
		}
	}

	private static void DeleteByHandle(SafeFileHandle handle, string name) {
		// POSIX semantics take the name away at once, even while a virus scanner or an indexer has the file open;
		// without them the name stays until the last handle closes and the folder would not count as empty.
		uint flags = DispositionDelete | DispositionPosixSemantics;
		if (SetFileInformationByHandle(handle, FileDispositionInfoEx, ref flags, sizeof(uint))) {
			return;
		}
		int error = Marshal.GetLastWin32Error();
		// FAT knows only the original form, whose argument is a one-byte BOOLEAN.
		if (error is ErrorInvalidFunction or ErrorNotSupported or ErrorInvalidParameter) {
			uint delete = 1;
			if (SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, sizeof(byte))) {
				return;
			}
			error = Marshal.GetLastWin32Error();
		}
		throw new IOException($"could not delete '{name}' (error {error}).");
	}

	/// <summary>An empty name relative to a handle opens the very folder the handle belongs to.</summary>
	private const string SameFolder = "";

	private const uint ListDirectory = 0x00000001;
	private const uint ReadAttributes = 0x00000080;
	private const uint Delete = 0x00010000;
	private const uint Synchronize = 0x00100000;

	private const uint CaseInsensitive = 0x00000040;

	private const uint OpenExistingOnly = 1;

	private const uint DirectoryFile = 0x00000001;
	private const uint SynchronousIoNonAlert = 0x00000020;
	private const uint NonDirectoryFile = 0x00000040;
	private const uint OpenReparsePoint = 0x00200000;

	private const int FileDispositionInfo = 4;
	private const int FileDispositionInfoEx = 21;
	private const uint DispositionDelete = 0x00000001;
	private const uint DispositionPosixSemantics = 0x00000002;

	private const int FileFsDeviceInformation = 4;
	private const uint RemoteDevice = 0x00000010;

	private const int ErrorInvalidFunction = 1;
	private const int ErrorNotSupported = 50;
	private const int ErrorInvalidParameter = 87;

	[StructLayout(LayoutKind.Sequential)]
	private struct UnicodeString {

		public ushort Length;
		public ushort MaximumLength;
		public IntPtr Buffer;

	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ObjectAttributes {

		public uint Length;
		/// <summary>The marshaller keeps the handle open for the duration of the call.</summary>
		public SafeFileHandle RootDirectory;
		public IntPtr ObjectName;
		public uint Attributes;
		public IntPtr SecurityDescriptor;
		public IntPtr SecurityQualityOfService;

	}

	[StructLayout(LayoutKind.Sequential)]
	private struct IoStatusBlock {

		public IntPtr Status;
		public IntPtr Information;

	}

	[StructLayout(LayoutKind.Sequential)]
	private struct DeviceInformation {

		public uint DeviceType;
		public uint Characteristics;

	}

	[DllImport("ntdll.dll")]
	private static extern int NtQueryVolumeInformationFile(SafeFileHandle file, out IoStatusBlock ioStatusBlock,
		out DeviceInformation information, uint length, int informationClass);

	[DllImport("ntdll.dll")]
	private static extern int NtCreateFile(out SafeFileHandle handle, uint desiredAccess,
		in ObjectAttributes objectAttributes, out IoStatusBlock ioStatusBlock, IntPtr allocationSize,
		uint fileAttributes, uint shareAccess, uint createDisposition, uint createOptions, IntPtr eaBuffer,
		uint eaLength);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetFileInformationByHandle(SafeFileHandle file, int fileInformationClass,
		ref uint fileInformation, uint bufferSize);
}

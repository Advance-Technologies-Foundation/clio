using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Clio.Common;

/// <summary>
/// Keeps a detached child from inheriting this process's own handles on Windows.
/// </summary>
/// <remarks>
/// <c>Process.Start</c> with redirected streams creates the child with <c>bInheritHandles: true</c> and no
/// handle list, so the child receives EVERY inheritable handle even though its own streams are redirected. A
/// caller that captures our output through a pipe then sees no end of file until the detached child exits. The
/// standard handles are not the only copies of that pipe: <c>cmd</c> hands us a further one whenever it pipes
/// or redirects our output itself (<c>clio ver 2>&amp;1</c>), at a handle value nothing announces, so every
/// inheritable handle is covered. Unix replaces descriptors 0-2 in the child, so it is unaffected.
/// </remarks>
internal static class WindowsHandleInheritance {
	private const int HandleFlagInherit = 1;
	// Handle values are multiples of 4. An inherited handle keeps the value it had in the parent, so the scan runs
	// to a fixed bound far above what a shell reaches instead of stopping at this process's own handle count.
	private const int HandleValueStep = 4;
	private const int MaximumHandleValue = 0x40000;
	private static readonly int[] StandardHandleIds = [-10, -11, -12];
	private static readonly object SuspensionLock = new();

	/// <summary>
	/// Runs <paramref name="start"/> while no handle this process already holds is inheritable, then restores
	/// them. A later child that shares this process's output needs the flag back, so it is never cleared for good.
	/// </summary>
	/// <param name="start">
	/// The process launch to run. The pipe ends it creates for the child stay inheritable, because they do not
	/// exist yet when the flags are cleared.
	/// </param>
	/// <returns>The value returned by <paramref name="start"/>.</returns>
	/// <remarks>
	/// The flags are process-wide: a redirected child started on another thread at the same moment can lose its
	/// streams. Use it only where no other launch runs concurrently, as in the startup update check.
	/// </remarks>
	internal static bool RunSuspended(Func<bool> start) {
		if (!OperatingSystem.IsWindows()) {
			return start();
		}
		lock (SuspensionLock) {
			List<IntPtr> suspended = [];
			try {
				SuspendInheritableHandles(suspended);
				return start();
			}
			finally {
				foreach (IntPtr handle in suspended) {
					SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit);
				}
			}
		}
	}

	private static void SuspendInheritableHandles(List<IntPtr> suspended) {
		// By lookup first: a standard handle inherited from a parent with a huge handle table can lie above the bound.
		foreach (int id in StandardHandleIds) {
			SuspendIfInheritable(GetStdHandle(id), suspended);
		}
		for (int value = HandleValueStep; value <= MaximumHandleValue; value += HandleValueStep) {
			SuspendIfInheritable(new IntPtr(value), suspended);
		}
	}

	private static void SuspendIfInheritable(IntPtr handle, List<IntPtr> suspended) {
		// A value that names no open handle fails the query and is left alone.
		if (GetHandleInformation(handle, out int flags) && (flags & HandleFlagInherit) != 0
			&& SetHandleInformation(handle, HandleFlagInherit, 0)) {
			suspended.Add(handle);
		}
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern IntPtr GetStdHandle(int standardHandle);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetHandleInformation(IntPtr handle, out int flags);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);
}

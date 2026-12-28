using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Clio.Common;

/// <summary>
/// Keeps a detached child from inheriting this process's own standard handles on Windows.
/// </summary>
/// <remarks>
/// <c>Process.Start</c> with redirected streams creates the child with <c>bInheritHandles: true</c> and no
/// handle list, so the child receives EVERY inheritable handle, this process's stdout and stderr included,
/// even though its own streams are redirected. A caller that captures our output through a pipe then sees no
/// end of file until the detached child exits. Unix replaces descriptors 0-2 in the child, so it is unaffected.
/// </remarks>
internal static class WindowsStandardHandleInheritance {
	private const int HandleFlagInherit = 1;
	private static readonly int[] StandardHandleIds = [-10, -11, -12];
	private static readonly object SuspensionLock = new();

	/// <summary>
	/// Runs <paramref name="start"/> while the standard handles are not inheritable, then restores them. A
	/// later child that shares this process's output needs the flag back, so it is never cleared for good.
	/// </summary>
	/// <param name="start">The process launch to run.</param>
	/// <returns>The value returned by <paramref name="start"/>.</returns>
	internal static bool RunSuspended(Func<bool> start) {
		if (!OperatingSystem.IsWindows()) {
			return start();
		}
		lock (SuspensionLock) {
			List<IntPtr> suspended = [];
			try {
				foreach (int id in StandardHandleIds) {
					IntPtr handle = GetStdHandle(id);
					// A missing or invalid standard handle fails the query and is left alone.
					if (GetHandleInformation(handle, out int flags) && (flags & HandleFlagInherit) != 0
						&& SetHandleInformation(handle, HandleFlagInherit, 0)) {
						suspended.Add(handle);
					}
				}
				return start();
			}
			finally {
				foreach (IntPtr handle in suspended) {
					SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit);
				}
			}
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

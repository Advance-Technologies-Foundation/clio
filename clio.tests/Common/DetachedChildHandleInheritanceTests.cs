using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
[NonParallelizable]
[Platform("Win")]
public sealed class DetachedChildHandleInheritanceTests {
	private const int StandardOutputHandle = -11;
	private const int HandleFlagInherit = 1;

	[TestCase(true, TestName = "FireAndForgetAsync_ShouldNotHoldCallersOutputPipe_WhenItIsStandardOutput")]
	[TestCase(false, TestName = "FireAndForgetAsync_ShouldNotHoldCallersOutputPipe_WhenItIsAnExtraInheritedHandle")]
	[Description("A caller capturing clio's output through a pipe reaches end of file while the detached child still runs, whether clio holds the pipe as its standard output or as the extra copy cmd leaves it, and the handle stays inheritable for later children.")]
	public async Task FireAndForgetAsync_ShouldNotHoldCallersOutputPipe_WhenOutputIsDiscarded(bool isStandardOutput) {
		// Arrange
		ProcessExecutor sut = new(Substitute.For<ILogger>());
		using AnonymousPipeServerStream caller = new(PipeDirection.In, HandleInheritability.Inheritable);
		IntPtr original = GetStdHandle(StandardOutputHandle);
		ProcessLaunchResult launch;
		int flagsAfterLaunch;

		// Act
		try {
			if (isStandardOutput) {
				SetStdHandle(StandardOutputHandle, caller.ClientSafePipeHandle.DangerousGetHandle());
			}
			launch = await sut.FireAndForgetAsync(new ProcessExecutionOptions("ping", "-n 30 127.0.0.1") {
				DiscardOutput = true
			});
			GetHandleInformation(caller.ClientSafePipeHandle.DangerousGetHandle(), out flagsAfterLaunch);
		}
		finally {
			SetStdHandle(StandardOutputHandle, original);
		}
		caller.DisposeLocalCopyOfClientHandle();
		Task<int> read = Task.Run(() => caller.ReadByte());
		bool reachedEnd = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5))) == read;
		using Process child = Process.GetProcessById(launch.ProcessId!.Value);
		bool childWasRunning = !child.HasExited;
		child.Kill();
		await read;

		// Assert
		launch.Started.Should().BeTrue(because: "the detached child must start");
		childWasRunning.Should().BeTrue(because: "end of file proves nothing once the child has exited");
		reachedEnd.Should().BeTrue(because: "the caller must not wait for a child it does not know about");
		(flagsAfterLaunch & HandleFlagInherit).Should().Be(HandleFlagInherit,
			because: "a later child that shares clio's output still needs to inherit the handle");
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern IntPtr GetStdHandle(int standardHandle);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetStdHandle(int standardHandle, IntPtr handle);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetHandleInformation(IntPtr handle, out int flags);
}

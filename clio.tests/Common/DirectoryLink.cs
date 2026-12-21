using System;
using System.Diagnostics;
using System.IO;
using FluentAssertions;

namespace Clio.Tests.Common;

/// <summary>
/// Creates a folder link for a test: a junction on Windows, which any account may create, a symbolic link elsewhere.
/// </summary>
internal static class DirectoryLink {

	internal static void Create(string link, string target) {
		if (!OperatingSystem.IsWindows()) {
			Directory.CreateSymbolicLink(link, target);
			return;
		}
		ProcessStartInfo start = new("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
		foreach (string argument in new[] { "/c", "mklink", "/J", link, target }) {
			start.ArgumentList.Add(argument);
		}
		using Process process = Process.Start(start)!;
		process.WaitForExit(TimeSpan.FromSeconds(30)).Should().BeTrue(
			because: "a junction that is never created must fail the test, not hang the run");
		process.ExitCode.Should().Be(0, because: "the junction is the test's setup");
		File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint).Should().BeTrue(
			because: "a plain folder in place of the link would let the test pass without testing anything");
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Text;
using System.Text.Unicode;

namespace Clio.Common
{
	#region Interface: IFileSystem

	/// <summary>
	/// The IFileSystem interface provides methods for interacting with the file system.
	/// </summary>
	public interface IFileSystem
	{
		public FileSystemStream CreateFile(string filePath);

		#region Methods: Public

		/// <summary>
		/// Retrieves the hash of a directory using the specified algorithm.
		/// </summary>
		/// <param name="directoryPath">The path of the directory to hash.</param>
		/// <param name="algorithm">The hashing algorithm to use. Defaults to SHA256.</param>
		/// <returns>A string representing the hash of the directory.</returns>
		public string GetDirectoryHash(string directoryPath, FileSystem.Algorithm algorithm = FileSystem.Algorithm.SHA256);
			
		byte[] ReadAllBytes(string filePath);
		FileSystemStream FileOpenStream(string filePath, FileMode mode, FileAccess access, FileShare share);

		/// <summary>Opens the file for reading and returns a forward-only stream over its bytes.</summary>
		System.IO.Stream OpenReadStream(string filePath);
		public IDirectoryInfo GetDirectoryInfo(string path);
		

		public long GetFileSize(string filePath);
		long GetFileSize(IFileInfo fileInfo);


		/// <summary>
		/// Appends the specified text to the end of the file at the given path using the provided encoding.
		/// </summary>
		/// <param name="filePath">The path of the file to append text to.</param>
		/// <param name="contents">The text content to append.</param>
		/// <param name="encoding">The encoding to use when writing the text. Use Utf8NoBom as default</param>
		void AppendTextToFile(string filePath, string contents, Encoding encoding = null);
		
		/// <summary>
		/// Creates a symbolic link at the specified path that points to the target path.
		/// </summary>
		/// <param name="path">The path where the symbolic link should be created.</param>
		/// <param name="pathToTarget">The path that the symbolic link should point to.</param>
		/// <returns>An object that represents the symbolic link.</returns>
		/// <exception cref="System.ArgumentNullException">Thrown when the path or pathToTarget is null</exception>
		/// <exception cref="System.ArgumentException">Thrown when – path or pathToTarget is empty. -or- path or pathToTarget contains invalid path characters.</exception>
		/// <exception cref="System.IO.IOException"> A file or directory already exists in the location of path. -or- An I/O error occurred</exception>
		IFileSystemInfo CreateSymLink(string path, string pathToTarget);
		
		/// <inheritdoc cref="System.IO.Abstractions.IDirectory.CreateSymbolicLink(string,string)"/>
		IFileSystemInfo CreateDirectorySymLink(string path, string pathToTarget);
		
		/// <inheritdoc cref="System.IO.Abstractions.IFile.CreateSymbolicLink(string,string)"/>
		IFileSystemInfo CreateFileSymLink(string path, string pathToTarget);

		/// <summary>
		/// Tells whether any segment from <paramref name="confinementRoot"/> down to
		/// <paramref name="path"/> is a symbolic link, a junction, or any other reparse point.
		/// </summary>
		/// <param name="confinementRoot">Folder the path must stay inside. The root itself is NOT probed: the walk terminates there.</param>
		/// <param name="path">Path about to be written, cleared or deleted. It need not exist yet.</param>
		/// <returns>
		/// True when a link stands anywhere on that ancestry, or when the walk cannot reach the root.
		/// False when every segment is a real file or directory, and when the path is not under the root
		/// at all - that case is not this root's to confine.
		/// </returns>
		/// <remarks>
		/// A canonical string-prefix confinement check is lexical: it still follows a link that already
		/// exists on disk, so a caller that has to keep writes and deletes inside a folder has to reject
		/// the links themselves. Only the segments below the root are walked: a workspace legitimately
		/// sits under a linked path - on macOS the temp directory is reached through /var -> /private/var -
		/// and walking on to the filesystem root would refuse every such workspace.
		/// </remarks>
		bool HasLinkWithin(string confinementRoot, string path);

		/// <summary>
		/// Checks if a file exists at the given file path. If the file exists and the delete flag is set to true, the file is deleted.
		/// If the file exists and the delete flag is set to false, an exception is thrown.
		/// </summary>
		/// <param name="filePath">The path of the file to check or delete.</param>
		/// <param name="delete">A flag indicating whether to delete the file if it exists.</param>
		/// <exception cref="System.Exception">Thrown when the file exists and the delete flag is set to false.</exception>
		void CheckOrDeleteExistsFile(string filePath, bool delete);

		void CopyFiles(IEnumerable<string> filesPaths, string destinationDirectory, bool overwrite);
		
		/// <inheritdoc cref="System.IO.Abstractions.IFile.Copy(string,string,bool)"/>
		void CopyFile(string from, string to, bool overwrite);

		/// <summary>
		/// Deletes the file at the specified path.
		/// </summary>
		/// <param name="filePath">The path of the file to delete.</param>
		/// <returns>True if the file was deleted, false otherwise.</returns>
		/// <inheritdoc cref="System.IO.Abstractions.IFile.Delete(string)"/>
		bool DeleteFile(string filePath);

		/// <summary>
		/// Deletes the file at the specified path if it exists.
		/// </summary>
		/// <param name="filePath">The path of the file to delete.</param>
		/// <returns>True if the file was deleted, false otherwise.</returns>
		/// <inheritdoc cref="DeleteFile"/>
		bool DeleteFileIfExists(string filePath);

		/// <inheritdoc cref="System.IO.Abstractions.IFile.Exists(string)"/>
		bool ExistsFile(string filePath);

		string ExtractFileNameFromPath(string filePath);

		string ExtractFileExtensionFromPath(string filePath);

		string GetFileNameWithoutExtension(IFileInfo fileInfo);

		string[] GetFiles(string directoryPath);

		string[] GetFiles(string directoryPath, string searchPattern, SearchOption searchOption);

		

		/// <summary>
		/// Checks if the file at the given path is read-only.
		/// </summary>
		/// <param name="filePath">The path of the file to check.</param>
		/// <returns>True if the file is read-only, false otherwise.</returns>
		bool IsReadOnlyFile(string filePath);

		/// <inheritdoc cref="System.IO.Abstractions.IFile.Move(string, string)"/>
		void MoveFile(string oldFilePath, string newFilePath);

		/// <summary>
		/// Resets the read-only attribute of the file at the given path.
		/// </summary>
		/// <param name="filePath">The path of the file to reset the read-only attribute for.</param>
		/// <exception cref="T:System.ArgumentException">.NET Framework and .NET Core versions older than 2.1: <paramref name="filePath" />
		/// is empty, contains only white spaces, contains invalid characters, or the file attribute is invalid.</exception>
		/// <exception cref="T:System.IO.PathTooLongException">The specified path, file name, or both exceed the system-defined maximum length.</exception>
		/// <exception cref="T:System.NotSupportedException"><paramref name="filePath" /> is in an invalid format.</exception>
		/// <exception cref="T:System.IO.DirectoryNotFoundException">The specified path is invalid, (for example, it is on an unmapped drive).</exception>
		/// <exception cref="T:System.IO.FileNotFoundException">The file cannot be found.</exception>
		/// <exception cref="T:System.UnauthorizedAccessException"><paramref name="filePath" /> specified a file that is read-only.
		/// 
		/// -or-
		/// 
		/// This operation is not supported on the current platform.
		/// 
		/// -or-
		/// 
		/// <paramref name="filePath" /> specified a directory.
		/// 
		/// -or-
		/// 
		/// The caller does not have the required permission.</exception>
		void ResetFileReadOnlyAttribute(string filePath);

		/// <inheritdoc cref="System.IO.Abstractions.IFile.ReadAllText(string)"/>
		string ReadAllText(string filePath);

		/// <inheritdoc cref="System.IO.Abstractions.IFile.WriteAllText(string, string)"/>
		/// <remarks>Enforces UTF No BOM encoding</remarks>
		void WriteAllTextToFile(string filePath, string contents);

		/// <inheritdoc cref="System.IO.Abstractions.IFile.WriteAllText(string, string, Encoding)"/>
		void WriteAllTextToFile(string filePath, string contents, Encoding encoding);

		/// <summary>
		/// Writes <paramref name="contents"/> to <paramref name="filePath"/> with owner-read/write
		/// permissions set at creation time (Unix mode <c>0600</c>), eliminating the race window that
		/// exists when creating a world-readable file and then hardening it in a second step.
		/// On Windows the call falls back to a standard write (the per-user profile ACL is the security
		/// boundary there, mirroring <see cref="FileSecurityHardening"/>).
		/// </summary>
		void WriteOwnerOnlyTextToFile(string filePath, string contents);

		/// <summary>
		/// Writes <paramref name="contents"/> to <paramref name="filePath"/> the way
		/// <see cref="WriteOwnerOnlyTextToFile"/> does, but through a sibling temporary file that is then
		/// moved over the target in one step. A concurrent reader therefore sees either the whole previous
		/// file or the whole new one — never a truncated prefix, which is what an in-place write exposes
		/// while it is running.
		/// </summary>
		/// <param name="filePath">Target file. Its directory must already exist.</param>
		/// <param name="contents">Text to write (UTF-8, no BOM).</param>
		/// <remarks>
		/// The temporary file is created with owner-read/write permissions (Unix mode <c>0600</c>) at
		/// creation time, exactly as <see cref="WriteOwnerOnlyTextToFile"/> does, so the atomic variant
		/// cannot reopen the world-readable window the owner-only write exists to close. Use this for any
		/// file another process may read while it is being rewritten — a cached browser session, a page
		/// baseline. Last write wins: the method makes the replacement indivisible, it does not arbitrate
		/// between two writers.
		/// </remarks>
		void WriteOwnerOnlyTextToFileAtomic(string filePath, string contents);

		void ClearOrCreateDirectory(string directoryPath);

		void CreateOrOverwriteExistsDirectoryIfNeeded(string directoryPath, bool overwrite);

		/// <summary>
		/// Clears the directory at the specified path.
		/// </summary>
		/// <param name="directoryPath">The path of the directory to clear.</param>
		/// <remarks>
		/// This method deletes all files and subdirectories within the specified directory.
		/// It uses the `GetFiles` method to retrieve all files in the directory and the `DeleteFileIfExists` method to delete each file.
		/// It also uses the `GetDirectories` method to retrieve all subdirectories in the directory and the `SafeDeleteDirectory` method to delete each subdirectory.
		/// </remarks>
		void ClearDirectory(string directoryPath);

		void CopyDirectory(string source, string destination, bool overwrite);

		/// <summary>
		/// Copies a directory from source to destination with a custom filter to include/exclude files.
		/// </summary>
		/// <param name="source">The path of the source directory to copy from.</param>
		/// <param name="destination">The path of the destination directory to copy to.</param>
		/// <param name="overwrite">If true, overwrites existing files in the destination; otherwise, skips existing files.</param>
		/// <param name="filter">Applied to the direct children of <paramref name="source"/> only: returns true to EXCLUDE
		/// the file or subdirectory, false to copy it. A copied subdirectory is copied whole, unfiltered.</param>
		public void CopyDirectoryWithFilter(string source, string destination, bool overwrite,
			Func<string, bool> filter); 

		/// <inheritdoc cref="System.IO.Abstractions.IDirectory.CreateDirectory(string)"/>
		IDirectoryInfo CreateDirectory(string directoryPath, bool throwWhenExists = false);
		
		void CreateDirectoryIfNotExists(string directoryPath);

		void CreateOrClearDirectory(string directoryPath);

		void DeleteDirectory(string directoryPath);

		void DeleteDirectory(string directoryPath, bool recursive);

		void DeleteDirectoryIfExists(string directoryPath);

		/// <summary>
		/// Checks if directory exists
		/// </summary>
		/// <param name="directoryPath"></param>
		/// <returns></returns>
		bool ExistsDirectory(string directoryPath);

		string GetCurrentDirectoryIfEmpty(string directoryPath);

		bool IsEmptyDirectory();
		bool IsEmptyDirectory(string directoryPath);

		string GetDestinationFileDirectory(string filePath, string destinationPath);

		/// <summary>
		/// Combines path fragments using the current platform separator.
		/// </summary>
		/// <param name="paths">Path fragments to combine.</param>
		/// <returns>The combined path.</returns>
		string Combine(params string[] paths);
		// string Combine(string path1, string path2);
		// string Combine(string path1, string path2, string path3);
		// string Combine(string path1, string path2, string path3, string path4);
		
		
		/// <summary>
		/// Resolves the absolute path for a path fragment.
		/// </summary>
		/// <param name="path">The path to normalize.</param>
		/// <returns>The absolute normalized path.</returns>
		string GetFullPath(string path);

		/// <summary>
		/// Determines whether the supplied path is rooted.
		/// </summary>
		/// <param name="path">The path to inspect.</param>
		/// <returns><c>true</c> when the path is rooted; otherwise <c>false</c>.</returns>
		bool IsPathRooted(string path);

		/// <summary>
		/// Gets the platform-specific directory separator character.
		/// </summary>
		char DirectorySeparatorChar { get; }

		string[] GetDirectories(string directoryPath);

		string[] GetDirectories(string directoryPath, string patternt, SearchOption searchOption);

		void OverwriteExistsDirectory(string directoryPath);

		void SafeDeleteDirectory(string directoryPath);

		string ConvertToRelativePath(string path, string rootDirectoryPath);

		string NormalizeFilePathByPlatform(string filePath);
		string[] GetDirectories();

		/// <summary>
		/// Computes hash string of a files
		/// </summary>
		/// <param name="algorithm">Algorithm to use</param>
		/// <param name="fileName">Full file path</param>
		/// <returns></returns>
		string GetFileHash(FileSystem.Algorithm algorithm, string fileName);

		/// <summary>
		/// Compares two files by their hashes, with a specific algorithm
		/// </summary>
		/// <param name="algorithm"></param>
		/// <param name="first"></param>
		/// <param name="second"></param>
		/// <returns></returns>
		bool CompareFiles(FileSystem.Algorithm algorithm, string first, string second);

		/// <summary>
		/// Compares two files by their hashes
		/// </summary>
		/// <param name="fileName1">Full path to the first file</param>
		/// <param name="fileName2">Full path to the second file</param>
		/// <returns>Result of the comparison</returns>
		/// <remarks>Uses <see cref="FileSystem.Algorithm.MD5"/> by default</remarks>
		/// <exception cref="FileNotFoundException">when either of the files is not found</exception>
		bool CompareFiles(string fileName1, string fileName2);
		
		public IFileInfo GetFilesInfos(string fileName);
		public IFileInfo[] GetFilesInfos(string directoryPath, string searchPattern, SearchOption searchOption);
		

		#endregion

	}

	#endregion
}

// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Collections;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Steeltoe.Common.TestResources;

public sealed class MemoryFileProvider : IFileProvider
{
    private static readonly char[] DirectorySeparators =
    [
        Path.DirectorySeparatorChar,
        Path.AltDirectorySeparatorChar
    ];

    private readonly MemoryFileSystemEntry _root;
    private ConfigurationReloadToken _changeToken = new();
    private Func<string, IDirectoryContents>? _onGetDirectoryContents;
    private Func<Stream>? _onCreateReadStream;

    public MemoryFileProvider()
    {
        _root = MemoryFileSystemEntry.CreateDirectory(this, "file-system-root");
    }

    public void OnGetDirectoryContents(Func<string, IDirectoryContents> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        _onGetDirectoryContents = callback;
    }

    public void OnCreateReadStream(Func<Stream> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        _onCreateReadStream = callback;
    }

    public void IncludeDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        IEnumerable<string> pathSegments = PathToSegments(path);
        _ = GetOrCreateDirectories(pathSegments);
    }

    public void IncludeFile(string path, string contents)
    {
        IncludeFile(path, contents, default);
    }

    public void IncludeFile(string path, string contents, DateTimeOffset lastModified)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(contents);

        byte[] bytes = Encoding.UTF8.GetBytes(contents);
        IncludeFile(path, bytes, lastModified);
    }

    public void IncludeFile(string path, byte[] contents)
    {
        IncludeFile(path, contents, default);
    }

    public void IncludeFile(string path, byte[] contents, DateTimeOffset lastModified)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(contents);

        string[] pathSegments = PathToSegments(path);
        string[] parentDirectories = pathSegments[..^1];
        string fileName = pathSegments[^1];

        MemoryFileSystemEntry parentDirectory = GetOrCreateDirectories(parentDirectories);
        var file = MemoryFileSystemEntry.CreateFile(this, fileName, contents, lastModified);
        parentDirectory.Children.Add(file.Name, file);
    }

    private MemoryFileSystemEntry GetOrCreateDirectories(IEnumerable<string> pathSegments)
    {
        MemoryFileSystemEntry currentDirectory = _root;

        foreach (string segment in pathSegments)
        {
            if (!currentDirectory.Children.TryGetValue(segment, out MemoryFileSystemEntry? child))
            {
                child = MemoryFileSystemEntry.CreateDirectory(this, segment);
                currentDirectory.Children.Add(segment, child);
            }

            if (!child.IsDirectory)
            {
                throw new InvalidOperationException($"Unable to create directory '{segment}' because a file with the same name already exists.");
            }

            currentDirectory = child;
        }

        return currentDirectory;
    }

    public void ReplaceFile(string path, string contents)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(contents);

        byte[] bytes = Encoding.UTF8.GetBytes(contents);
        ReplaceFile(path, bytes);
    }

    public void ReplaceFile(string path, byte[] contents)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(contents);

        MemoryFileSystemEntry? entry = Find(path);

        if (entry == null || entry.IsDirectory)
        {
            throw new InvalidOperationException($"File '{path}' does not exist.");
        }

        entry.ReplaceContents(contents);
    }

    public IFileInfo GetFileInfo(string subpath)
    {
        ArgumentException.ThrowIfNullOrEmpty(subpath);

        MemoryFileSystemEntry? entry = Find(subpath);

        if (entry == null || entry.IsDirectory)
        {
            return new NotFoundFileInfo(subpath);
        }

        return entry;
    }

    public IDirectoryContents GetDirectoryContents(string subpath)
    {
        ArgumentException.ThrowIfNullOrEmpty(subpath);

        if (_onGetDirectoryContents != null)
        {
            return _onGetDirectoryContents(subpath);
        }

        MemoryFileSystemEntry? entry = Find(subpath);

        if (entry is not { IsDirectory: true })
        {
            return NotFoundDirectoryContents.Singleton;
        }

        return entry;
    }

    private MemoryFileSystemEntry? Find(string path)
    {
        string[] pathSegments = PathToSegments(path);
        MemoryFileSystemEntry current = _root;

        foreach (string segment in pathSegments)
        {
            if (!current.IsDirectory || !current.Children.TryGetValue(segment, out MemoryFileSystemEntry? child))
            {
                return null;
            }

            current = child;
        }

        return current;
    }

    private static string[] PathToSegments(string path)
    {
        return path.TrimEnd(DirectorySeparators).Split(DirectorySeparators, StringSplitOptions.RemoveEmptyEntries);
    }

    public IChangeToken Watch(string filter)
    {
        return _changeToken;
    }

    public void NotifyChanged()
    {
        ConfigurationReloadToken previousToken = Interlocked.Exchange(ref _changeToken, new ConfigurationReloadToken());
        previousToken.OnReload();
    }

    private sealed class MemoryFileSystemEntry : IDirectoryContents, IFileInfo
    {
        private readonly MemoryFileProvider _owner;
        private byte[]? _fileContents;

        public bool Exists => true;
        public bool IsDirectory => _fileContents == null;
        public string Name { get; }
        public string? PhysicalPath => null;
        public long Length => _fileContents?.Length ?? -1;
        public DateTimeOffset LastModified { get; }
        public Dictionary<string, MemoryFileSystemEntry> Children { get; } = [with(StringComparer.OrdinalIgnoreCase)];

        private MemoryFileSystemEntry(MemoryFileProvider owner, string name, byte[]? fileContents, DateTimeOffset lastModified)
        {
            _owner = owner;
            Name = name;
            _fileContents = fileContents;
            LastModified = lastModified;
        }

        public static MemoryFileSystemEntry CreateFile(MemoryFileProvider owner, string name, byte[] contents, DateTimeOffset lastModified)
        {
            return new MemoryFileSystemEntry(owner, name, contents, lastModified);
        }

        public static MemoryFileSystemEntry CreateDirectory(MemoryFileProvider owner, string name)
        {
            return new MemoryFileSystemEntry(owner, name, null, default);
        }

        public Stream CreateReadStream()
        {
            if (IsDirectory)
            {
                throw new InvalidOperationException($"Unable to read file contents of '{Name}' because it is a directory.");
            }

            if (_owner._onCreateReadStream != null)
            {
                return _owner._onCreateReadStream();
            }

            return new MemoryStream(_fileContents!);
        }

        public void ReplaceContents(byte[] contents)
        {
            ArgumentNullException.ThrowIfNull(contents);

            if (IsDirectory)
            {
                throw new InvalidOperationException($"Unable to replace file contents of '{Name}' because it is a directory.");
            }

            _fileContents = contents;
        }

        public IEnumerator<IFileInfo> GetEnumerator()
        {
            return Children.Values.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}
